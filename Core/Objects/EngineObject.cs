namespace Toy3D.Core.Objects;

/// <summary>Id survives a save/load. A handle instead identifies one live instance in one store.</summary>
public abstract class EngineObject
{
    public Guid Id { get; private set; }
    public string Name { get; set; } = "";
    public bool IsAlive => Owner != null;
    internal ObjectStore? Owner { get; private set; }
    private bool _started;

    protected virtual void OnCreated() { }
    protected virtual void OnDestroyed() { }

    internal void Attach(ObjectStore store, Guid id)
    {
        if (Id != Guid.Empty) throw new InvalidOperationException("An object cannot be attached twice.");
        Id = id;
        Owner = store;
    }

    internal void Activate()
    {
        _started = true;
        OnCreated();
    }

    internal void Detach()
    {
        Owner = null;
        if (_started) OnDestroyed();
    }
}

public readonly struct ObjectHandle<T> where T : EngineObject
{
    private readonly WeakReference<T>? _target;

    public ObjectHandle(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!value.IsAlive) throw new InvalidOperationException("Expected a live object.");
        _target = new(value);
        Id = value.Id;
    }

    public Guid Id { get; }
    public T? Resolve() => _target != null && _target.TryGetTarget(out var value) && value.IsAlive ? value : null;
    public bool IsAlive => Resolve() != null;
}
