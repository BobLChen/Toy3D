using Concentus;
using Concentus.Enums;

namespace Toy3D.Assets;

/// <summary>20 ms packets. Each seekable page includes its own preroll and encoder delay compensation.</summary>
internal sealed class OpusPages : IDisposable
{
    public const int Rate = 48000, Samples = 30720;
    public const uint Magic = 0x5355504F;
    private const int Frame = 960, Preroll = 4 * Frame, MaxBytes = 1275;
    private readonly int _channels, _width;

    // Keep speaker tracks independent, particularly the center and LFE channels.
    private static int Width(int channels) => channels > 2 ? 1 : channels;
    private readonly IOpusDecoder _decoder;
    private readonly byte[] _packet = new byte[MaxBytes];
    private readonly float[] _pcm;

    static OpusPages() => OpusCodecFactory.AttemptToUseNativeLibrary = false;

    public OpusPages(int channels)
    {
        _channels = channels;
        _width = Width(channels);
        _pcm = new float[Frame * _width];
        _decoder = OpusCodecFactory.CreateDecoder(Rate, _width);
    }

    public static void Save(Stream output, AudioClip clip)
    {
        int channels = clip.Channels;
        int width = Width(channels);
        var samples = Resample(clip);
        using var encoder = OpusCodecFactory.CreateEncoder(Rate, width, OpusApplication.OPUS_APPLICATION_AUDIO);
        encoder.Bitrate = width == 1 ? 80000 : 144000;
        encoder.UseVBR = true;
        var pcm = new float[Frame * width];
        var packet = new byte[MaxBytes];
        AssetFile.Write(output, AssetKind.Audio, fields =>
        {
            fields.Field(1, w =>
            {
                w.Write(Rate);
                w.Write(channels);
                w.Write(samples.Length);
                w.Write(Magic);
                if (channels > 2) w.Write(clip.ChannelMask);
            });
            for (int start = 0; start < samples.Length; start += Samples)
            {
                int frames = Math.Min(samples.Length - start, Samples) / channels;
                // At 12 channels a page contains just 2,560 frames, less than the usual preroll.
                int history = Math.Min(Preroll, start / channels);
                fields.Field((ushort)(start / Samples + 2), w =>
                {
                    for (int channel = 0; channel < channels; channel += width)
                    {
                        encoder.ResetState();
                        int skip = encoder.Lookahead + history;
                        if (encoder.Lookahead is < 0 or >= Frame) throw new InvalidDataException("Unsupported Opus delay.");
                        w.Write((ushort)skip);
                        for (int i = 0; i < frames + skip; i += Frame)
                        {
                            int offset = start + (i - history) * channels;
                            int count = Math.Clamp((samples.Length - offset) / channels, 0, Frame);
                            if (channels == width && count != 0) samples.AsSpan(offset, count * width).CopyTo(pcm);
                            else for (int j = 0; j < count; j++) pcm[j] = samples[offset + j * channels + channel];
                            pcm.AsSpan(count * width).Clear();
                            int bytes = encoder.Encode(pcm, Frame, packet, MaxBytes);
                            if (bytes is < 1 or > MaxBytes) throw new InvalidDataException("Opus encoding failed.");
                            w.Write((ushort)bytes);
                            w.Write(packet, 0, bytes);
                        }
                    }
                }, compress: false);
            }
        }, minorVersion: (byte)(channels > 2 ? 3 : 1));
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
        for (int i = 0; i < _channels; i += _width) DecodeTrack(reader, samples, i);
    }

    private void DecodeTrack(BinaryReader reader, Span<float> samples, int channel)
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
            int count = Math.Min(samples.Length / _channels, Frame - first);
            for (int i = 0; i < count; i++)
            for (int j = 0; j < _width; j++)
                samples[i * _channels + channel + j] = Math.Clamp(_pcm[(first + i) * _width + j], -1, 1);
            samples = samples[(count * _channels)..];
        }
    }

    public void Dispose() => _decoder.Dispose();
}
