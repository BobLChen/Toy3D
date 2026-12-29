using System.Numerics;

namespace BufferRanges;

/// <summary>Address-ordered first fit with immediate coalescing. Single-threaded.</summary>
public sealed class FirstFitAllocator : IRangeAllocator
{
    private readonly record struct Gap(ulong Start, ulong End);

    private readonly List<Gap> _free;
    private readonly Dictionary<ulong, ulong> _ends = [];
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

        for (int i = 0; i < _free.Count; i++)
        {
            var gap = _free[i];
            ulong padding = unchecked(0UL - gap.Start) & (alignment - 1);
            ulong length = gap.End - gap.Start;
            if (padding > length || size > length - padding)
            {
                continue;
            }

            offset = gap.Start + padding;
            ulong end = offset + size;
            _ends.Add(offset, end);
            if (end == gap.End)
            {
                _free.RemoveAt(i);
            }
            else
            {
                _free[i] = new Gap(end, gap.End);
            }
            if (padding != 0)
            {
                _free.Insert(i, new Gap(gap.Start, offset));
            }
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

        int i = 0;
        while (i < _free.Count && _free[i].Start < offset)
        {
            i++;
        }
        if (i < _free.Count && end == _free[i].Start)
        {
            end = _free[i].End;
            _free.RemoveAt(i);
        }
        if (i > 0 && _free[i - 1].End == offset)
        {
            _free[i - 1] = new Gap(_free[i - 1].Start, end);
        }
        else
        {
            _free.Insert(i, new Gap(offset, end));
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _free.Clear();
        _ends.Clear();
    }
}
