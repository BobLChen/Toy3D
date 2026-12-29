using System.Numerics;

namespace BufferRanges;

/// <summary>Single-threaded binary buddy allocator with one-byte minimum blocks.</summary>
public sealed class BuddyAllocator : IRangeAllocator
{
    // Negative index means allocated. A free entry points into its order's dense list.
    private readonly record struct Block(int Order, int Index);

    private readonly ulong _capacity;
    private readonly ulong _largestBlock;
    private readonly List<ulong>?[] _free;
    private readonly Dictionary<ulong, Block> _blocks = [];
    private ulong _availableOrders;
    private bool _wholeRange;
    private bool _disposed;

    public BuddyAllocator(ulong capacity)
    {
        ArgumentOutOfRangeException.ThrowIfZero(capacity);
        _capacity = capacity;
        int highest = BitOperations.Log2(capacity);
        _largestBlock = 1UL << highest;
        _free = new List<ulong>?[highest + 1];

        // Tile an arbitrary capacity with aligned roots without ever rounding past its end.
        ulong remaining = capacity;
        while (remaining != 0)
        {
            int order = BitOperations.Log2(remaining);
            AddFree(capacity - remaining, order);
            remaining -= 1UL << order;
        }
    }

    /// <summary>Total bytes held by live allocations, including rounding and alignment.</summary>
    public ulong ReservedBytes { get; private set; }

    public bool TryAllocate(ulong size, ulong alignment, out ulong offset)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfZero(size);
        if (!BitOperations.IsPow2(alignment))
            throw new ArgumentOutOfRangeException(nameof(alignment));

        offset = 0;
        if (_wholeRange || size > _capacity - ReservedBytes) return false;

        ulong required = Math.Max(size, alignment);
        if (required > _largestBlock)
        {
            // A fresh page must accommodate an exact-sized, non-power-of-two buffer.
            // Offset zero also satisfies alignments larger than the entire page.
            if (ReservedBytes != 0) return false;
            _wholeRange = true;
            ReservedBytes = _capacity;
            return true;
        }

        int target = BitOperations.Log2(BitOperations.RoundUpToPowerOf2(required));
        ulong candidates = _availableOrders & (ulong.MaxValue << target);
        if (candidates == 0) return false;

        int order = BitOperations.TrailingZeroCount(candidates);
        var list = _free[order]!;
        offset = list[^1];
        RemoveFree(order, list.Count - 1);
        while (order > target)
        {
            order--;
            AddFree(offset + (1UL << order), order);
        }
        _blocks[offset] = new Block(target, -1);
        ReservedBytes += 1UL << target;
        return true;
    }

    public void Free(ulong offset)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_wholeRange && offset == 0)
        {
            _wholeRange = false;
            ReservedBytes = 0;
            return;
        }
        if (!_blocks.TryGetValue(offset, out var block) || block.Index >= 0)
            throw new ArgumentException("Unknown or already released offset.", nameof(offset));

        int order = block.Order;
        ReservedBytes -= 1UL << order;
        _blocks.Remove(offset);
        while (order < _free.Length - 1)
        {
            ulong buddy = offset ^ (1UL << order);
            if (!_blocks.TryGetValue(buddy, out var sibling) || sibling.Index < 0 || sibling.Order != order)
                break;

            RemoveFree(order, sibling.Index);
            _blocks.Remove(buddy);
            offset = Math.Min(offset, buddy);
            order++;
        }
        AddFree(offset, order);
    }

    private void AddFree(ulong offset, int order)
    {
        var list = _free[order] ??= [];
        _blocks.Add(offset, new Block(order, list.Count));
        list.Add(offset);
        _availableOrders |= 1UL << order;
    }

    private void RemoveFree(int order, int index)
    {
        var list = _free[order]!;
        int last = list.Count - 1;
        if (index != last)
        {
            list[index] = list[last];
            _blocks[list[index]] = new Block(order, index);
        }
        list.RemoveAt(last);
        if (last == 0) _availableOrders &= ~(1UL << order);
    }

    public void Dispose()
    {
        _disposed = true;
        _blocks.Clear();
        Array.Clear(_free);
        ReservedBytes = 0;
    }
}
