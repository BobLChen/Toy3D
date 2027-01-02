using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Toy3D.Core;
using Toy3D.Core.Geometry;
using static Toy3D.Scenes.PhysX;

namespace Toy3D.Scenes;

/// <summary>Last completed PhysX step, including scene synchronization and event delivery.
/// Timings are wall-clock milliseconds. Pair changes count queued enter/exit notices once per pair,
/// including synthetic exits. Dispatch includes joint checks and managed callbacks.</summary>
public readonly record struct PhysicsStepStatistics(long Step, int Actors, int DynamicBodies, int SleepingBodies,
    int Joints, int TouchingPairs, int PairChanges, double SyncMilliseconds, double SimulationMilliseconds,
    double ReadBackMilliseconds, double DispatchMilliseconds)
{
    public double TotalMilliseconds => SyncMilliseconds + SimulationMilliseconds + ReadBackMilliseconds + DispatchMilliseconds;
}

/// <summary>One fixed-step simulation per playing scene. Queries see the last completed step.</summary>
public sealed partial class PhysicsWorld
{
    private sealed class Actor(uint id, nint handle, Collider collider, RigidBody? body, Definition definition, State state)
    {
        public readonly uint Id = id;
        public readonly nint Handle = handle;
        public readonly Collider Collider = collider;
        public readonly RigidBody? Body = body;
        public readonly Definition Definition = definition;
        public State Last = state;
        public long ReadBackAt;
        public int Depth;
        public int RemovalOrder, ExitIndex;
        public MeshKey? Mesh;
    }

    private readonly record struct Notice(Collider A, Collider B, bool Enter, bool Trigger, Vector3 Point, Vector3 Normal, Vector3 Impulse = default);

    private readonly List<Collider?> _sources = [];
    private int _holes;
    private readonly Dictionary<Collider, Actor> _actors = [];
    private readonly Dictionary<uint, Actor> _byId = [];
    private readonly List<Actor> _dynamic = [];
    private readonly Dictionary<(uint A, uint B), bool> _touching = [];
    private readonly List<Notice> _notices = [];
    private World? _native;
    private EngineHost? _engine;
    private Vector3 _gravity;
    private uint _sequence;
    private int _thread;
    private bool _sort, _legacyContacts;
    public int ActorCount => _actors.Count;
    public bool Loaded => _native != null;
    public long Steps { get; private set; }
    /// <summary>Step zero means no simulation sample. Rendering multiple times can observe the same step.</summary>
    public PhysicsStepStatistics LastStep { get; private set; }

    internal PhysicsWorld() { }
    internal void Register(Collider collider)
    {
        // Avoid unbounded growth in edit mode, where a simulation may never run.
        if (_sources.Count == _sources.Capacity && _holes > _sources.Count / 4) CompactSources();
        collider.SourceIndex = _sources.Count;
        _sources.Add(collider);
    }

    internal void Unregister(Collider collider)
    {
        _sources[collider.SourceIndex] = null;
        collider.SourceIndex = -1;
        if (++_holes == _sources.Count)
        {
            _sources.Clear();
            _holes = 0;
        }
    }

    // Keep registration order so recreating actors still assigns deterministic native IDs.
    private void CompactSources()
    {
        int write = 0;
        for (int i = 0; i < _sources.Count; ++i)
        {
            if (_sources[i] is not { } collider) continue;
            collider.SourceIndex = write;
            _sources[write++] = collider;
        }
        _sources.RemoveRange(write, _holes);
        _holes = 0;
    }

    // Stop preserves registrations for the next play session. Final world disposal
    // also drops the registration list and the high-water capacities of the step buffers.
    internal void Release()
    {
        RequireIdle();
        foreach (var source in _sources)
            if (source != null) source.SourceIndex = -1;
        _sources.Clear();
        _sources.TrimExcess();
        _holes = 0;
        _actors.TrimExcess();
        _byId.TrimExcess();
        _dynamic.TrimExcess();
        _touching.TrimExcess();
        _notices.TrimExcess();
    }

