using System.Numerics;
using BufferRanges;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace VulkanMemory;

/// <summary>A non-owning range in a Vulkan buffer. Copies become invalid together on retirement.</summary>
public readonly struct BufferSlice
{
    internal BufferSlice(BufferPool owner, ulong id, Buffer buffer, ulong offset, ulong size)
    {
        Owner = owner;
        Id = id;
        Buffer = buffer;
        Offset = offset;
        Size = size;
    }

    internal BufferPool? Owner { get; }
    internal ulong Id { get; }
    public Buffer Buffer { get; }
    public ulong Offset { get; }
    public ulong Size { get; }
}

/// <summary>Single-threaded buffer suballocation on one monotonically increasing submission timeline.</summary>
public sealed class BufferPool : IDisposable
{
    private sealed class Page(AllocationStrategy strategy, IRangeAllocator ranges, IBufferBlock block, ulong capacity)
    {
        public readonly AllocationStrategy Strategy = strategy;
        public readonly IRangeAllocator Ranges = ranges;
        public readonly IBufferBlock Block = block;
        public readonly ulong Capacity = capacity;
        public ulong Requested;
        public int Slot = -1;

        public void Dispose()
        {
            try { Ranges.Dispose(); }
            finally { Block.Dispose(); }
        }
    }

    private readonly ulong _blockSize;
    private readonly Func<ulong, IBufferBlock> _createBlock;
    internal Action? OnDisposed { private get; init; }
    // Leaves follow creation order. Each parent bounds the largest request that could fit
    // below it. Padding and fragmentation can still make the underlying allocator reject it.
    private Page?[] _pages = new Page?[4];
    private ulong[] _maximum = new ulong[8];
    private int _usedSlots;
    private int _pageCount;
    private readonly Dictionary<ulong, Page> _live = [];
    private readonly PriorityQueue<(Page Page, ulong Offset, ulong Size), ulong> _pending = new();
    private Page? _idle;
    private ulong _nextId;
    private ulong _completed;
    private bool _disposed;

    public BufferPool(ulong blockSize, AllocationStrategy strategy, Func<ulong, IBufferBlock> createBlock)
    {
        ArgumentOutOfRangeException.ThrowIfZero(blockSize);
        ArgumentNullException.ThrowIfNull(strategy);
        ArgumentNullException.ThrowIfNull(createBlock);
        _blockSize = blockSize;
        Strategy = strategy;
        _createBlock = createBlock;
    }

    public AllocationStrategy Strategy { get; private set; }
    public ulong CapacityBytes { get; private set; }
    /// <summary>Requested bytes excluding padding, alignment and retired slices.</summary>
    public ulong LiveBytes { get; private set; }
    /// <summary>Requested bytes waiting for GPU completion, excluding padding and alignment.</summary>
    public ulong PendingBytes { get; private set; }
    public int BlockCount { get; private set; }
    public int LiveCount => _live.Count;
    public int PendingCount => _pending.Count;

