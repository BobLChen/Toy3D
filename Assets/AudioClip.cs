using System.Buffers.Binary;

namespace Toy3D.Assets;

public sealed record AudioClip(int SampleRate, int Channels, float[] Samples)
{
    /// <summary>WAVEFORMATEXTENSIBLE speaker bits in ascending interleaved order.</summary>
    public uint ChannelMask { get; init; } = DefaultMask(Channels);
    public const uint Surround714Mask = 0x2D63F;
    internal static uint DefaultMask(int count) => count switch
    {
        1 => 0x4, 2 => 0x3, 6 => 0x60F, 8 => 0x63F, 12 => Surround714Mask, _ => 0,
    };

    internal static bool Supported(int count, uint mask) =>
        mask != 0 && (mask == DefaultMask(count) || count == 6 && mask == 0x3F);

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
        uint mask = DefaultMask(channels);
        if (type == 0xFFFE)
        {
            if (format.Length < 40 || BinaryPrimitives.ReadUInt16LittleEndian(format[16..]) != 22)
                throw new InvalidDataException("Expected a 22-byte extensible WAV format.");
            int precision = BinaryPrimitives.ReadUInt16LittleEndian(format[18..]);
            mask = BinaryPrimitives.ReadUInt32LittleEndian(format[20..]);
            if (mask == 0 && channels <= 2) mask = DefaultMask(channels);
            var subtype = new Guid(format.Slice(24, 16));
            type = subtype == new Guid("00000001-0000-0010-8000-00aa00389b71") ? 1 :
                subtype == new Guid("00000003-0000-0010-8000-00aa00389b71") ? 3 : 0;
            if (precision < 1 || precision > bits || type == 3 && precision != 32 ||
                BinaryPrimitives.ReadInt32LittleEndian(format[8..]) != (long)rate * align)
                throw new InvalidDataException("Invalid extensible WAV precision or byte rate.");
        }
        else if (channels > 2) throw new InvalidDataException("Surround WAV requires a speaker mask.");
        if (rate is < 8000 or > 192000 || !Supported(channels, mask) ||
            !(type == 1 && bits is 8 or 16 or 24 or 32 || type == 3 && bits == 32) ||
            align != bits / 8 * channels || data.Length % align != 0 || data.Length / (bits / 8) > ProjectPaths.MaxFile / 4)
            throw new InvalidDataException("Expected mono, stereo, 5.1, 7.1 or 7.1.4 PCM or float WAV.");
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
        return new(rate, channels, samples) { ChannelMask = mask };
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
            return _cache.Acquire(new(record), (manager: this, record), static s =>
            {
                using var file = s.manager.OpenAudio(s.record);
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
