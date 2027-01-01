using System.Runtime.ExceptionServices;

namespace Toy3D.Assets;

public sealed class AssetLease<T> : IDisposable where T : class
{
    private ResourceCache.Entry? _entry;
    internal AssetLease(ResourceCache.Entry entry) => _entry = entry;
    public T Value => (T)(Volatile.Read(ref _entry)?.Value ?? throw new ObjectDisposedException(nameof(AssetLease<T>)));

    public void Dispose() => Interlocked.Exchange(ref _entry, null)?.Release();
}

// Project records are immutable. A path-only rename can keep a decoded object,
// while a repaired blob must replace it even if the source revision is unchanged.
internal readonly record struct ResourceKey(AssetRecord? Asset, string? Name = null)
{
    public bool Equals(ResourceKey other) => Name == other.Name && (ReferenceEquals(Asset, other.Asset) ||
        Asset is not null && other.Asset is not null && SameContent(Asset, other.Asset));

    internal static bool SameContent(AssetRecord a, AssetRecord b) => a.Id == b.Id && a.Revision == b.Revision &&
        a.Blob == b.Blob && a.Kind == b.Kind && a.Length == b.Length && a.Storage == b.Storage;

    public override int GetHashCode() => Asset is null ? Name?.GetHashCode() ?? 0 :
        Name == null ? Asset.Id.GetHashCode() : HashCode.Combine(Asset.Id, Name);
}

/// <summary>One loader per key, including concurrent callers. Active leases may temporarily exceed the budget.</summary>
public sealed class ResourceCache(long budgetBytes = 0) : IDisposable
{
    internal readonly record struct Identity(Type Type, ResourceKey Key)
    {
        public bool Equals(Identity other) => Type == other.Type && Key.Equals(other.Key);
        public override int GetHashCode() => HashCode.Combine(Type, Key.GetHashCode());
    }

    internal sealed class Entry(ResourceCache owner, Identity key)
    {
        internal readonly Identity Id = key;
        internal TaskCompletionSource<ExceptionDispatchInfo?>? Waiters;
        internal Loader? Active;
        internal int Users;
        internal bool Removed;
        internal object? Value;
        internal long Size;
        internal LinkedListNode<Entry>? Idle;
        internal void Release() => owner.Release(this);
    }

    // A synchronous decoder can request another asset on a different worker. The
    // current scope flows with ExecutionContext, and links also connect unrelated
    // roots that started concurrently. Only unfinished requests need tracking.
    internal sealed class Loader
    {
        internal int Thread = Environment.CurrentManagedThreadId;
        internal List<Entry>? Requests;

        internal void Link(Entry target)
        {
            if (target.Active == this || ReachesCaller(target.Active))
                throw new InvalidOperationException("Cyclic asset load dependency.");
            (Requests ??= []).Add(target);
        }

        private bool ReachesCaller(Loader? start)
        {
            if (start?.Requests is not { Count: > 0 }) return false;
            HashSet<Loader> visited = [start];
            Stack<Loader> pending = new();
            pending.Push(start);
            while (pending.TryPop(out var loader))
            {
                if (loader.Requests == null) continue;
                foreach (var request in loader.Requests)
                {
                    if (request.Active is not { } next) continue;
                    if (next == this) return true;
                    if (visited.Add(next)) pending.Push(next);
                }
            }
            return false;
        }

        internal void Close()
        {
            Thread = 0;
            Requests = null; // A captured execution context must not keep resources alive.
        }
    }

