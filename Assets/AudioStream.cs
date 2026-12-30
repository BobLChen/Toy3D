using System.Runtime.InteropServices;

namespace Toy3D.Assets;

public enum AudioCodec { Pcm, Opus }

/// <summary>Random access to independently checksummed audio pages. The two buffers cover interpolation at seams.</summary>
public sealed class AudioStream : IDisposable
{
    private readonly int _pageSamples;
    private OpusPages? _decoder;
    public AudioCodec Codec { get; }
    private readonly AssetReader _reader;
    private readonly Stream _file;
    private readonly float[][] _buffers = [[], []];
    private readonly int[] _pages = [-1, -1];
    private int _current;
    private bool _disposed;
    private Task? _pending;
    private CancellationTokenSource? _stop;
    private int _loadingPage, _loadingSlot;
    private long _reads;
    public int Frames { get; }
    public int SampleRate { get; }
    public int Channels { get; }
    public int BufferedBytes => (_buffers[0].Length + _buffers[1].Length) * sizeof(float);
    public long PageReads => Interlocked.Read(ref _reads);

    public static void Save(Stream output, AudioClip clip, AudioCodec codec = AudioCodec.Pcm)
    {
        Check(clip.SampleRate, clip.Channels, clip.Samples.Length);
        if (codec == AudioCodec.Opus) { OpusPages.Save(output, clip); return; }
        if (codec != AudioCodec.Pcm) throw new InvalidDataException("Unknown audio codec.");
        const int pageSamples = AssetFile.BlockSize / sizeof(float);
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
                var data = clip.Samples.AsSpan(start, Math.Min(pageSamples, clip.Samples.Length - start));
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
        if (file.Length - file.Position != length) throw new InvalidDataException("Bad audio file length.");
        _reader = AssetFile.Open(file, AssetKind.Audio, length);
        Codec = _reader.MinorVersion switch
        {
            0 => AudioCodec.Pcm,
            1 => AudioCodec.Opus,
            _ => throw new InvalidDataException("Unknown audio layout."),
        };
        (SampleRate, Channels, int count) = _reader.Read(1, r =>
        {
            var format = (r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
            if (Codec == AudioCodec.Opus && (format.Item1 != OpusPages.Rate || r.ReadUInt32() != OpusPages.Magic))
                throw new InvalidDataException("Invalid Opus header.");
            return format;
        });
        _pageSamples = Codec == AudioCodec.Opus ? OpusPages.Samples : AssetFile.BlockSize / sizeof(float);
        Check(SampleRate, Channels, count);
        Frames = count / Channels;
        int pages = (count + _pageSamples - 1) / _pageSamples;
        if (_reader.Fields.Count() != pages + 1) throw new InvalidDataException("Unexpected audio field count.");
        for (int i = 0; i < pages; i++)
        {
            int size = _reader.Size((ushort)(i + 2));
            if (Codec == AudioCodec.Opus ? size is < 5 or > AssetFile.BlockSize :
                size != Math.Min(_pageSamples, count - i * _pageSamples) * sizeof(float))
                throw new InvalidDataException("Invalid audio page length.");
        }
    }

    private void ReadPage(int page, float[] data, int offset)
    {
        ushort tag = (ushort)(page + 2);
        int length = Math.Min(_pageSamples, Frames * Channels - page * _pageSamples);
        _reader.Read(tag, r =>
        {
            var samples = data.AsSpan(offset, length);
            if (Codec == AudioCodec.Opus) (_decoder ??= new OpusPages(Channels)).Decode(r, samples);
            else r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(samples));
            foreach (float value in samples)
                if (!(value is >= -1 and <= 1)) throw new InvalidDataException("Invalid PCM sample.");
            return true;
        });
        Interlocked.Increment(ref _reads);
    }

    internal AudioClip Decode()
    {
        var result = GC.AllocateUninitializedArray<float>(Frames * Channels);
        for (int i = 0; i < result.Length; i += _pageSamples) ReadPage(i / _pageSamples, result, i);
        return new(SampleRate, Channels, result);
    }

    /// <summary>
    /// On the mixing thread, request the current and following page without waiting. Returns the exclusive
    /// upper frame bound safe for linear interpolation, or zero if data has not arrived. Recheck on loop wrap.
    /// </summary>
    public int PrepareWindow(int frame, bool loop)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)frame >= Frames) throw new ArgumentOutOfRangeException(nameof(frame));
        if (_pending is { IsCompleted: true }) CompleteRead();
        int pageFrames = _pageSamples / Channels, page = frame / pageFrames;
        if (_pages[_current] != page)
        {
            if (_pages[_current ^ 1] == page) _current ^= 1;
            else { Schedule(page); return 0; }
        }
        int end = Math.Min(Frames, (page + 1) * pageFrames);
        if (end == Frames && (!loop || page == 0)) return end;
        int next = end == Frames ? 0 : page + 1;
        if (_pages[_current ^ 1] == next) return end;
        Schedule(next);
        return end - 1;
    }

    private void Schedule(int page)
    {
        if (_pending != null) return;
        int slot = _current ^ 1;
        _pages[slot] = -1;
        _loadingSlot = slot;
        _loadingPage = page;
        _stop ??= new();
        _pending = Task.Run(() =>
        {
            if (_buffers[slot].Length == 0) _buffers[slot] = new float[Math.Min(_pageSamples, Frames * Channels)];
            ReadPage(page, _buffers[slot], 0);
        }, _stop.Token);
    }

    private void CompleteRead()
    {
        var read = _pending!;
        _pending = null;
        read.GetAwaiter().GetResult();
        _pages[_loadingSlot] = _loadingPage;
    }

    public float Sample(int index)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)index >= Frames * Channels) throw new ArgumentOutOfRangeException(nameof(index));
        int page = index / _pageSamples;
        // Offline readers can wait for a cache miss. Real-time readers stay inside PrepareWindow.
        if (_pages[_current] != page && _pages[_current ^ 1] != page && _pending != null) CompleteRead();
        if (_pages[_current] != page)
        {
            _current ^= 1;
            if (_pages[_current] != page)
            {
                if (_buffers[_current].Length == 0) _buffers[_current] = new float[Math.Min(_pageSamples, Frames * Channels)];
                _pages[_current] = -1;
                ReadPage(page, _buffers[_current], 0);
                _pages[_current] = page;
            }
        }
        return _buffers[_current][index % _pageSamples];
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_pending == null) Release();
        else
        {
            _stop!.Cancel();
            _ = ReleaseAfterRead(_pending);
        }
    }

    private async Task ReleaseAfterRead(Task read)
    {
        try { await read.ConfigureAwait(false); }
        catch (Exception) { /* The consumer stopped before collecting the result. */ }
        finally { Release(); }
    }

    private void Release()
    {
        _stop?.Dispose();
        _buffers[0] = _buffers[1] = [];
        _decoder?.Dispose();
        _decoder = null;
        _file.Dispose();
    }
}
