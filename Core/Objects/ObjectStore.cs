namespace Toy3D.Core.Objects;

/// <summary>An isolated, single-threaded object graph. Mutation is forbidden during lifecycle callbacks.</summary>
public sealed class ObjectStore : IDisposable
{
    private readonly Dictionary<Guid, LinkedListNode<EngineObject>> _byId = [];
    private readonly LinkedList<EngineObject> _ordered = [];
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
        CheckWritable();
        var value = new T();
        if (name != null) value.Name = name;
        Attach(value, Guid.NewGuid());
        _busy = true;
        try { value.Activate(); }
        catch (Exception error)
        {
            try { Remove(_ordered.Last!); }
            catch (Exception cleanup) { throw new AggregateException(error, cleanup); }
            throw;
        }
        finally { _busy = false; }
        return value;
    }

    public bool Destroy(EngineObject value)
    {
        ArgumentNullException.ThrowIfNull(value);
        CheckWritable();
        if (!value.IsAlive) return false;
        if (value.Owner != this) throw new ArgumentException("Object belongs to another store.", nameof(value));
        _busy = true;
        try { Remove(_byId[value.Id]); }
        finally { _busy = false; }
        return true;
    }

    // Loading attaches every identity before restoring references and running any activation hook.
    internal void Attach(EngineObject value, Guid id)
    {
        CheckWritable();
        if (id == Guid.Empty || _byId.ContainsKey(id)) throw new InvalidDataException($"Invalid or duplicate object id {id}.");
        value.Attach(this, id);
        _byId.Add(id, _ordered.AddLast(value));
    }

    internal void ActivateAll(IEnumerable<EngineObject>? batch = null)
    {
        CheckWritable();
        _busy = true;
        try { foreach (var value in batch ?? _ordered) value.Activate(); }
        finally { _busy = false; }
    }

    private void Remove(LinkedListNode<EngineObject> node)
    {
        _ordered.Remove(node);
        _byId.Remove(node.Value.Id);
        node.Value.Detach();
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
        public void Dispose() => store._busy = false;
    }

    /// <summary>Check before a compound edit that also changes state outside this store.</summary>
    public void CheckWritable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_busy) throw new InvalidOperationException("Cannot modify a store during callbacks or reference cleanup.");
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
