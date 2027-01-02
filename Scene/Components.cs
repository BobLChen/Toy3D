using System.Numerics;
using System.Runtime.InteropServices;
using Toy3D.Core;
using Toy3D.Core.Geometry;
using Toy3D.Core.Objects;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

[EngineType("GameObject")]
public sealed class GameObject : EngineObject
{
    private readonly List<Component> _components = [];
    public IReadOnlyList<Component> Components => _components;
    public SceneWorld Scene { get; private set; } = null!;
    internal static readonly IComparer<GameObject> SceneOrder =
        Comparer<GameObject>.Create((a, b) => a._order.CompareTo(b._order));
    private long _order;
    private List<GameObject>? _children;
    /// <summary>Direct children in scene order. Consume before the next hierarchy edit.</summary>
    public ReadOnlySpan<GameObject> Children => CollectionsMarshal.AsSpan(_children);
    public Transform Transform { get; private set; } = null!;
    [EngineProperty(Hidden = true, ReadOnly = true)]
    public GameObject? Parent
    {
        get;
        internal set
        {
            if (field == value) return;
            if (Scene != null)
            {
                field?.RemoveChild(this);
                value?.AddChild(this);
                Scene.ActivationRevision++;
            }
            field = value;
            InvalidateWorld();
        }
    }

    internal void EnterScene(SceneWorld scene, long order)
    {
        // Deserialization and copying restore references before all nodes are
        // bound. Do not attach partially restored copies to a live hierarchy.
        Scene = scene;
        _order = order;
        Parent?.AddChild(this);
    }

    private void AddChild(GameObject node)
    {
        var children = _children ??= [];
        if (children.Count == 0 || children[^1]._order < node._order) children.Add(node);
        else children.Insert(~children.BinarySearch(node, SceneOrder), node);
    }

    private void RemoveChild(GameObject node)
    {
        var children = _children!;
        int index = children[^1] == node ? children.Count - 1 : children.BinarySearch(node, SceneOrder);
        children.RemoveAt(index);
        if (children.Count == 0 && children.Capacity > 32) _children = null;
    }

    protected override void OnDestroyed()
    {
        if (Scene == null) return;
        InvalidateWorld();
        Parent?.RemoveChild(this);
        if (_children is { Count: > 0 }) Scene.ActivationRevision++;
    }

    [EngineProperty]
    public bool Active
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (Scene != null) Scene.ActivationRevision++;
        }
    } = true;

    public T? Get<T>() where T : Component
    {
        foreach (var part in _components)
            if (part is T match) return match;
        return null;
    }

    private long _activeAt = -1;
    private bool _branchActive;

    public bool ActiveInHierarchy
    {
        get
        {
            if (!IsAlive || !Active) return false;
            var parent = Parent;
            if (parent == null) return true;
            if (parent.Parent == null) return parent.IsAlive && parent.Active;
            // Cache the shared ancestor chain, avoiding writes to every leaf of a wide hierarchy.
            if (Scene == null) return parent.CheckBranch(-1, SceneWorld.MaxDepth - 1);
            long revision = Scene.ActivationRevision;
            return Volatile.Read(ref parent._activeAt) == revision
                ? parent._branchActive : parent.CheckBranch(revision, SceneWorld.MaxDepth - 1);
        }
    }

    private bool CheckBranch(long revision, int remaining)
    {
        if (remaining == 0) throw new InvalidDataException("Cyclic or excessively deep scene hierarchy.");
        bool active = Active && IsAlive;
        if (active && Parent is { } parent)
            active = revision != -1 && Volatile.Read(ref parent._activeAt) == revision
                ? parent._branchActive : parent.CheckBranch(revision, remaining - 1);
        // During object creation callbacks, ancestors can still be awaiting scene binding.
        if (revision == -1) return active;
        _branchActive = active;
        Volatile.Write(ref _activeAt, revision);
        return active;
    }

    // A scene edit invalidates the fast path, not every matrix. During the
    // next read each ancestor is checked at most once for that revision.
    private Matrix4x4 _world;
    private long _checkedAt, _changedAt;
    public Matrix4x4 World
    {
        get
        {
            long revision = Scene.TransformRevision;
            if (Volatile.Read(ref _checkedAt) != revision) UpdateWorld(revision, SceneWorld.MaxDepth);
            return _world;
        }
    }

    internal bool WorldChangedSince(long revision)
    {
        _ = World;
        return _changedAt > revision;
    }

    internal void InvalidateWorld()
    {
        // Unbound and already dirty nodes cannot have clean descendants.
        if (_checkedAt == 0) return;
        _checkedAt = 0;
        Scene.TransformRevision++;
    }

    private void UpdateWorld(long revision, int remaining)
    {
        if (remaining == 0) throw new InvalidDataException("Cyclic or excessively deep scene hierarchy.");
        var parent = Parent;
        if (parent != null && Volatile.Read(ref parent._checkedAt) != revision)
            parent.UpdateWorld(revision, remaining - 1);
        if (_checkedAt == 0 || (parent != null && parent._changedAt > _checkedAt))
        {
            var pose = Transform;
            if (parent != null && pose.Rotation == Quaternion.Identity && pose.Scale == Vector3.One &&
                Transform3.Finite(pose.Position))
            {
                // Translation-only attachments inherit the parent's basis, including shear.
                var result = parent._world;
                result.Translation = Vector3.Transform(pose.Position, result);
                _world = result;
            }
            else
            {
                var local = pose.Local.Matrix;
                _world = parent == null ? local : local * parent._world;
            }
            _changedAt = revision;
        }
        Volatile.Write(ref _checkedAt, revision);
    }

    internal void Bind(Component part)
    {
        var type = part.GetType();
        foreach (var existing in _components)
            if (existing.GetType() == type) throw new InvalidDataException("Duplicate component.");
        if (part is Transform transform) Transform = transform;
        part.Node = this;
        _components.Add(part);
    }

    internal void Unbind(Component part)
    {
        // Script-defined equality must never detach another component on this node.
        for (int i = 0; i < _components.Count; i++)
            if (ReferenceEquals(_components[i], part))
            {
                _components.RemoveAt(i);
                return;
            }
        throw new InvalidOperationException("Component is not attached to this node.");
    }
}

