namespace Toy3D.Assets;

public sealed class AssetLease<T> : IDisposable where T : class
{
    private Action? _release;
    private T? _value;
    public T Value => _value ?? throw new ObjectDisposedException(nameof(AssetLease<T>));

    internal AssetLease(T value, Action release) => (_value, _release) = (value, release);

    public void Dispose()
    {
        _value = null;
        Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}

/// <summary>One loader per key, including concurrent callers. Active leases may temporarily exceed the budget.</summary>
public sealed class ResourceCache(long budgetBytes = 0) : IDisposable
{
    private sealed class Entry(Lazy<(object Value, long Size)> load)
    {
        public readonly Lazy<(object Value, long Size)> Load = load;
        public int Users;
        public bool Counted;
        public bool Removed;
        public long LastUse;
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<(Type, string), Entry> _cache = [];
    private long _clock;
    private long _bytes;
    private bool _closed;
    public long BudgetBytes { get; } = budgetBytes >= 0 ? budgetBytes : throw new ArgumentOutOfRangeException(nameof(budgetBytes));
    public long ResidentBytes { get { lock (_gate) return _bytes; } }
    public int Count { get { lock (_gate) return _cache.Count; } }

    public AssetLease<T> Acquire<T>(string key, Func<(T Value, long Bytes)> loader) where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(loader);
        var id = (typeof(T), key);
        Entry entry;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            if (!_cache.TryGetValue(id, out entry!))
            {
                entry = new(new(() =>
                {
                    var (value, size) = loader();
                    if (size < 0 || value == null)
                    {
                        (value as IDisposable)?.Dispose();
                        throw new InvalidDataException("Invalid asset or byte count.");
                    }
                    return (value, size);
                }));
                _cache.Add(id, entry);
            }
            entry.Users++;
        }

        T result;
        try { result = (T)entry.Load.Value.Value; }
        catch
        {
            lock (_gate)
            {
                entry.Users--;
                if (!entry.Removed) Remove(id, entry);
            }
            throw;
        }
        lock (_gate)
        {
            if (!entry.Counted)
            {
                entry.Counted = true;
                _bytes += entry.Load.Value.Size;
            }
            Evict();
        }
        return new(result, () =>
        {
            lock (_gate)
            {
                entry.LastUse = ++_clock;
                if (--entry.Users != 0) return;
                if (entry.Removed) Release(entry);
                else Evict();
            }
        });
    }

    public Task<AssetLease<T>> AcquireAsync<T>(string key, Func<(T Value, long Bytes)> loader,
        CancellationToken cancellation = default) where T : class => Task.Run(() =>
    {
        var lease = Acquire(key, loader);
        if (!cancellation.IsCancellationRequested) return lease;
        lease.Dispose();
        throw new OperationCanceledException(cancellation);
    }, cancellation);

    public void Invalidate(string prefix)
    {
        lock (_gate)
            foreach (var (id, entry) in _cache.ToArray())
                if (id.Item2.StartsWith(prefix, StringComparison.Ordinal)) Remove(id, entry);
    }

    private void Evict()
    {
        while (_bytes > BudgetBytes || BudgetBytes == 0)
        {
            (Type, string) candidate = default;
            Entry? oldest = null;
            foreach (var (id, item) in _cache)
                if (item.Users == 0 && (oldest == null || item.LastUse < oldest.LastUse))
                {
                    candidate = id;
                    oldest = item;
                }
            if (oldest == null) break;
            Remove(candidate, oldest);
        }
    }

    private void Remove((Type, string) id, Entry entry)
    {
        _cache.Remove(id);
        entry.Removed = true;
        if (entry.Users == 0 && entry.Counted) Release(entry);
    }

    private void Release(Entry entry)
    {
        _bytes -= entry.Load.Value.Size;
        (entry.Load.Value.Value as IDisposable)?.Dispose();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _closed = true;
            Invalidate("");
        }
    }
}
