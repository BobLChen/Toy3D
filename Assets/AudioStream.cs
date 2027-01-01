using System.Runtime.InteropServices;
using System.Threading.Tasks.Sources;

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
    private volatile bool _disposed;
    private ValueTask? _pending;
    private readonly PageRead _worker;
    private long _reads;
    public int Frames { get; }
    public int SampleRate { get; }
    public int Channels { get; }
    public uint ChannelMask { get; }
    public int BufferedBytes => (_buffers[0].Length + _buffers[1].Length) * sizeof(float);
    public long PageReads => Interlocked.Read(ref _reads);

    public static void Save(Stream output, AudioClip clip, AudioCodec codec = AudioCodec.Pcm)
    {
        Check(clip.SampleRate, clip.Channels, clip.Samples.Length, clip.ChannelMask);
        if (codec == AudioCodec.Opus) { OpusPages.Save(output, clip); return; }
        if (codec != AudioCodec.Pcm) throw new InvalidDataException("Unknown audio codec.");
        int pageSamples = PcmPageSamples(clip.Channels);
        AssetFile.Write(output, AssetKind.Audio, fields =>
        {
            fields.Field(1, w =>
            {
                w.Write(clip.SampleRate);
                w.Write(clip.Channels);
                w.Write(clip.Samples.Length);
                if (clip.Channels > 2) w.Write(clip.ChannelMask);
            });
            int start = 0;
            ushort tag = 2;
            while (start < clip.Samples.Length)
            {
                var data = clip.Samples.AsSpan(start, Math.Min(pageSamples, clip.Samples.Length - start));
                fields.Bytes(tag++, MemoryMarshal.AsBytes(data));
                start += data.Length;
            }
        }, minorVersion: (byte)(clip.Channels > 2 ? 2 : 0));
    }

    // A six-channel frame does not divide a 128 KB block. Never split a frame across pages.
    private static int PcmPageSamples(int channels) => AssetFile.BlockSize / sizeof(float) / channels * channels;

    private static void Check(int rate, int channels, int count, uint mask)
    {
        if (rate is < 8000 or > 192000 || !AudioClip.Supported(channels, mask) || count <= 0 ||
            count > ProjectPaths.MaxFile / sizeof(float) || count % channels != 0)
            throw new InvalidDataException("Invalid PCM layout.");
    }

    internal AudioStream(Stream file, int length)
    {
        _file = file;
        _worker = new(this);
        if (file.Length - file.Position != length) throw new InvalidDataException("Bad audio file length.");
        _reader = AssetFile.Open(file, AssetKind.Audio, length);
        Codec = _reader.MinorVersion switch
        {
            0 or 2 => AudioCodec.Pcm,
            1 or 3 => AudioCodec.Opus,
            _ => throw new InvalidDataException("Unknown audio layout."),
        };
        (SampleRate, Channels, int count, ChannelMask) = _reader.Read(1, r =>
        {
            var format = (r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
            if (Codec == AudioCodec.Opus && (format.Item1 != OpusPages.Rate || r.ReadUInt32() != OpusPages.Magic))
                throw new InvalidDataException("Invalid Opus header.");
            bool surround = _reader.MinorVersion >= 2;
            if (surround != (format.Item2 > 2)) throw new InvalidDataException("Audio version and channel count disagree.");
            uint mask = surround ? r.ReadUInt32() : AudioClip.DefaultMask(format.Item2);
            return (format.Item1, format.Item2, format.Item3, mask);
        });
        Check(SampleRate, Channels, count, ChannelMask);
        _pageSamples = Codec == AudioCodec.Opus ? OpusPages.Samples : PcmPageSamples(Channels);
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
        return new(SampleRate, Channels, result) { ChannelMask = ChannelMask };
    }

    /// <summary>
    /// On the mixing thread, request the current and following page without waiting. Returns the exclusive
    /// upper frame bound safe for linear interpolation, or zero if data has not arrived. Recheck on loop wrap.
    /// </summary>
    public int PrepareWindow(int frame, bool loop) => PrepareWindow(frame, loop, interpolate: true);

    private int PrepareWindow(int frame, bool loop, bool interpolate)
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
        return interpolate ? end - 1 : end;
    }

    /// <summary>
    /// Borrow interleaved frames from the given frame through the end of its page. Consume the
    /// span before the next stream access. Real-time requests prefetch the next page and return
    /// an empty span on a miss. No adjacent sample is needed for unit-rate integer playback.
    /// </summary>
    public ReadOnlySpan<float> ReadFrames(int frame, bool realtime, bool loop)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)frame >= Frames) throw new ArgumentOutOfRangeException(nameof(frame));
        int index = frame * Channels;
        if (realtime)
        {
            if (PrepareWindow(frame, loop, interpolate: false) == 0) return [];
        }
        else SelectPage(index / _pageSamples);
        int start = index % _pageSamples;
        int length = Math.Min(_pageSamples - start, Frames * Channels - index);
        return _buffers[_current].AsSpan(start, length);
    }

    // Single consumer, at most one page in flight. Reuse the work item and completion
    // source only after the previous result has been consumed (including errors).
    private sealed class PageRead(AudioStream stream) : IThreadPoolWorkItem, IValueTaskSource
    {
        private ManualResetValueTaskSourceCore<bool> _done = new() { RunContinuationsAsynchronously = true };
        public int Page { get; private set; }
        public int Slot { get; private set; }

        public ValueTask Start(int page, int slot)
        {
            Page = page;
            Slot = slot;
            _done.Reset();
            if (!ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false))
                throw new IOException("Unable to schedule audio page.");
            return new(this, _done.Version);
        }

        public void Execute()
        {
            try
            {
                if (!stream._disposed)
                {
                    ref var data = ref stream._buffers[Slot];
                    if (data.Length == 0) data = new float[Math.Min(stream._pageSamples, stream.Frames * stream.Channels)];
                    stream.ReadPage(Page, data, 0);
                }
            }
            catch (Exception error) { _done.SetException(error); return; }
            _done.SetResult(true);
        }

        public void GetResult(short token) => _done.GetResult(token);
        public ValueTaskSourceStatus GetStatus(short token) => _done.GetStatus(token);
        public void OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
            => _done.OnCompleted(continuation, state, token, flags);
    }

    private void Schedule(int page)
    {
        if (_pending.HasValue) return;
        int slot = _current ^ 1;
        _pages[slot] = -1;
        _pending = _worker.Start(page, slot);
    }

    private void CompleteRead()
    {
        var read = _pending!.Value;
        _pending = null;
        if (read.IsCompleted) read.GetAwaiter().GetResult();
        else read.AsTask().GetAwaiter().GetResult(); // Only offline readers can wait.
        _pages[_worker.Slot] = _worker.Page;
    }

    public float Sample(int index)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)index >= Frames * Channels) throw new ArgumentOutOfRangeException(nameof(index));
        SelectPage(index / _pageSamples);
        return _buffers[_current][index % _pageSamples];
    }

    private void SelectPage(int page)
    {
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
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_pending is { } read)
        {
            _pending = null;
            _ = ReleaseAfterRead(read);
        }
        else Release();
    }

    private async Task ReleaseAfterRead(ValueTask read)
    {
        try { await read.ConfigureAwait(false); }
        catch (Exception) { /* The consumer stopped before collecting the result. */ }
        finally { Release(); }
    }

    private void Release()
    {
        _buffers[0] = _buffers[1] = [];
        _decoder?.Dispose();
        _decoder = null;
        _file.Dispose();
    }
}
