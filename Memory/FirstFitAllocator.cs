using System.Numerics;

namespace BufferRanges;

/// <summary>Address-ordered first fit with immediate coalescing. Single-threaded.</summary>
public sealed class FirstFitAllocator : IRangeAllocator
{
    private readonly record struct Gap(ulong Start, ulong End);

    private readonly List<Gap> _free;
    private readonly Dictionary<ulong, ulong> _ends = [];
    // Bounds on every gap before the last. While they consist only of padding,
    // no address there can meet the strictest alignment that produced it.
    // A free can introduce an arbitrary gap, disabling the alignment shortcut.
    private ulong _maxLength;
    private ulong _paddingAlignment = 1;
    private bool _disposed;

    public FirstFitAllocator(ulong capacity)
    {
        ArgumentOutOfRangeException.ThrowIfZero(capacity);
        _free = [new Gap(0, capacity)];
    }

    public bool TryAllocate(ulong size, ulong alignment, out ulong offset)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfZero(size);
        if (!BitOperations.IsPow2(alignment))
        {
            throw new ArgumentOutOfRangeException(nameof(alignment));
        }

        int last = _free.Count - 1;
        bool tailOnly = size > _maxLength || (_paddingAlignment != 0 && alignment >= _paddingAlignment);
        int start = last > 0 && tailOnly ? last : 0;
        for (int i = start; i <= last; i++)
        {
            var gap = _free[i];
            ulong length = gap.End - gap.Start;
            if (size > length) continue;
            ulong padding = unchecked(0UL - gap.Start) & (alignment - 1);
            if (padding > length - size) continue;

            offset = gap.Start + padding;
            ulong end = offset + size;
            _ends.Add(offset, end);
            if (padding != 0)
            {
                _free[i] = new Gap(gap.Start, offset);
                if (end < gap.End)
                {
                    _free.Insert(i + 1, new Gap(end, gap.End));
                    if (i == last)
                    {
                        _maxLength = Math.Max(_maxLength, padding);
                        if (_paddingAlignment != 0) _paddingAlignment = Math.Max(_paddingAlignment, alignment);
                    }
                }
            }
            else if (end == gap.End) _free.RemoveAt(i);
            else _free[i] = new Gap(end, gap.End);
            return true;
        }

        offset = 0;
        return false;
    }

    public void Free(ulong offset)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_ends.Remove(offset, out ulong end))
        {
            throw new ArgumentException("Unknown or already released offset.", nameof(offset));
        }

        int i = LowerBound(offset);
        bool left = i > 0 && _free[i - 1].End == offset;
        bool right = i < _free.Count && end == _free[i].Start;
        bool append = !left && i == _free.Count;
        if (right) end = _free[i].End;
        if (left)
        {
            if (right) _free.RemoveAt(i);
            i--;
            _free[i] = new Gap(_free[i].Start, end);
        }
        else if (right) _free[i] = new Gap(offset, end);
        else _free.Insert(i, new Gap(offset, end));

        if (_free.Count == 1)
        {
            _maxLength = 0;
            _paddingAlignment = 1;
        }
        else if (i < _free.Count - 1 || append)
        {
            // Appending makes the former last gap part of the bounded prefix.
            var gap = _free[append ? i - 1 : i];
            _maxLength = Math.Max(_maxLength, gap.End - gap.Start);
            _paddingAlignment = 0;
        }
    }

    private int LowerBound(ulong offset)
    {
        int lo = 0, hi = _free.Count;
        if (hi == 0 || offset < _free[0].Start) return 0;
        if (hi == 1 || offset < _free[1].Start) return 1;
        if (offset > _free[hi - 1].Start) return hi;
        if (offset > _free[hi - 2].Start) return hi - 1;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (_free[mid].Start < offset) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    public void Dispose()
    {
        _disposed = true;
        _free.Clear();
        _ends.Clear();
    }
}