    /// <summary>Only new allocations change strategy. Existing ranges never move.</summary>
    public void SwitchStrategy(AllocationStrategy strategy)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(strategy);
        if (Strategy == strategy)
        {
            return;
        }
        TrimIdle();
        Strategy = strategy;
        RebuildIndex(_pages.Length);
    }

    /// <summary>Release the cached empty block without waiting for or disturbing in-flight allocations.</summary>
    public ulong TrimIdle()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_idle is not { } page) return 0;
        _idle = null;
        Destroy(page);
        return page.Capacity;
    }

    /// <summary>Release any idle block and shrink host bookkeeping after a load spike.
    /// Returns released buffer capacity, excluding host metadata and VMA's own caches.</summary>
    public ulong TrimExcess()
    {
        ulong released = TrimIdle();
        _live.TrimExcess();
        _pending.TrimExcess();
        if (_pages.Length > 4 && _pageCount <= _pages.Length / 2)
        {
            int length = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(4, _pageCount));
            RebuildIndex(length);
        }
        return released;
    }

    public BufferSlice Allocate(ulong size, ulong alignment = 1)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfZero(size);
        if (!BitOperations.IsPow2(alignment))
        {
            throw new ArgumentOutOfRangeException(nameof(alignment));
        }
        ulong id = checked(++_nextId);
        for (var existing = CandidateAfter(-1, size); existing != null; existing = CandidateAfter(existing.Slot, size))
        {
            if (TryAllocate(existing, id, size, alignment, out var slice)) return slice;
        }

        ulong capacity = Math.Max(_blockSize, size);
        // Reclaim vacant slots in creation order, or grow if fewer than half are vacant.
        if (capacity == _blockSize && _usedSlots == _pages.Length)
            RebuildIndex(_pageCount > _pages.Length / 2 ? checked(_pages.Length * 2) : _pages.Length);
        ulong total = checked(CapacityBytes + capacity);
        var block = _createBlock(capacity);
        IRangeAllocator? ranges = null;
        try
        {
            ranges = Strategy.Create(capacity);
            var page = new Page(Strategy, ranges, block, capacity);
            if (!TryAllocate(page, id, size, alignment, out var slice))
            {
                throw new InvalidOperationException("A fresh block could not satisfy the allocation.");
            }
            CapacityBytes = total;
            BlockCount++;
            return slice;
        }
        catch
        {
            try { ranges?.Dispose(); }
            finally { block.Dispose(); }
            throw;
        }
    }

    private bool TryAllocate(Page page, ulong id, ulong size, ulong alignment, out BufferSlice slice)
    {
        alignment = Math.Max(alignment, page.Block.MinimumAlignment);
        if (!page.Ranges.TryAllocate(size, alignment, out var offset))
        {
            slice = default;
            return false;
        }
        if (offset > page.Capacity || size > page.Capacity - offset || offset % alignment != 0)
        {
            page.Ranges.Free(offset);
            throw new InvalidOperationException("The range allocator returned an invalid slice.");
        }

        slice = new BufferSlice(this, id, page.Block.Buffer, offset, size);
        _live.Add(id, page);
        if (page == _idle) _idle = null;
        page.Requested += size;
        LiveBytes += size;
        // An oversized request owns its entire dedicated block until release.
        if (page.Capacity == _blockSize)
        {
            if (page.Slot < 0)
            {
                page.Slot = _usedSlots++;
                _pages[page.Slot] = page;
                _pageCount++;
            }
            Update(page.Slot, page.Capacity - page.Requested);
        }
        return true;
    }

    public void Write(BufferSlice slice, ReadOnlySpan<byte> data) => Write(slice, 0, data);

    /// <summary>Write a subrange relative to a live slice. The caller owns synchronization with GPU reads.</summary>
    public void Write(BufferSlice slice, ulong offset, ReadOnlySpan<byte> data)
    {
        var page = GetLivePage(slice);
        if (offset > slice.Size) throw new ArgumentOutOfRangeException(nameof(offset));
        if ((ulong)data.Length > slice.Size - offset)
        {
            throw new ArgumentOutOfRangeException(nameof(data));
        }
        if (!data.IsEmpty)
        {
            page.Block.Write(slice.Offset + offset, data);
        }
    }

    public void Read(BufferSlice slice, Span<byte> destination)
    {
        var page = GetLivePage(slice);
        if ((ulong)destination.Length > slice.Size)
        {
            throw new ArgumentOutOfRangeException(nameof(destination));
        }
        if (!destination.IsEmpty)
        {
            page.Block.Read(slice.Offset, destination);
        }
    }

    private Page GetLivePage(BufferSlice slice)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (slice.Owner != this || !_live.TryGetValue(slice.Id, out var page))
        {
            throw new ArgumentException("Foreign or already retired buffer slice.", nameof(slice));
        }
        return page;
    }

    /// <summary>Stop using this slice. Pass zero only for a slice never submitted to the GPU.</summary>
    public void Retire(BufferSlice slice, ulong lastSubmission)
    {
        var page = GetLivePage(slice);
        bool ready = lastSubmission <= _completed;
        if (ready)
            page.Ranges.Free(slice.Offset);
        else
            _pending.Enqueue((page, slice.Offset, slice.Size), lastSubmission);

        _live.Remove(slice.Id);
        LiveBytes -= slice.Size;
        if (ready) Release(page, slice.Size);
        else PendingBytes += slice.Size;
    }

    /// <summary>Call after observing fence or timeline completion, never just after queue submission.</summary>
    public void Collect(ulong completedSubmission)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfLessThan(completedSubmission, _completed);
        _completed = completedSubmission;
        while (_pending.TryPeek(out var range, out var lastUse) && lastUse <= _completed)
        {
            range.Page.Ranges.Free(range.Offset);
            _pending.Dequeue();
            PendingBytes -= range.Size;
            Release(range.Page, range.Size);
        }
    }

    private Page? CandidateAfter(int slot, ulong size)
    {
        if (_maximum[1] < size) return null;
        int node = 1;
        if (slot >= 0)
        {
            // Ascend until an unvisited right subtree can satisfy the request.
            node = _pages.Length + slot;
            while ((node & 1) != 0 || _maximum[node + 1] < size)
            {
                node >>= 1;
                if (node == 0) return null;
            }
            node++;
        }
        while (node < _pages.Length)
        {
            node <<= 1;
            if (_maximum[node] < size) node++;
        }
        return _pages[node - _pages.Length];
    }

    private void Update(int slot, ulong space)
    {
        int node = _pages.Length + slot;
        while (_maximum[node] != space)
        {
            _maximum[node] = space;
            if (node == 1) return;
            space = Math.Max(space, _maximum[node ^ 1]);
            node >>= 1;
        }
    }

    private void RebuildIndex(int length)
    {
        var previous = _pages;
        if (length != _pages.Length)
        {
            var tree = new ulong[checked(length * 2)];
            _pages = new Page?[length];
            _maximum = tree;
        }
        else Array.Clear(_maximum);

        int next = 0;
        for (int i = 0; i < _usedSlots; i++)
        {
            if (previous[i] is not { } page) continue;
            page.Slot = next;
            _pages[next] = page;
            if (page.Strategy == Strategy) _maximum[_pages.Length + next] = page.Capacity - page.Requested;
            next++;
        }
        if (previous == _pages) Array.Clear(_pages, next, _usedSlots - next);
        _usedSlots = next;
        for (int i = _pages.Length - 1; i > 0; i--)
            _maximum[i] = Math.Max(_maximum[2 * i], _maximum[2 * i + 1]);
    }

    private void Release(Page page, ulong size)
    {
        page.Requested -= size;
        if (page.Requested == 0)
        {
            // Cache at most one empty, normal-sized block for the current strategy.
            if (_idle != null || page.Strategy != Strategy || page.Capacity != _blockSize)
            {
                Destroy(page);
                return;
            }
            _idle = page;
        }
        if (page.Strategy == Strategy) Update(page.Slot, page.Capacity - page.Requested);
    }

    private void Destroy(Page page)
    {
        if (page.Slot >= 0)
        {
            Update(page.Slot, 0);
            _pages[page.Slot] = null;
            _pageCount--;
            if (_pageCount == 0) _usedSlots = 0;
        }
        CapacityBytes -= page.Capacity;
        BlockCount--;
        page.Dispose();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        if (_pending.Count != 0 || _live.Count != 0)
        {
            throw new InvalidOperationException("Retire all slices and collect their completed submissions first.");
        }
        TrimIdle();
        _pages = [];
        _maximum = [];
        _live.TrimExcess();
        _pending.TrimExcess();
        _disposed = true;
        OnDisposed?.Invoke();
    }
}