    internal void RequireIdle()
    {
        if (_engine != null) throw new InvalidOperationException("This scene is already playing.");
    }

    internal void Start(EngineHost engine, Vector3 gravity, Assets.AssetManager? assets)
    {
        RequireIdle();
        _assets = assets;
        _engine = engine;
        _thread = Environment.CurrentManagedThreadId;
        Steps = 0;
        try { Synchronize(gravity, false); }
        catch { Stop(); throw; }
    }

    internal void Stop()
    {
        if (_engine == null) return;
        CheckThread();
        foreach (var actor in _actors.Values)
        {
            actor.Collider.SyncedAt = 0;
            actor.Collider.SyncedBody = null;
            actor.Body?.ResetSimulation();
        }
        foreach (var collider in _sources)
            if (collider?.Node.Get<Joint>() is { } joint) joint.Broken = false;
        _links.Clear();
        _broken.Clear();
        _scratch = [];
        _hits = [];
        _hitCount = 0;
        _meshes.Clear();
        _assets = null;
        _actors.Clear();
        _byId.Clear();
        _dynamic.Clear();
        _touching.Clear();
        _notices.Clear();
        _native?.Dispose();
        _native = null;
        _engine = null;
        _sequence = 0;
        LastStep = default;
    }

    private void CheckThread()
    {
        if (_thread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Access physics on the engine thread.");
    }

    private void Load(Vector3 gravity)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() || !Environment.Is64BitProcess)
            throw new PlatformNotSupportedException("Toy3D PhysX requires a 64-bit Windows or Linux process.");
        if (pxVersion() != PhysX.Version) throw new InvalidOperationException("Unexpected Toy3D.PhysX SDK version.");
        _native = pxCreate(gravity);
        if (_native.IsInvalid) throw new InvalidOperationException("Could not create the PhysX scene.");
        _gravity = gravity;
        _engine!.Log(LogSeverity.Info, "Physics", "NVIDIA PhysX 5.9.1 · CPU rigid bodies");
    }

    public bool Raycast(Vector3 origin, Vector3 direction, float distance, out RaycastHit hit, int layerMask = -1) =>
        Raycast(origin, direction, distance, out hit, layerMask, true);

    /// <summary>Closest live hit after filtering. Does not invalidate borrowed multi-hit results.</summary>
    public bool Raycast(Vector3 origin, Vector3 direction, float distance, out RaycastHit hit, int layerMask,
        bool triggers, Collider? ignore = null)
    {
        hit = default;
        direction = UnitRay(origin, direction, distance);
        if (_native == null || layerMask == 0) return false;
        CheckThread();
        if (triggers && ignore == null)
        {
            if (pxRaycast(_native, origin, direction, distance, layerMask, out var result) == 0) return false;
            if (Resolve(result.Id, true, null) is { } collider)
            {
                hit = new(collider, result.Distance, result.Point, result.Normal);
                return true;
            }
            // A disabled or deleted actor can still block the native ray until the next step.
        }

        if (ClosestRay(origin, direction, distance, layerMask, triggers, ignore, out var nearest) is not { } selected)
            return false;
        hit = new(selected, nearest.Distance, nearest.Point, nearest.Normal);
        return true;
    }

    internal void Step(double seconds, Vector3 gravity)
    {
        if (_sources.Count == 0 && _native == null) return;
        CheckThread();
        float dt = (float)seconds;
        if (!(dt > 0 && float.IsFinite(dt))) throw new ArgumentOutOfRangeException(nameof(seconds));
        long start = Stopwatch.GetTimestamp();
        Synchronize(gravity, true);
        long synced = Stopwatch.GetTimestamp(), simulated = synced;
        int sleeping = 0;
        if (_native != null)
        {
            int count = pxStep(_native, dt);
            if (count < 0) throw new InvalidOperationException("PhysX simulation or event collection failed.");
            simulated = Stopwatch.GetTimestamp();
            Steps++;
            if (_sort)
            {
                // Parents must be written first even if a child was registered before its parent.
                // Group siblings at each depth so they can share one inverse.
                _dynamic.Sort(static (a, b) =>
                {
                    int depth = a.Depth.CompareTo(b.Depth);
                    if (depth != 0 || a.Depth == 0) return depth;
                    return GameObject.SceneOrder.Compare(a.Body!.Node.Parent!, b.Body!.Node.Parent!);
                });
                _sort = false;
            }
            ParentFrame frame = default;
            foreach (var actor in _dynamic)
                if (ReadBack(actor, ref frame)) sleeping++;
            if (count != 0) CollectContacts(_native, count);
        }
        long read = Stopwatch.GetTimestamp();
        ReadJoints();
        // User code may delete nodes or change components. No native enumeration is live at this point.
        foreach (var e in _notices)
        {
            if (Available(e.A)) e.A.Notify(e.Enter, new(e.B, e.Trigger, e.Point, e.Normal, e.Impulse));
            if (Available(e.B)) e.B.Notify(e.Enter, new(e.A, e.Trigger, e.Point, -e.Normal, -e.Impulse));
        }
        int changes = _notices.Count;
        _notices.Clear();
        LastStep = _native == null ? default : new(Steps, _actors.Count, _dynamic.Count, sleeping,
            JointCount, _touching.Count, changes, Stopwatch.GetElapsedTime(start, synced).TotalMilliseconds,
            Stopwatch.GetElapsedTime(synced, simulated).TotalMilliseconds,
            Stopwatch.GetElapsedTime(simulated, read).TotalMilliseconds, Stopwatch.GetElapsedTime(read).TotalMilliseconds);
    }

    private static bool Available(Collider c) => c.IsAlive && c.Enabled && c.Node.ActiveInHierarchy;

    private void CollectContacts(World world, int count)
    {
        Span<Contact> page = stackalloc Contact[Math.Min(ContactPageSize, count)];
        for (int first = 0; first < count;)
        {
            var contacts = page[..Math.Min(page.Length, count - first)];
            ReadContacts(world, first, contacts, ref _legacyContacts);
            foreach (ref readonly var contact in contacts) Collect(contact);
            first += contacts.Length;
        }
    }

    private void Collect(in Contact contact)
    {
        if (!_byId.TryGetValue(contact.First, out var a) || !_byId.TryGetValue(contact.Second, out var b)) return;
        var key = a.Id < b.Id ? (a.Id, b.Id) : (b.Id, a.Id);
        bool enter = (contact.Flags & Notification.Enter) != 0;
        bool trigger = (contact.Flags & Notification.Trigger) != 0;
        if (enter ? !_touching.TryAdd(key, trigger) : !_touching.Remove(key)) return;
        _notices.Add(new(a.Collider, b.Collider, enter, trigger, contact.Point, contact.Normal, contact.Impulse));
    }

    private void Remove(Actor actor)
    {
        // PhysX can omit lost-pair reports for removed actors. Close their outstanding contacts here.
        foreach (var (pair, trigger) in _touching)
        {
            if (pair.A != actor.Id && pair.B != actor.Id) continue;
            _notices.Add(new(_byId[pair.A].Collider, _byId[pair.B].Collider, false, trigger, default, default));
            _touching.Remove(pair);
        }
        foreach (var (joint, link) in _links)
            if (link.First == actor || link.Second == actor) Detach(joint);
        if (actor.Definition.Motion == Motion.Dynamic) _dynamic.Remove(actor);
        Release(actor);
    }

    private void Release(Actor actor)
    {
        actor.Collider.SyncedAt = 0;
        actor.Collider.SyncedBody = null;
        pxRemove(actor.Handle);
        if (actor.Mesh is { } key) ReleaseMesh(key);
        _actors.Remove(actor.Collider);
        _byId.Remove(actor.Id);
    }

    private void RetireInactive()
    {
        Actor? last = null;
        int order = 0;
        foreach (var (collider, actor) in _actors)
        {
            if (Available(collider)) continue;
            actor.RemovalOrder = ++order;
            last = actor;
        }
        if (last == null) return;
        if (order == 1)
        {
            last.Body?.ResetSimulation();
            Remove(last);
            return;
        }

        if (_touching.Count != 0) CloseContacts();
        foreach (var (joint, link) in _links)
            if (link.First.RemovalOrder != 0 || link.Second is { RemovalOrder: > 0 }) Detach(joint);
        _dynamic.RemoveAll(static actor => actor.RemovalOrder != 0);
        foreach (var actor in _actors.Values)
        {
            if (actor.RemovalOrder == 0) continue;
            actor.Body?.ResetSimulation();
            Release(actor);
        }
    }

    // Preserve the original order (retiring actor, then contact), including the
    // case where both endpoints leave together. Reuse the regular event buffer.
    private void CloseContacts()
    {
        foreach (var pair in _touching.Keys)
            if (Owner(_byId[pair.A], _byId[pair.B]) is { } actor) ++actor.ExitIndex;
        int end = _notices.Count;
        foreach (var actor in _actors.Values)
        {
            if (actor.RemovalOrder == 0) continue;
            int count = actor.ExitIndex;
            actor.ExitIndex = end;
            end = checked(end + count);
        }
        if (end == _notices.Count) return;
        CollectionsMarshal.SetCount(_notices, end);
        var notices = CollectionsMarshal.AsSpan(_notices);
        foreach (var (pair, trigger) in _touching)
        {
            var a = _byId[pair.A];
            var b = _byId[pair.B];
            if (Owner(a, b) is not { } actor) continue;
            notices[actor.ExitIndex++] = new(a.Collider, b.Collider, false, trigger, default, default);
            _touching.Remove(pair);
        }

        static Actor? Owner(Actor a, Actor b)
        {
            if (a.RemovalOrder == 0) return b.RemovalOrder == 0 ? null : b;
            return b.RemovalOrder == 0 || a.RemovalOrder < b.RemovalOrder ? a : b;
        }
    }

    // A client only updates its query scene. No simulation step will consume a kinematic target.
    internal void RefreshQueries(Vector3 gravity)
    {
        if (_sources.Count == 0 && _native == null) return;
        CheckThread();
        Synchronize(gravity, false);
    }

    private void Synchronize(Vector3 gravity, bool apply)
    {
        if (!float.IsFinite(gravity.LengthSquared())) throw new InvalidDataException("Invalid scene gravity.");
        bool wake = _native != null && _gravity != gravity;
        if (wake) { pxGravity(_native!, gravity); _gravity = gravity; }
        RetireInactive();
        if (_holes != 0) CompactSources();
        foreach (var collider in _sources)
        {
            if (collider == null || !Available(collider)) continue;
            var node = collider.Node;
            var body = node.Get<RigidBody>() is { Enabled: true } rigid ? rigid : null;
            if (collider.SyncedAt != 0 && collider.SyncedBody == body &&
                (body == null || !body.RequiresSync(wake, apply)) &&
                !node.WorldChangedSince(collider.SyncedAt) &&
                (collider.Shape is not (ColliderShape.TriangleMesh or ColliderShape.ConvexHull) ||
                    _actors[collider].Mesh == MeshFor(collider))) continue;

            var transform = WorldTransform(node, body is { IsKinematic: false }, out int depth);
            var definition = Describe(collider, body, transform.Scale);
            var mesh = MeshFor(collider);
            var state = new State(new(transform.Position, transform.Rotation), body?.LinearVelocity ?? default,
                body?.AngularVelocity ?? default);
            if (_actors.TryGetValue(collider, out var actor) && (actor.Definition != definition || actor.Body != body || actor.Mesh != mesh))
            {
                if (actor.Body != body || definition.Motion != Motion.Dynamic) actor.Body?.ResetSimulation();
                Remove(actor);
                actor = null;
            }
            if (actor == null)
            {
                if (_native == null) Load(gravity);
                uint id = checked(++_sequence);
                nint geometry = mesh is { } key ? AcquireMesh(key) : 0;
                nint handle = pxAdd(_native!, id, definition, state, geometry, out var center);
                if (handle == 0)
                {
                    if (mesh is { } failed) ReleaseMesh(failed);
                    throw new InvalidOperationException($"PhysX could not create '{node.Name}'.");
                }
                if (body != null) body.LocalMassCenter = center / transform.Scale;
                actor = new(id, handle, collider, body, definition, state) { Mesh = mesh };
                _actors.Add(collider, actor);
                _byId.Add(id, actor);
                if (definition.Motion == Motion.Dynamic) { _dynamic.Add(actor); _sort = true; }
            }
            else
            {
                // Velocity, force and collider edits must not round-trip the native pose through
                // a chain of rotated parents. Only an actual transform edit can replace it.
                if (actor.ReadBackAt != 0)
                {
                    if (node.WorldChangedSince(actor.ReadBackAt)) actor.ReadBackAt = 0;
                    else state = state with { Pose = actor.Last.Pose };
                }
                if (actor.Last.Pose != state.Pose) pxMove(actor.Handle, state.Pose, apply ? definition.Motion : Motion.Static);
                if (definition.Motion == Motion.Dynamic)
                {
                    if (wake && body!.UseGravity) pxWake(actor.Handle);
                    if (actor.Last.Linear != state.Linear || actor.Last.Angular != state.Angular)
                        pxVelocity(actor.Handle, state);
                }
                actor.Last = state;
            }
            if (body != null)
            {
                _ = node.World;
                body.NeedsSync = false;
            }
            collider.SyncedBody = body;
            collider.SyncedAt = node.Scene.TransformRevision;
            if (definition.Motion != Motion.Dynamic) continue;
            if (actor.Depth != depth) { actor.Depth = depth; _sort = true; }
            if (apply && body!.Pending.Any)
            {
                pxApply(actor.Handle, body.Pending);
                body.Pending = default;
            }
        }
        _pendingSolids = false;
        SyncJoints();
        if (_actors.Count == 0 && _native != null)
        {
            _native.Dispose();
            _native = null;
        }
    }

    private static Definition Describe(Collider c, RigidBody? body, Vector3 scale)
    {
        c.Validate();
        body?.Validate();
        var motion = body == null ? Motion.Static : body.IsKinematic ? Motion.Kinematic : Motion.Dynamic;
        var flags = c.IsTrigger ? Options.Trigger : Options.None;
        if (body is { UseGravity: false }) flags |= Options.DisableGravity;
        if (body is { Continuous: true }) flags |= Options.Continuous;
        var s = Vector3.Abs(scale);
        var shape = c.Shape;
        var dimensions = s * c.Size * 0.5f;
        if (shape == ColliderShape.Sphere)
            dimensions = new(c.Radius * Math.Max(s.X, Math.Max(s.Y, s.Z)), 0, 0);
        if (shape == ColliderShape.Capsule)
        {
            float radius = c.Radius * Math.Max(s.X, s.Z);
            float half = Math.Max(0, c.Height * s.Y * 0.5f - radius);
            if (half == 0) shape = ColliderShape.Sphere;
            dimensions = new(radius, half, 0);
        }
        if (shape is ColliderShape.TriangleMesh or ColliderShape.ConvexHull)
        {
            if (shape == ColliderShape.TriangleMesh && (body != null || c.IsTrigger))
                throw new InvalidDataException("Triangle mesh colliders must be static and solid. Use a convex hull on moving objects.");
            if (!(scale.X is >= 1e-6f and <= 1e6f && scale.Y is >= 1e-6f and <= 1e6f && scale.Z is >= 1e-6f and <= 1e6f))
                throw new InvalidDataException("Mesh colliders require positive scale.");
            dimensions = scale;
        }
        var center = c.Center * scale;
        if (!float.IsFinite(center.LengthSquared() + dimensions.LengthSquared()) || dimensions.X <= 0 ||
            shape == ColliderShape.Box && (dimensions.Y <= 0 || dimensions.Z <= 0))
            throw new InvalidDataException($"Invalid scaled collider on '{c.Node.Name}'.");
        return new(center, dimensions, c.StaticFriction, c.DynamicFriction, c.Restitution, body?.Mass ?? 1,
            body?.LinearDamping ?? 0, body?.AngularDamping ?? 0, shape, motion, flags, 1u << c.Layer, c.CollisionMask);
    }

    private static Transform3 WorldTransform(GameObject node, bool dynamic, out int depth)
    {
        depth = 0;
        var value = node.Transform.Local;
        if (!dynamic)
        {
            // Reading World also tracks root-level edits for the next static check.
            var matrix = node.World;
            if (node.Parent != null) return Transform3.FromMatrix(matrix);
        }
        else value.Validate();
        value = value with { Rotation = Quaternion.Normalize(value.Rotation) };
        if (node.Parent == null) return value;
        for (var parent = node.Parent; parent != null; parent = parent.Parent)
        {
            // A rotating body under non-uniform scale would require a sheared local transform.
            var p = parent.Transform.Local;
            if (p.Scale.X <= 0 || p.Scale.X != p.Scale.Y || p.Scale.X != p.Scale.Z)
                throw new InvalidDataException($"Dynamic body '{node.Name}' needs positive uniform parent scales.");
            // A root's cached world matrix is its exact local matrix. Intermediate
            // ancestors still compose in the original order for sleeping-body comparisons.
            var matrix = parent.Parent == null ? parent.World : p.Matrix;
            value = new(Vector3.Transform(value.Position, matrix),
                Quaternion.Normalize(Quaternion.Normalize(p.Rotation) * value.Rotation), value.Scale * p.Scale.X);
            depth++;
        }
        value.Validate();
        return value;
    }

    // Only valid for this readback pass. Parent updates are complete before children,
    // and callbacks run afterwards. Reparenting at the same depth is still safe.
    private struct ParentFrame
    {
        private GameObject? _parent;
        private Matrix4x4 _inverse;
        private Quaternion _rotation;

        public Pose ToLocal(GameObject parent, Pose pose)
        {
            if (_parent != parent)
            {
                var matrix = parent.World;
                _rotation = Quaternion.Inverse(Transform3.FromMatrix(matrix).Rotation);
                _inverse = Transform3.Inverse(matrix);
                _parent = parent;
            }
            return new(Vector3.Transform(pose.Position, _inverse), Quaternion.Normalize(_rotation * pose.Rotation));
        }
    }

    private static bool ReadBack(Actor actor, ref ParentFrame frame)
    {
        var body = actor.Body!;
        bool sleeping = pxRead(actor.Handle, out var state) != 0;
        // A moving parent can change a sleeping child's local pose during this same pass.
        if (sleeping && body.IsSleeping && actor.ReadBackAt != 0 && actor.Last == state &&
            (actor.Depth == 0 || !body.Node.WorldChangedSince(actor.ReadBackAt))) return true;
        body.IsSleeping = sleeping;
        if (!float.IsFinite(state.Pose.Position.LengthSquared() + state.Pose.Rotation.LengthSquared() +
            state.Linear.LengthSquared() + state.Angular.LengthSquared()) || state.Pose.Rotation.LengthSquared() < 1e-12f)
            throw new InvalidDataException($"Invalid PhysX state for '{body.Node.Name}': {state}.");
        body.LinearVelocity = state.Linear;
        body.AngularVelocity = state.Angular;
        var node = body.Node;
        var pose = node.Parent is { } parent ? frame.ToLocal(parent, state.Pose) : state.Pose;
        node.Transform.Position = pose.Position;
        node.Transform.Rotation = Quaternion.Normalize(pose.Rotation);
        // Store the exact native pose. A later ancestor readback or scene edit is detected by
        // the world revision, independently of invalidation of the collider configuration.
        actor.Last = state;
        _ = node.World;
        actor.ReadBackAt = actor.Collider.SyncedAt = node.Scene.TransformRevision;
        body.NeedsSync = false;
        return sleeping;
    }
}
