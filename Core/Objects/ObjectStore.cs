namespace Toy3D.Core.Objects;

/// <summary>An isolated, single-threaded object graph. Mutation is forbidden during lifecycle callbacks.</summary>
public sealed class ObjectStore : IDisposable
{
    private readonly Dictionary<Guid, LinkedListNode<EngineObject>> _byId = [];
    private readonly LinkedList<EngineObject> _ordered = [];
    private int _readers;
    private bool _busy;
    private bool _disposed;

    public int Count => _byId.Count;
    public IEnumerable<EngineObject> Objects
    {
        get { foreach (var item in _ordered) yield return item; }
    }

    public T? Find<T>(Guid id) where T : EngineObject =>
        _byId.TryGetValue(id, out var node) ? node.Value as T : null;

    public T Create<T>(string? name = null) where T : EngineObject, new()
    {
        using var guard = GuardMembership();
        var value = new T();
        if (name != null) value.Name = name;
        guard.Attach(value, Guid.NewGuid());
        try { value.Activate(); }
        catch (Exception error)
        {
            try { Remove(_ordered.Last!); }
            catch (Exception cleanup) { throw new AggregateException(error, cleanup); }
            throw;
        }
        return value;
    }

    public bool Destroy(EngineObject value)
    {
        ArgumentNullException.ThrowIfNull(value);
        using var guard = GuardMembership();
        if (!value.IsAlive) return false;
        if (value.Owner != this) throw new ArgumentException("Object belongs to another store.", nameof(value));
        Remove(_byId[value.Id]);
        return true;
    }

    private void Attach(EngineObject value, Guid id)
    {
        if (id == Guid.Empty || _byId.ContainsKey(id)) throw new InvalidDataException($"Invalid or duplicate object id {id}.");
        value.Attach(this, id);
        _byId.Add(id, _ordered.AddLast(value));
    }

    private void Remove(LinkedListNode<EngineObject> node)
    {
        _ordered.Remove(node);
        _byId.Remove(node.Value.Id);
        node.Value.Detach();
    }

    // A getter may take another snapshot. Neither traversal may invalidate the other's enumerator.
    internal ReadGuard BeginRead()
    {
        CheckReadable();
        ++_readers;
        return new(this);
    }

    internal readonly ref struct ReadGuard(ObjectStore store)
    {
        public void Dispose()
        {
            if (store != null) --store._readers;
        }
    }

    // Property accessors can run arbitrary script code during a compound edit.
    internal MembershipGuard GuardMembership()
    {
        CheckWritable();
        _busy = true;
        return new(this);
    }

    internal readonly ref struct MembershipGuard(ObjectStore store)
    {
        public void Reserve(int count) => store._byId.EnsureCapacity(count);

        // Only the batch owner may attach, activate and roll back while the graph is incomplete.
        public void Attach(EngineObject value, Guid id) => store.Attach(value, id);

        public void ActivateAll(IEnumerable<EngineObject>? batch = null)
        {
            foreach (var value in batch ?? store._ordered) value.Activate();
        }

        public void Rollback(EngineObject value)
        {
            if (value.Owner != store) throw new InvalidOperationException("Object does not belong to this batch's store.");
            store.Remove(store._byId[value.Id]);
        }

        public void Dispose() => store._busy = false;
    }

    private void CheckReadable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_busy) throw new InvalidOperationException("The object graph is being modified.");
    }

    /// <summary>Check before a compound edit that also changes state outside this store.</summary>
    public void CheckWritable()
    {
        CheckReadable();
        if (_readers != 0) throw new InvalidOperationException("Cannot modify a store during a snapshot.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        CheckWritable();
        _disposed = true;
        List<Exception>? errors = null;
        while (_ordered.Last is { } node)
        {
            try { Remove(node); }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        if (_byId.Capacity > 256) _byId.TrimExcess();
        if (errors != null) throw new AggregateException("Object cleanup failed.", errors);
    }
}