public abstract class Component : EngineObject
{
    [EngineProperty(Hidden = true, Required = true, ReadOnly = true)] public GameObject Node { get; internal set; } = null!;
    [EngineProperty(Order = -1)]
    public bool Enabled
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (this is ScriptComponent && Node?.Scene is { } scene) scene.ActivationRevision++;
        }
    } = true;
}

[EngineType("Transform")]
public sealed class Transform : Component
{
    [EngineProperty(Order = 0)]
    public Vector3 Position
    {
        get;
        set { if (field != value) { field = value; Node?.InvalidateWorld(); } }
    }

    [EngineProperty(Order = 1)]
    public Quaternion Rotation
    {
        get;
        set { if (field != value) { field = value; Node?.InvalidateWorld(); } }
    } = Quaternion.Identity;

    [EngineProperty(Order = 2)]
    public Vector3 Scale
    {
        get;
        set { if (field != value) { field = value; Node?.InvalidateWorld(); } }
    } = Vector3.One;
    [EngineProperty(Hidden = true)] public int ModelElement { get; set; } = -1;
    public Transform3 Local
    {
        get => new(Position, Rotation, Scale);
        set
        {
            value.Validate();
            Position = value.Position;
            Rotation = Quaternion.Normalize(value.Rotation);
            Scale = value.Scale;
        }
    }
}

public enum Primitive { Cube, Plane, Sphere, Triangle, Imported, Quad }

[EngineType("MeshFilter")]
public sealed class MeshFilter : Component
{
    [EngineProperty] public Primitive Shape { get; set; }
    [EngineProperty] public Guid Mesh { get; set; }
    internal SkinInstance? Skin { get; set; }
    /// <summary>Request exact CPU geometry only for picking, tracing or a CPU consumer.</summary>
    public Toy3D.Assets.MeshData? Deformed
    {
        get => Skin?.CpuMesh ?? field;
        internal set { Skin = null; field = value; }
    }
    [EngineProperty(Minimum = -1)] public int Submesh { get; set; } = -1;
}

public enum SurfaceModel { Diffuse, Coated, Metal, Mirror, ThinGlass, Glass }