    private readonly AsyncLocal<Loader?> _caller = new();
    private readonly Lock _gate = new();
    private readonly Dictionary<Identity, Entry> _cache = [];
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
        ArgumentNullException.ThrowIfNull(loader);
        return Acquire(new ResourceKey(null, key), loader, static callback => callback());
    }

    internal AssetLease<T> Acquire<T, TState>(ResourceKey key, TState state, Func<TState, (T Value, long Bytes)> loader)
        where T : class
    {
        var entry = Reserve<T>(key, false, out bool start, out var pending, out var caller);
        try
        {
            if (start) Load(entry, state, loader)?.Throw();
            pending?.GetAwaiter().GetResult()?.Throw();
            return new(entry);
        }
        catch
        {
            Release(entry);
            throw;
        }
        finally
        {
            if (caller != null) lock (_gate) caller.Requests?.Remove(entry);
        }
    }

    /// <summary>Cancellation releases only this caller's reservation. Other callers share the in-flight decode.</summary>
    public Task<AssetLease<T>> AcquireAsync<T>(string key, Func<(T Value, long Bytes)> loader,
        CancellationToken cancellation = default) where T : class =>
        AcquireAsync(new ResourceKey(null, key), loader, cancellation);

    internal async Task<AssetLease<T>> AcquireAsync<T>(ResourceKey key, Func<(T Value, long Bytes)> loader,
        CancellationToken cancellation) where T : class
    {
        cancellation.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(loader);
        var entry = Reserve<T>(key, true, out bool start, out var pending, out var caller);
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
        finally
        {
            if (caller != null) lock (_gate) caller.Requests?.Remove(entry);
        }
    }

    private Entry Reserve<T>(ResourceKey key, bool queue, out bool start,
        out Task<ExceptionDispatchInfo?>? pending, out Loader? caller) where T : class
    {
        if (key.Asset is null) ArgumentException.ThrowIfNullOrWhiteSpace(key.Name, nameof(key));
        var id = new Identity(typeof(T), key);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            start = !_cache.TryGetValue(id, out var entry);
            if (entry == null)
            {
                entry = new(this, id);
                _cache.Add(id, entry);
            }
            else if (entry.Value != null)
            {
                if (entry.Idle?.List != null) _idle.Remove(entry.Idle);
                entry.Users++;
                pending = null;
                caller = null;
                return entry;
            }
            else if (entry.Active?.Thread == Environment.CurrentManagedThreadId)
                throw new InvalidOperationException("An asset loader cannot acquire its own key.");
            caller = _caller.Value is { Thread: not 0 } scope ? scope : null;
            caller?.Link(entry);
            // An uncontended synchronous decode has no waiters and needs no completion source.
            pending = !start || queue
                ? (entry.Waiters ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task : null;
            entry.Users++;
            return entry;
        }
    }

    private void QueueLoad<T>(Entry entry, Func<(T Value, long Bytes)> loader) where T : class =>
        _ = Task.Run(() => { Load(entry, loader, static callback => callback()); });

    private ExceptionDispatchInfo? Load<T, TState>(Entry entry, TState state, Func<TState, (T Value, long Bytes)> loader) where T : class
    {
        TaskCompletionSource<ExceptionDispatchInfo?>? ready = null;
        List<IDisposable>? retired = null;
        T? value = null;
        try
        {
            lock (_gate)
            {
                if (entry.Users == 0)
                {
                    Detach(entry);
                    entry.Waiters?.SetResult(null);
                    return null;
                }
                entry.Active = new();
            }

            var previous = _caller.Value;
            long size;
            _caller.Value = entry.Active;
            try { (value, size) = loader(state); }
            finally { _caller.Value = previous; }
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
                entry.Active.Close();
                entry.Active = null;
                ready = entry.Waiters;
                entry.Waiters = null;
            }
            // No callback into engine, plug-in or GPU code while the cache is locked.
            if (value is IDisposable abandoned)
            {
                value = null;
                abandoned.Dispose();
            }
            DisposeAll(retired);
            ready?.SetResult(null);
            return null;
        }
        catch (Exception error)
        {
            lock (_gate)
            {
                entry.Active?.Close();
                entry.Active = null;
                ready ??= entry.Waiters;
                entry.Waiters = null;
                if (entry.Value == null) Detach(entry);
            }
            try { (value as IDisposable)?.Dispose(); }
            catch (Exception cleanup) { error = new AggregateException(error, cleanup); }
            // A canceled final waiter may never observe this result.
            var failure = ExceptionDispatchInfo.Capture(error);
            ready?.SetResult(failure);
            return failure;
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
        InvalidateWhere(key => key.Asset is null && key.Name!.StartsWith(prefix, StringComparison.Ordinal));
    }

    internal void InvalidateWhere(Predicate<ResourceKey> match)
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
