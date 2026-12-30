using System.Buffers.Binary;

namespace Toy3D.Assets;

public sealed record AudioClip(int SampleRate, int Channels, float[] Samples)
{
    public int Frames => Samples.Length / Channels;
    public double Duration => (double)Frames / SampleRate;

    public static AudioClip Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 12 || !bytes[..4].SequenceEqual("RIFF"u8) || !bytes[8..12].SequenceEqual("WAVE"u8))
            throw new InvalidDataException("Expected RIFF/WAVE.");
        int length = BinaryPrimitives.ReadInt32LittleEndian(bytes[4..]);
        if (length < 4 || length > bytes.Length - 8) throw new InvalidDataException("Truncated RIFF.");
        ReadOnlySpan<byte> format = default, data = default;
        var chunks = bytes.Slice(12, length - 4);
        while (!chunks.IsEmpty)
        {
            if (chunks.Length < 8) throw new InvalidDataException("Truncated audio chunk.");
            int count = BinaryPrimitives.ReadInt32LittleEndian(chunks[4..]);
            if (count < 0 || count > chunks.Length - 8) throw new InvalidDataException("Invalid audio chunk.");
            var block = chunks.Slice(8, count);
            if (chunks[..4].SequenceEqual("fmt "u8)) format = block;
            if (chunks[..4].SequenceEqual("data"u8)) data = block;
            chunks = chunks[Math.Min(chunks.Length, 8 + count + (count & 1))..];
        }
        if (format.Length < 16 || data.IsEmpty) throw new InvalidDataException("Missing audio data.");
        int type = BinaryPrimitives.ReadUInt16LittleEndian(format);
        int channels = BinaryPrimitives.ReadUInt16LittleEndian(format[2..]);
        int rate = BinaryPrimitives.ReadInt32LittleEndian(format[4..]);
        int align = BinaryPrimitives.ReadUInt16LittleEndian(format[12..]);
        int bits = BinaryPrimitives.ReadUInt16LittleEndian(format[14..]);
        if (rate is < 8000 or > 192000 || channels is < 1 or > 2 ||
            !(type == 1 && bits is 8 or 16 or 24 or 32 || type == 3 && bits == 32) ||
            align != bits / 8 * channels || data.Length % align != 0 || data.Length / (bits / 8) > ProjectPaths.MaxFile / 4)
            throw new InvalidDataException("Expected mono/stereo PCM or float WAV.");
        var samples = new float[data.Length / (bits / 8)];
        for (int i = 0; i < samples.Length; i++, data = data[(bits / 8)..])
        {
            float value = bits switch
            {
                8 => (data[0] - 128) / 128f,
                16 => BinaryPrimitives.ReadInt16LittleEndian(data) / 32768f,
                24 => ((data[0] << 8) | (data[1] << 16) | (data[2] << 24)) / 2147483648f,
                32 when type == 3 => BinaryPrimitives.ReadSingleLittleEndian(data),
                _ => BinaryPrimitives.ReadInt32LittleEndian(data) / 2147483648f,
            };
            if (!float.IsFinite(value)) throw new InvalidDataException("Invalid audio sample.");
            samples[i] = Math.Clamp(value, -1, 1);
        }
        return new(rate, channels, samples);
    }
}

public sealed partial class AssetManager
{
    public AudioStream StreamAudio(Guid id)
    {
        var record = Require(id, AssetKind.Audio);
        if (record.Storage == AssetStorage.Legacy) throw new InvalidDataException("Rebuild audio for streaming.");
        return OpenAudio(record);
    }

    private AudioStream OpenAudio(AssetRecord record)
    {
        var stream = _store!.OpenRead(record);
        try { return new(stream, record.Length); }
        catch { stream.Dispose(); throw; }
    }

    public AssetLease<AudioClip> AcquireAudio(Guid id)
    {
        var record = Require(id, AssetKind.Audio);
        if (record.Storage != AssetStorage.Legacy)
            return _cache.Acquire(Prefix(record), () =>
            {
                using var file = OpenAudio(record);
                var decoded = file.Decode();
                return (decoded, decoded.Samples.LongLength * sizeof(float));
            });
        return Acquire(id, bytes =>
        {
            var clip = AudioClip.Decode(bytes);
            return (clip, clip.Samples.LongLength * sizeof(float));
        });
    }
}
