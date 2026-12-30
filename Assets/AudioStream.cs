using System.Runtime.InteropServices;

namespace Toy3D.Assets;

/// <summary>Random access to independently checksummed PCM pages. The two buffers cover interpolation at seams.</summary>
public sealed class AudioStream : IDisposable
{
    private const int PageSamples = AssetFile.BlockSize / sizeof(float);
    private readonly AssetReader _reader;
    private readonly Stream _file;
    private readonly float[][] _buffers = [[], []];
    private readonly int[] _pages = [-1, -1];
    private int _current;
    private bool _disposed;
    public int Frames { get; }
    public int SampleRate { get; }
    public int Channels { get; }
    public int BufferedBytes => (_buffers[0].Length + _buffers[1].Length) * sizeof(float);
    public long PageReads { get; private set; }

    public static void Save(Stream output, AudioClip clip)
    {
        Check(clip.SampleRate, clip.Channels, clip.Samples.Length);
        AssetFile.Write(output, AssetKind.Audio, fields =>
        {
            fields.Field(1, w =>
            {
                w.Write(clip.SampleRate);
                w.Write(clip.Channels);
                w.Write(clip.Samples.Length);
            });
            int start = 0;
            ushort tag = 2;
            while (start < clip.Samples.Length)
            {
                var data = clip.Samples.AsSpan(start, Math.Min(PageSamples, clip.Samples.Length - start));
                fields.Bytes(tag++, MemoryMarshal.AsBytes(data));
                start += data.Length;
            }
        });
    }

    private static void Check(int rate, int channels, int count)
    {
        if (rate is < 8000 or > 192000 || channels is < 1 or > 2 || count <= 0 ||
            count > ProjectPaths.MaxFile / sizeof(float) || count % channels != 0)
            throw new InvalidDataException("Invalid PCM layout.");
    }

    internal AudioStream(Stream file, int length)
    {
        _file = file;
        if (file.Length - file.Position != length) throw new InvalidDataException("Bad PCM file length.");
        _reader = AssetFile.Open(file, AssetKind.Audio, length);
        (SampleRate, Channels, int count) = _reader.Read(1, r => (r.ReadInt32(), r.ReadInt32(), r.ReadInt32()));
        Check(SampleRate, Channels, count);
        Frames = count / Channels;
        int pages = (count + PageSamples - 1) / PageSamples;
        if (_reader.Fields.Count() != pages + 1) throw new InvalidDataException("Unexpected PCM field count.");
        for (int i = 0; i < pages; i++)
            if (_reader.Size((ushort)(i + 2)) != Math.Min(PageSamples, count - i * PageSamples) * sizeof(float))
                throw new InvalidDataException("Invalid PCM page length.");
    }

    private void ReadPage(int page, float[] data, int offset)
    {
        ushort tag = (ushort)(page + 2);
        int length = _reader.Size(tag) / sizeof(float);
        _reader.Read(tag, r =>
        {
            var samples = data.AsSpan(offset, length);
            r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(samples));
            foreach (float value in samples)
                if (!(value is >= -1 and <= 1)) throw new InvalidDataException("Invalid PCM sample.");
            return true;
        });
        PageReads++;
    }

    internal AudioClip Decode()
    {
        var result = GC.AllocateUninitializedArray<float>(Frames * Channels);
        for (int i = 0; i < result.Length; i += PageSamples) ReadPage(i / PageSamples, result, i);
        return new(SampleRate, Channels, result);
    }

    public float Sample(int index)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)index >= Frames * Channels) throw new ArgumentOutOfRangeException(nameof(index));
        int page = index / PageSamples;
        if (_pages[_current] != page)
        {
            _current ^= 1;
            if (_pages[_current] != page)
            {
                if (_buffers[_current].Length == 0) _buffers[_current] = new float[Math.Min(PageSamples, Frames * Channels)];
                _pages[_current] = -1;
                ReadPage(page, _buffers[_current], 0);
                _pages[_current] = page;
            }
        }
        return _buffers[_current][index % PageSamples];
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _buffers[0] = _buffers[1] = [];
        _file.Dispose();
    }
}
