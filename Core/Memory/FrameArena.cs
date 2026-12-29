using System.Buffers;
using System.Runtime.CompilerServices;

namespace Toy3D.Core.Memory;

/// <summary>Reusable contiguous scratch space. Spans expire at Reset or Dispose.</summary>
public sealed class FrameArena<T> : IDisposable
{
    private T[]? _items;
    public int Capacity { get; }
    public int Used { get; private set; }
    public int Peak { get; private set; }

    public FrameArena(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        Capacity = capacity;
        _items = ArrayPool<T>.Shared.Rent(capacity);
    }

    public Span<T> Allocate(int count)
    {
        ObjectDisposedException.ThrowIf(_items == null, this);
        if ((uint)count > Capacity - Used) throw new ArgumentOutOfRangeException(nameof(count));
        var result = _items.AsSpan(Used, count);
        Used += count;
        Peak = Math.Max(Used, Peak);
        return result;
    }

    public void Reset()
    {
        ObjectDisposedException.ThrowIf(_items == null, this);
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>()) _items.AsSpan(0, Used).Clear();
        Used = 0;
    }

    public void Dispose()
    {
        if (_items == null) return;
        ArrayPool<T>.Shared.Return(_items, RuntimeHelpers.IsReferenceOrContainsReferences<T>());
        _items = null;
    }
}

/// <summary>Single-threaded reuse of managed objects, with exact ownership checks.</summary>
public sealed class ObjectPool<T> where T : class, new()
{
    private readonly HashSet<T> _live = new(ReferenceEqualityComparer.Instance);
    private readonly Stack<T> _idle = [];
    private readonly Action<T> _reset;
    private readonly int _capacity;
    public int Live => _live.Count;
    public int Retained => _idle.Count;

    public ObjectPool(int capacity, Action<T> reset)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _capacity = capacity;
        _reset = reset ?? throw new ArgumentNullException(nameof(reset));
    }

    public T Rent()
    {
        var item = _idle.TryPop(out var cached) ? cached : new T();
        _live.Add(item);
        return item;
    }

    public void Return(T item)
    {
        if (!_live.Remove(item)) throw new ArgumentException("Foreign or already returned item.", nameof(item));
        _reset(item);
        if (_idle.Count < _capacity) _idle.Push(item);
    }
}