[EngineType("Material")]
public sealed class Material : EngineObject
{
    [EngineProperty] public Guid Shader { get; set; }
    [EngineProperty] public Guid Texture { get; set; }
    [EngineProperty] public Vector4 Tint { get; set; } = Vector4.One;
    [EngineProperty(Minimum = 0, Maximum = 8, Step = 0.05)] public float Exposure { get; set; } = 1;
    [EngineProperty] public Vector2 Tiling { get; set; } = Vector2.One;
    [EngineProperty]
    public string[] Keywords
    {
        get;
        set
        {
            field = value;
            _selection = null;
        }
    } = [];
    [EngineProperty] public SurfaceModel Surface { get; set; }
    [EngineProperty] public bool Transparent { get; set; }
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float Dissolve { get; set; }
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float Roughness { get; set; } = 0.3f;
    [EngineProperty(Minimum = 1, Maximum = 4, Step = 0.01)] public float Ior { get; set; } = 1.5f;
    [EngineProperty] public Vector3 Emission { get; set; }
    [EngineProperty] public Guid NormalMap { get; set; }
    [EngineProperty] public Guid HeightMap { get; set; }
    [EngineProperty(Step = 0.0001)] public float BumpScale { get; set; }
    [EngineProperty] public Guid OpacityMap { get; set; }

    private sealed record KeywordSelection(string[] Source, string Key);
    private KeywordSelection? _selection;

    // The authoring array is mutable. Compare against an independent snapshot
    // before reusing its canonical variant key, including for in-place edits.
    internal string KeywordKey()
    {
        var names = Keywords;
        if (names == null || names.Length == 0) return "";
        if (_selection is { } cached && names.AsSpan().SequenceEqual(cached.Source)) return cached.Key;
        foreach (string name in names)
            if (string.IsNullOrEmpty(name) || name.Contains(' '))
                throw new InvalidDataException("Expected one shader keyword per material entry.");
        if (names.Length == 1) return names[0];
        string key = string.Join(' ', names.Order(StringComparer.Ordinal));
        _selection = new([.. names], key);
        return key;
    }
}

[EngineType("MeshRenderer")]
public sealed class MeshRenderer : Component
{
    [EngineProperty] public Material? Material { get; set; }
    [EngineProperty] public Vector4? TintOverride { get; set; }
    [EngineProperty] public Guid? TextureOverride { get; set; }
    [EngineProperty] public bool UseModelMaterials { get; set; } = true;
    [EngineProperty] public bool StreamWithWorld { get; set; }
}

[EngineType("Camera")]
public sealed class Camera : Component
{
    [EngineProperty] public bool Orthographic { get; set; }
    [EngineProperty(Minimum = 0, Maximum = 8, Step = 0.1)] public float AspectRatio { get; set; }
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.001)] public float ApertureRadius { get; set; }
    [EngineProperty(Minimum = 0.001, Step = 0.1)] public float FocusDistance { get; set; } = 2;
    [EngineProperty(Minimum = 1, Maximum = 175)] public float FieldOfViewDegrees { get; set; } = 55;
    [EngineProperty(Minimum = 0.01, Maximum = 10000)] public float Height { get; set; } = 6;
    [EngineProperty(Minimum = 0.001)] public float Near { get; set; } = 0.05f;
    [EngineProperty(Minimum = 0.01)] public float Far { get; set; } = 1000;

    public CameraView View(float aspect) => new(Node.World, aspect, Near, Far,
        Orthographic ? Height : float.DegreesToRadians(FieldOfViewDegrees), Orthographic);
}

[EngineType("DirectionalLight")]
public sealed class DirectionalLight : Component
{
    [EngineProperty] public Vector3 Color { get; set; } = Vector3.One;
    [EngineProperty(Minimum = 0, Maximum = 16, Step = 0.1)] public float Intensity { get; set; } = 1;
}

public abstract class ScriptComponent : Component
{
    public virtual void Start() { }
    public virtual void FixedUpdate(in FrameTime time) { }
    public virtual void Update(in FrameTime time) { }
    public virtual void LateUpdate(in FrameTime time) { }
    public virtual void Stop() { }
}

[EngineType("Spin")]
public sealed class Spin : ScriptComponent
{
    [EngineProperty] public Vector3 Axis { get; set; } = Vector3.UnitY;
    [EngineProperty] public float DegreesPerSecond { get; set; } = 35;

    public override void Update(in FrameTime time)
    {
        if (Axis.LengthSquared() < 1e-12f) return;
        var delta = Quaternion.CreateFromAxisAngle(Vector3.Normalize(Axis),
            float.DegreesToRadians(DegreesPerSecond) * (float)time.DeltaSeconds);
        Node.Transform.Rotation = Quaternion.Normalize(Node.Transform.Rotation * delta);
    }
}
