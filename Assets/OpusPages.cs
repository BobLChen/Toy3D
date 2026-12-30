using Concentus;
using Concentus.Enums;

namespace Toy3D.Assets;

/// <summary>20 ms packets. Each seekable page includes its own preroll and encoder delay compensation.</summary>
internal sealed class OpusPages : IDisposable
{
    public const int Rate = 48000, Samples = 30720;
    public const uint Magic = 0x5355504F;
    private const int Frame = 960, Preroll = 4 * Frame, MaxBytes = 1275;
    private readonly int _channels;
    private readonly IOpusDecoder _decoder;
    private readonly byte[] _packet = new byte[MaxBytes];
    private readonly float[] _pcm;

    static OpusPages() => OpusCodecFactory.AttemptToUseNativeLibrary = false;

    public OpusPages(int channels)
    {
        _channels = channels;
        _pcm = new float[Frame * channels];
        _decoder = OpusCodecFactory.CreateDecoder(Rate, channels);
    }

    public static void Save(Stream output, AudioClip clip)
    {
        int channels = clip.Channels;
        var samples = Resample(clip);
        using var encoder = OpusCodecFactory.CreateEncoder(Rate, channels, OpusApplication.OPUS_APPLICATION_AUDIO);
        encoder.Bitrate = channels == 1 ? 80000 : 144000;
        encoder.UseVBR = true;
        var pcm = new float[Frame * channels];
        var packet = new byte[MaxBytes];
        AssetFile.Write(output, AssetKind.Audio, fields =>
        {
            fields.Field(1, w =>
            {
                w.Write(Rate);
                w.Write(channels);
                w.Write(samples.Length);
                w.Write(Magic);
            });
            for (int start = 0; start < samples.Length; start += Samples)
            {
                int frames = Math.Min(samples.Length - start, Samples) / channels;
                int history = start == 0 ? 0 : Preroll;
                fields.Field((ushort)(start / Samples + 2), w =>
                {
                    encoder.ResetState();
                    int skip = encoder.Lookahead + history;
                    if (encoder.Lookahead is < 0 or >= Frame) throw new InvalidDataException("Unsupported Opus delay.");
                    w.Write((ushort)skip);
                    for (int i = 0; i < frames + skip; i += Frame)
                    {
                        int offset = start + (i - history) * channels;
                        int count = Math.Clamp(samples.Length - offset, 0, pcm.Length);
                        if (count > 0) samples.AsSpan(offset, count).CopyTo(pcm);
                        pcm.AsSpan(count).Clear();
                        int bytes = encoder.Encode(pcm, Frame, packet, MaxBytes);
                        if (bytes is < 1 or > MaxBytes) throw new InvalidDataException("Opus encoding failed.");
                        w.Write((ushort)bytes);
                        w.Write(packet, 0, bytes);
                    }
                }, compress: false);
            }
        }, minorVersion: 1);
    }

    private static float[] Resample(AudioClip clip)
    {
        foreach (float sample in clip.Samples)
            if (!(sample is >= -1 and <= 1)) throw new InvalidDataException("Invalid audio sample.");
        if (clip.SampleRate == Rate) return clip.Samples;
        int frames = Math.Max(1, (int)Math.Round((double)clip.Frames * Rate / clip.SampleRate));
        int channels = clip.Channels;
        if (frames > ProjectPaths.MaxFile / sizeof(float) / channels)
            throw new InvalidDataException("Resampled audio exceeds the project size limit.");
        var result = new float[frames * channels];
        using var converter = ResamplerFactory.CreateResampler(channels, clip.SampleRate, Rate, 8);
        converter.SkipZeroes();
        int input = clip.Frames, output = frames;
        converter.ProcessInterleaved(clip.Samples, ref input, result, ref output);
        if (output < frames)
        {
            int tail = converter.InputLatency + 16, wanted = frames - output;
            converter.ProcessInterleaved(new float[tail * channels], ref tail, result.AsSpan(output * channels), ref wanted);
            if (output + wanted != frames) throw new InvalidDataException("Incomplete audio resampling.");
        }
        return result;
    }

    public void Decode(BinaryReader reader, Span<float> samples)
    {
        _decoder.ResetState();
        int skip = reader.ReadUInt16();
        if (skip >= Preroll + Frame) throw new InvalidDataException("Invalid Opus page delay.");
        while (!samples.IsEmpty)
        {
            int length = reader.ReadUInt16();
            if (length is < 1 or > MaxBytes) throw new InvalidDataException("Invalid Opus packet length.");
            var packet = _packet.AsSpan(0, length);
            reader.BaseStream.ReadExactly(packet);
            try
            {
                if (_decoder.Decode(packet, _pcm, Frame, false) != Frame)
                    throw new InvalidDataException("Unexpected Opus packet duration.");
            }
            catch (OpusException error) { throw new InvalidDataException("Invalid Opus data.", error); }
            int first = Math.Min(skip, Frame);
            skip -= first;
            int count = Math.Min(samples.Length, (Frame - first) * _channels);
            for (int i = 0; i < count; i++) samples[i] = Math.Clamp(_pcm[first * _channels + i], -1, 1);
            samples = samples[count..];
        }
    }

    public void Dispose() => _decoder.Dispose();
}
