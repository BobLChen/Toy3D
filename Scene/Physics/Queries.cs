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
    private bool _legacyRaycast, _legacyBatch, _legacyPage, _legacySolids;
    private bool _pendingSolids;

    internal void IncludePendingSolids() => _pendingSolids = true;

    /// <summary>Payload bytes retained for native hits and borrowed managed results.</summary>
    public long QueryBufferBytes => _scratch.LongLength * Unsafe.SizeOf<Hit>() + _hits.LongLength * Unsafe.SizeOf<RaycastHit>();

    private static Vector3 UnitRay(Vector3 origin, Vector3 direction, float distance)
    {
        if (!float.IsFinite(origin.LengthSquared())) throw new ArgumentOutOfRangeException(nameof(origin));
        float length = direction.Length();
        if (!float.IsFinite(length) || length < 1e-10f) throw new ArgumentOutOfRangeException(nameof(direction));
        if (!float.IsFinite(distance) || distance <= 0) throw new ArgumentOutOfRangeException(nameof(distance));
        return direction / length;
    }

    private Collider? Closest(ReadOnlySpan<Hit> candidates, bool triggers, Collider? ignore, out Hit nearest)
    {
        nearest = default;
        Collider? selected = null;
        foreach (ref readonly var hit in candidates)
        {
            if (selected != null && (hit.Distance > nearest.Distance ||
                hit.Distance == nearest.Distance && hit.Id >= nearest.Id)) continue;
            if (Resolve(hit.Id, triggers, ignore) is not { } collider) continue;
            nearest = hit;
            selected = collider;
        }
        return selected;
    }

    // A hit in any order bounds the nearest live result. Replay a full window
    // to include ties and leave a margin for roundoff in the narrow phase.
    private Collider? ClosestRay(Vector3 origin, Vector3 direction, float distance, int mask,
        bool triggers, Collider? ignore, out Hit nearest)
    {
        const int capacity = 16;
        if (!_legacyPage)
        {
            Span<Hit> page = stackalloc Hit[capacity];
            try
            {
                int count = pxRaycastPage(_native!, origin, direction, distance, mask, ref page[0], capacity);
                if ((uint)count > capacity) throw new InvalidOperationException("Invalid PhysX ray page.");
                var selected = Closest(page[..count], triggers, ignore, out nearest);
                if (count < capacity || count == ActorCount) return selected;
                if (selected != null)
                {
                    float margin = 0.0005f + (origin.Length() + nearest.Distance) * 2e-6f;
                    distance = Math.Min(distance, nearest.Distance + margin);
                }
            }
            catch (EntryPointNotFoundException) { _legacyPage = true; }
        }
        return Closest(Gather(null, origin, direction, distance, mask, triggers), triggers, ignore, out nearest);
    }

    // Keep displacements separate from normalized directions for exact integration
    // and contact tests. The native buffer stores only the first three candidates.
    internal int CastBatch(Span<MotionRay> rays, ReadOnlySpan<Vector3> motions, int mask, Collider? ignore,
        QueryShape? sphere = null, Collider? only = null)
    {
        if (rays.Length > RayBatchSize || rays.Length != motions.Length)
            throw new ArgumentOutOfRangeException(nameof(rays));
        if (sphere is { } shape && (shape.Kind != ColliderShape.Sphere || !(shape.Dimensions.X > 0)))
            throw new ArgumentException("Batch sweeps require a sphere.", nameof(sphere));
        int moving = 0;
        for (int i = 0; i < rays.Length; i++)
        {
            ref var ray = ref rays[i];
            var delta = motions[i];
            float length = delta.Length();
            ray.Count = 0;
            if (sphere.HasValue ? length < 1e-7f : delta.LengthSquared() <= 1e-10f)
            {
                ray.Distance = 0;
                continue;
            }
            if (!float.IsFinite(ray.Origin.LengthSquared()) || !float.IsFinite(length) || sphere.HasValue && length > 1e6f)
                throw new ArgumentOutOfRangeException(nameof(motions));
            ray.Distance = length;
            ray.Direction = delta / length;
            moving++;
        }
        if (moving == 0 || _native == null || mask == 0 || ActorCount == 0) return moving;
        CheckThread();
        if (!_legacyBatch)
        {
            try
            {
                nint handle = only != null && only != ignore && !only.IsTrigger && Available(only) &&
                    _actors.TryGetValue(only, out var actor) && (actor.Definition.Layer & (uint)mask) != 0 ? actor.Handle : 0;
                if (pxCastBatch(_native, ref rays[0], rays.Length, mask, sphere?.Dimensions.X ?? 0,
                    _pendingSolids ? 1 : 0, handle) != 1)
                    throw new InvalidOperationException("Invalid PhysX motion batch.");
                // With a proven single candidate the bridge returns only its hits.
                // Resolve its live flags once per batch, then reject separating sweeps.
                if (handle != 0)
                {
                    if (sphere.HasValue)
                        for (int i = 0; i < rays.Length; i++)
                            if (rays[i].Count != 0 && Vector3.Dot(rays[i].Hits[0].Normal, motions[i]) >= 0)
                                rays[i].Count = 0;
                    return moving;
                }
            }
            catch (EntryPointNotFoundException) { _legacyBatch = true; }
        }
        for (int i = 0; i < rays.Length; i++)
        {
            ref var ray = ref rays[i];
            if (ray.Distance == 0 || !_legacyBatch && ray.Count == 0) continue;
            ReadOnlySpan<Hit> candidates = !_legacyBatch && (uint)ray.Count <= LocalHits
                ? ray.Hits[..ray.Count] : Gather(sphere, ray.Origin, ray.Direction, ray.Distance, mask, false);
            bool found = sphere.HasValue
                ? OpposingContact(candidates, motions[i], ignore, 0, out var nearest, out _)
                : Closest(candidates, false, ignore, out nearest) != null;
            ray.Count = found ? 1 : 0;
            ray.Hits[0] = nearest;
        }
        return moving;
    }

    /// <summary>Test visibility while ignoring up to two colliders. Preserves borrowed multi-hit results.</summary>
    public bool RaycastAny(Vector3 origin, Vector3 direction, float distance, int layerMask = -1,
        bool triggers = true, Collider? ignore = null, Collider? ignoreAlso = null)
    {
        direction = UnitRay(origin, direction, distance);
        if (_native == null || layerMask == 0) return false;
        CheckThread();
        if (!_legacyRaycast)
        {
            try
            {
                uint first = ignore != null && _actors.TryGetValue(ignore, out var a) ? a.Id : 0;
                uint second = ignoreAlso != null && _actors.TryGetValue(ignoreAlso, out var b) ? b.Id : 0;
                uint id = pxRaycastAny(_native, origin, direction, distance, layerMask, first, second);
                if (id == 0) return false;
                if (Resolve(id, triggers, ignore) is { } collider && collider != ignoreAlso) return true;
            }
            catch (EntryPointNotFoundException) { _legacyRaycast = true; }
        }

        // A rejected trigger or a recently removed actor may hide another hit.
        // The native scratch array is separate from the borrowed, sorted result.
        foreach (ref readonly var hit in Gather(null, origin, direction, distance, layerMask, triggers))
            if (Resolve(hit.Id, triggers, ignore) is { } collider && collider != ignoreAlso) return true;
        return false;
    }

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

    internal bool SweepBlocking(QueryShape shape, Vector3 origin, Vector3 motion, int layerMask,
        Collider? ignore, out Hit nearest, out bool grazing)
    {
        nearest = default;
        grazing = false;
        float length = motion.Length();
        if (!float.IsFinite(origin.LengthSquared()) || !(length is >= 1e-8f and <= 1e6f))
            throw new ArgumentOutOfRangeException(nameof(motion));
        if (_native == null || layerMask == 0 || ActorCount == 0) return false;
        CheckThread();
        var candidates = Gather(shape, origin, motion / length, length, layerMask, false);
        return OpposingContact(candidates, motion, ignore, -1e-7f, out nearest, out grazing);
    }

    // Ignore separating normals and retain the actor-ID tie break of a sorted sweep.
    private bool OpposingContact(ReadOnlySpan<Hit> candidates, Vector3 motion, Collider? ignore, float threshold,
        out Hit nearest, out bool grazing)
    {
        nearest = default;
        grazing = false;
        foreach (ref readonly var hit in candidates)
        {
            if (nearest.Id != 0 && (hit.Distance > nearest.Distance ||
                hit.Distance == nearest.Distance && hit.Id >= nearest.Id)) continue;
            float approach = Vector3.Dot(hit.Normal, motion);
            if (approach >= threshold)
            {
                // A longer displacement could turn a grazing contact into a blocker.
                if (approach < 0) grazing = true;
                continue;
            }
            if (Resolve(hit.Id, false, ignore) != null) nearest = hit;
        }
        return nearest.Id != 0;
    }

    // Round outwards at large coordinates and allow a small margin at grazing contacts.
    internal bool MayOverlapMotion(Vector3 min, Vector3 max, float radius, int layerMask, Collider? ignore, out Collider? only)
    {
        var center = (min + max) * 0.5f;
        var extent = Vector3.Max(center - min, max - center) + new Vector3(radius + 0.0005f) +
            Vector3.Abs(center) * 1e-6f;
        return MayOverlapBox(center, extent, layerMask, ignore, out only);
    }

    // Conservative rejection for batches of particle sweeps. A saturated overlap
    // is a candidate, even when all returned hits are filtered out. Never sort or
    // grow the shared hit arrays just to reject a batch.
    private bool MayOverlapBox(Vector3 center, Vector3 halfExtents, int layerMask, Collider? ignore, out Collider? only)
    {
        only = null;
        if (_native == null || layerMask == 0 || ActorCount == 0) return false;
        CheckThread();
        if (!float.IsFinite(center.LengthSquared() + halfExtents.LengthSquared()) ||
            !Vector3.GreaterThanAll(halfExtents, Vector3.Zero)) return true;
        const int capacity = 16;
        if (_scratch.Length < capacity) _scratch = new Hit[capacity];
        int count = NativeQuery(new Pose(center, Quaternion.Identity), (int)ColliderShape.Box,
            halfExtents, default, 0, layerMask, false, capacity);
        if ((uint)count > (uint)ActorCount) throw new InvalidOperationException("Invalid PhysX query result.");
        if (count >= capacity) return true;
        for (int i = 0; i < count; i++)
        {
            if (Resolve(_scratch[i].Id, false, ignore) is not { } collider) continue;
            if (only != null) { only = null; return true; }
            only = collider;
        }
        return only != null;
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
        var sorted = Gather(shape, origin, direction, distance, layerMask, triggers);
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

    private int NativeQuery(in Pose pose, int shape, in Vector3 dimensions, in Vector3 direction,
        float distance, int layerMask, bool triggers, int capacity)
    {
        if (!triggers && !_pendingSolids && !_legacySolids)
        {
            try { return pxQuerySolids(_native!, pose, shape, dimensions, direction, distance, layerMask, _scratch, capacity); }
            catch (EntryPointNotFoundException) { _legacySolids = true; }
        }
        return pxQuery(_native!, pose, shape, dimensions, direction, distance, layerMask, _scratch, capacity);
    }

    private Span<Hit> Gather(QueryShape? shape, Vector3 origin, Vector3 direction, float distance, int layerMask, bool triggers)
    {
        if (ActorCount == 0) return [];
        if (_scratch.Length == 0) _scratch = new Hit[16];
        var pose = new Pose(origin, shape?.Rotation ?? Quaternion.Identity);
        while (true)
        {
            int count = NativeQuery(pose, shape.HasValue ? (int)shape.Value.Kind : 3, shape?.Dimensions ?? default,
                direction, distance, layerMask, triggers, _scratch.Length);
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
