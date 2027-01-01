using System.Runtime.ExceptionServices;

namespace Toy3D.Assets;

public sealed class AssetLease<T> : IDisposable where T : class
{
    private ResourceCache.Entry? _entry;
    internal AssetLease(ResourceCache.Entry entry) => _entry = entry;
    public T Value => (T)(Volatile.Read(ref _entry)?.Value ?? throw new ObjectDisposedException(nameof(AssetLease<T>)));

    public void Dispose() => Interlocked.Exchange(ref _entry, null)?.Release();
}

/// <summary>One loader per key, including concurrent callers. Active leases may temporarily exceed the budget.</summary>
public sealed class ResourceCache(long budgetBytes = 0) : IDisposable
{
    internal sealed class Entry(ResourceCache owner, (Type, string) key)
    {
        internal readonly (Type Type, string Key) Id = key;
        internal TaskCompletionSource<ExceptionDispatchInfo?>? Loading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int LoaderThread;
        internal int Users;
        internal bool Removed;
        internal object? Value;
        internal long Size;
        internal LinkedListNode<Entry>? Idle;
        internal void Release() => owner.Release(this);
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<(Type, string), Entry> _cache = [];
    // Only idle entries are linked. A cache hit unlinks its node in O(1)
    // and the final lease reuses it at the most recently used end.
    private readonly LinkedList<Entry> _idle = new();
    private long _bytes;
    private bool _closed;
    public long BudgetBytes { get; } = budgetBytes >= 0 ? budgetBytes : throw new ArgumentOutOfRangeException(nameof(budgetBytes));
    public long ResidentBytes { get { lock (_gate) return _bytes; } }
    public int Count { get { lock (_gate) return _cache.Count; } }

    public AssetLease<T> Acquire<T>(string key, Func<(T Value, long Bytes)> loader) where T : class
    {
        var entry = Reserve(key, loader, out bool start, out var pending);
        try
        {
            if (start) Load(entry, loader);
            pending?.GetAwaiter().GetResult()?.Throw();
            return new(entry);
        }
        catch
        {
            Release(entry);
            throw;
        }
    }

    /// <summary>Cancellation releases only this caller's reservation. Other callers share the in-flight decode.</summary>
    public async Task<AssetLease<T>> AcquireAsync<T>(string key, Func<(T Value, long Bytes)> loader,
        CancellationToken cancellation = default) where T : class
    {
        cancellation.ThrowIfCancellationRequested();
        var entry = Reserve(key, loader, out bool start, out var pending);
        try
        {
            if (start) QueueLoad(entry, loader);
            if (pending != null) (await pending.WaitAsync(cancellation).ConfigureAwait(false))?.Throw();
            cancellation.ThrowIfCancellationRequested();
            return new(entry);
        }
        catch
        {
            Release(entry);
            throw;
        }
    }

    private Entry Reserve<T>(string key, Func<(T Value, long Bytes)> loader, out bool start,
        out Task<ExceptionDispatchInfo?>? pending) where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(loader);
        var id = (typeof(T), key);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            start = !_cache.TryGetValue(id, out var entry);
            if (entry == null)
            {
                entry = new(this, id);
                _cache.Add(id, entry);
            }
            else if (entry.LoaderThread == Environment.CurrentManagedThreadId)
                throw new InvalidOperationException("An asset loader cannot acquire its own key.");
            if (entry.Idle?.List != null) _idle.Remove(entry.Idle);
            entry.Users++;
            pending = entry.Loading?.Task;
            return entry;
        }
    }

    private void QueueLoad<T>(Entry entry, Func<(T Value, long Bytes)> loader) where T : class =>
        _ = Task.Run(() => Load(entry, loader));

    private void Load<T>(Entry entry, Func<(T Value, long Bytes)> loader) where T : class
    {
        var ready = entry.Loading!;
        List<IDisposable>? retired = null;
        T? value = null;
        try
        {
            lock (_gate)
            {
                if (entry.Users == 0)
                {
                    Detach(entry);
                    ready.SetResult(null);
                    return;
                }
                entry.LoaderThread = Environment.CurrentManagedThreadId;
            }

            (value, long size) = loader();
            if (size < 0 || value == null) throw new InvalidDataException("Invalid asset or byte count.");
            lock (_gate)
            {
                if (entry.Users == 0) Detach(entry);
                else
                {
                    _bytes = checked(_bytes + size);
                    entry.Value = value;
                    entry.Size = size;
                    value = null; // Ownership has passed to the cache.
                    while (_bytes > BudgetBytes && _idle.First is { } oldest)
                        Remove(oldest.Value, ref retired);
                }
                entry.LoaderThread = 0;
                entry.Loading = null;
            }
            // No callback into engine, plug-in or GPU code while the cache is locked.
            if (value is IDisposable abandoned)
            {
                value = null;
                abandoned.Dispose();
            }
            DisposeAll(retired);
            ready.SetResult(null);
        }
        catch (Exception error)
        {
            lock (_gate)
            {
                if (entry.Value == null) Detach(entry);
            }
            try { (value as IDisposable)?.Dispose(); }
            catch (Exception cleanup) { error = new AggregateException(error, cleanup); }
            // A canceled final waiter may never observe this result.
            ready.SetResult(ExceptionDispatchInfo.Capture(error));
        }
    }

    private void Release(Entry entry)
    {
        lock (_gate)
        {
            if (--entry.Users != 0 || entry.Value == null) return;
            if (!entry.Removed && BudgetBytes != 0 && _bytes <= BudgetBytes)
            {
                _idle.AddLast(entry.Idle ??= new(entry));
                return;
            }
            Detach(entry);
            _bytes -= entry.Size;
        }
        (entry.Value as IDisposable)?.Dispose();
    }

    public void Invalidate(string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        InvalidateWhere(key => key.StartsWith(prefix, StringComparison.Ordinal));
    }

    internal void InvalidateWhere(Predicate<string> match)
    {
        List<IDisposable>? retired = null;
        lock (_gate)
            foreach (var entry in _cache.Values)
                if (match(entry.Id.Key)) Remove(entry, ref retired);
        DisposeAll(retired);
    }

    private void Detach(Entry entry)
    {
        // An invalidated entry can finish after a replacement was installed.
        if (entry.Removed) return;
        entry.Removed = true;
        _cache.Remove(entry.Id);
        if (entry.Idle?.List != null) _idle.Remove(entry.Idle);
    }

    private void Remove(Entry entry, ref List<IDisposable>? retired)
    {
        Detach(entry);
        if (entry.Users != 0 || entry.Value == null) return;
        _bytes -= entry.Size;
        if (entry.Value is IDisposable resource) (retired ??= []).Add(resource);
    }

    private static void DisposeAll(List<IDisposable>? retired)
    {
        if (retired == null) return;
        List<Exception>? errors = null;
        foreach (var item in retired)
        {
            try { item.Dispose(); }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        if (errors != null) throw new AggregateException("Asset cleanup failed.", errors);
    }

    public void Dispose()
    {
        List<IDisposable>? retired = null;
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            foreach (var entry in _cache.Values) Remove(entry, ref retired);
        }
        DisposeAll(retired);
    }
}
