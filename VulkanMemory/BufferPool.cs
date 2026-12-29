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
        public int InUse;

        public void Dispose()
        {
            Ranges.Dispose();
            Block.Dispose();
        }
    }

    private readonly ulong _blockSize;
    private readonly Func<ulong, IBufferBlock> _createBlock;
    private readonly List<Page> _pages = [];
    private readonly Dictionary<ulong, Page> _live = [];
    private readonly PriorityQueue<(Page Page, ulong Offset), ulong> _pending = new();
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
    public ulong CapacityBytes
    {
        get
        {
            ulong bytes = 0;
            foreach (var page in _pages) bytes += page.Capacity;
            return bytes;
        }
    }
    public int BlockCount => _pages.Count;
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
        Strategy = strategy;
        if (_idle != null)
        {
            _pages.Remove(_idle);
            _idle.Dispose();
            _idle = null;
        }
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
        foreach (var existing in _pages)
        {
            if (existing.Strategy == Strategy && TryAllocate(existing, id, size, alignment, out var slice))
            {
                return slice;
            }
        }

        ulong capacity = Math.Max(_blockSize, size);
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
            _pages.Add(page);
            return slice;
        }
        catch
        {
            ranges?.Dispose();
            block.Dispose();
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

        _live.Add(id, page);
        if (_idle == page)
        {
            _idle = null;
        }
        page.InUse++;
        slice = new BufferSlice(this, id, page.Block.Buffer, offset, size);
        return true;
    }

    public void Write(BufferSlice slice, ReadOnlySpan<byte> data)
    {
        var page = GetLivePage(slice);
        if ((ulong)data.Length > slice.Size)
        {
            throw new ArgumentOutOfRangeException(nameof(data));
        }
        if (!data.IsEmpty)
        {
            page.Block.Write(slice.Offset, data);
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
        _live.Remove(slice.Id);
        if (lastSubmission <= _completed)
        {
            Release(page, slice.Offset);
        }
        else
        {
            _pending.Enqueue((page, slice.Offset), lastSubmission);
        }
    }

    /// <summary>Call after observing fence or timeline completion, never just after queue submission.</summary>
    public void Collect(ulong completedSubmission)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfLessThan(completedSubmission, _completed);
        _completed = completedSubmission;
        while (_pending.TryPeek(out var range, out var lastUse) && lastUse <= _completed)
        {
            _pending.Dequeue();
            Release(range.Page, range.Offset);
        }
    }

    private void Release(Page page, ulong offset)
    {
        page.Ranges.Free(offset);
        page.InUse--;
        if (page.InUse != 0)
        {
            return;
        }

        // Cache at most one empty, normal-sized block for the current strategy.
        if (_idle == null && page.Strategy == Strategy && page.Capacity == _blockSize)
        {
            _idle = page;
            return;
        }
        _pages.Remove(page);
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
        foreach (var page in _pages)
        {
            page.Dispose();
        }
        _pages.Clear();
        _idle = null;
        _disposed = true;
    }
}
