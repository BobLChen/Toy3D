using System.Numerics;
using System.Runtime.CompilerServices;
using static Toy3D.Scenes.PhysX;

namespace Toy3D.Scenes;

/// <summary>Oriented box size and total capsule height are in metres. Capsules are Y-up.</summary>
public readonly record struct QueryShape
{
    internal ColliderShape Kind { get; }
    internal Vector3 Dimensions { get; }
    internal Quaternion Rotation { get; }

    private QueryShape(ColliderShape kind, Vector3 dimensions, Quaternion rotation)
    {
        if (!float.IsFinite(dimensions.LengthSquared()) || dimensions.X <= 0 ||
            kind == ColliderShape.Box && (dimensions.Y <= 0 || dimensions.Z <= 0))
            throw new ArgumentOutOfRangeException(nameof(dimensions));
        if (rotation == default) rotation = Quaternion.Identity;
        if (!float.IsFinite(rotation.LengthSquared()) || rotation.LengthSquared() < 1e-10f)
            throw new ArgumentOutOfRangeException(nameof(rotation));
        (Kind, Dimensions, Rotation) = (kind, dimensions, Quaternion.Normalize(rotation));
    }

    public static QueryShape Box(Vector3 size, Quaternion rotation = default) => new(ColliderShape.Box, size * 0.5f, rotation);
    public static QueryShape Sphere(float radius) => new(ColliderShape.Sphere, new(radius, 0, 0), default);
    public static QueryShape Capsule(float radius, float height, Quaternion rotation = default)
    {
        if (!float.IsFinite(height) || height < radius * 2) throw new ArgumentOutOfRangeException(nameof(height));
        return height == radius * 2 ? Sphere(radius) : new(ColliderShape.Capsule, new(radius, height * 0.5f - radius, 0), rotation);
    }
}

public sealed partial class PhysicsWorld
{
    private Hit[] _scratch = [];
    private RaycastHit[] _hits = [];
    private int _hitCount;

    /// <summary>Payload bytes retained for native hits and borrowed managed results.</summary>
    public long QueryBufferBytes => _scratch.LongLength * Unsafe.SizeOf<Hit>() + _hits.LongLength * Unsafe.SizeOf<RaycastHit>();

    /// <summary>Borrowed results, valid until the next multi-hit query on this scene. Sorted near to far.</summary>
    public ReadOnlySpan<RaycastHit> RaycastAll(Vector3 origin, Vector3 direction, float distance, int layerMask = -1,
        bool triggers = true, Collider? ignore = null) =>
        Query(null, origin, direction, distance, layerMask, triggers, ignore);

    /// <summary>Borrowed until the next multi-hit query. Overlaps return only the collider.</summary>
    public ReadOnlySpan<RaycastHit> Overlap(QueryShape shape, Vector3 center, int layerMask = -1,
        bool triggers = true, Collider? ignore = null) => Query(shape, center, default, 0, layerMask, triggers, ignore);

    /// <summary>Borrowed until the next multi-hit query. Pass a displacement, not a unit direction.</summary>
    public ReadOnlySpan<RaycastHit> Sweep(QueryShape shape, Vector3 center, Vector3 displacement, int layerMask = -1,
        bool triggers = true, Collider? ignore = null)
    {
        float length = displacement.Length();
        if (length < 1e-8f || length > 1e6f) throw new ArgumentOutOfRangeException(nameof(displacement));
        return Query(shape, center, displacement, length, layerMask, triggers, ignore);
    }

    private ReadOnlySpan<RaycastHit> Query(QueryShape? shape, Vector3 origin, Vector3 direction, float distance,
        int layerMask, bool triggers, Collider? ignore)
    {
        if (!float.IsFinite(origin.LengthSquared())) throw new ArgumentOutOfRangeException(nameof(origin));
        if (shape is { Dimensions.X: <= 0 }) throw new ArgumentException("Missing shape.", nameof(shape));
        if (distance != 0 || !shape.HasValue)
        {
            float length = direction.Length();
            if (!float.IsFinite(length) || length < 1e-10f) throw new ArgumentOutOfRangeException(nameof(direction));
            if (!float.IsFinite(distance) || distance <= 0) throw new ArgumentOutOfRangeException(nameof(distance));
            direction /= length;
        }
        if (_native == null || layerMask == 0) return [];
        CheckThread();
        var sorted = Gather(shape, origin, direction, distance, layerMask);
        sorted.Sort(static (a, b) => a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance) : a.Id.CompareTo(b.Id));
        int previous = _hitCount;
        if (_hits.Length < sorted.Length)
        {
            long capacity = Math.Max(sorted.Length, Math.Max(16L, (long)_hits.Length * 2));
            _hits = new RaycastHit[(int)Math.Min(ActorCount, capacity)];
            previous = 0;
        }
        _hitCount = 0;
        foreach (ref readonly var hit in sorted)
            if (Resolve(hit.Id, triggers, ignore) is { } collider)
                _hits[_hitCount++] = new(collider, hit.Distance, hit.Point, hit.Normal);
        if (_hitCount < previous) Array.Clear(_hits, _hitCount, previous - _hitCount);
        return _hits.AsSpan(0, _hitCount);
    }

    private Collider? Resolve(uint id, bool triggers, Collider? ignore)
    {
        if (!_byId.TryGetValue(id, out var actor)) return null;
        var collider = actor.Collider;
        return collider != ignore && (triggers || !collider.IsTrigger) && Available(collider) ? collider : null;
    }

    private Span<Hit> Gather(QueryShape? shape, Vector3 origin, Vector3 direction, float distance, int layerMask)
    {
        if (ActorCount == 0) return [];
        if (_scratch.Length == 0) _scratch = new Hit[16];
        var pose = new Pose(origin, shape?.Rotation ?? Quaternion.Identity);
        while (true)
        {
            int count = pxQuery(_native!, pose, shape.HasValue ? (int)shape.Value.Kind : 3, shape?.Dimensions ?? default,
                direction, distance, layerMask, _scratch, _scratch.Length);
            if ((uint)count > (uint)ActorCount) throw new InvalidOperationException("Invalid PhysX query result.");
            // Older bridges stop counting at capacity. Keep one spare slot so
            // both versions can prove completeness with one shape per actor.
            if (count < _scratch.Length || count == _scratch.Length && count == ActorCount)
                return _scratch.AsSpan(0, count);
            long capacity = Math.Max((long)_scratch.Length * 2, (long)count + 1);
            _scratch = new Hit[(int)Math.Min(ActorCount, capacity)];
        }
    }
}
