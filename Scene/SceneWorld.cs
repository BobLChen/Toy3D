using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core.Entities;
using Toy3D.Core.Geometry;
using Toy3D.Core.Objects;
using Toy3D.Core.Reflection;
using Toy3D.Core.Serialization;

#if DEBUG
[assembly: System.Reflection.Metadata.MetadataUpdateHandler(typeof(Toy3D.Scenes.SceneSchema))]
#endif

namespace Toy3D.Scenes;

public sealed class SceneSchema
{
    // Only the scene assembly's compiled definitions are shared. Never publish
    // a document's custom registrations or migrations to the next project.
    private sealed record Builtins(TypeRegistry Types, IReadOnlyList<ScriptEntry> Scripts);
    private static volatile Lazy<Builtins> _builtins = new(Discover);

#if DEBUG
    public static void ClearCache(Type[]? updatedTypes) => _builtins = new(Discover);
#endif

    public IReadOnlyList<ScriptEntry> Scripts { get; }
    public TypeRegistry Types { get; }
    public ObjectSerializer Serializer { get; }

    private static Builtins Discover()
    {
        var scripts = ScriptEntry.Discover();
        var types = new TypeRegistry();
        types.Register<SceneSettings>();
        types.Register<GameObject>();
        types.Register<Transform>();
        types.Register<MeshFilter>();
        types.Register<MeshFragment>();
        types.Register<MeshRenderer>();
        types.Register<Material>();
        types.Register<Camera>();
        types.Register<DirectionalLight>();
        types.Register<LocalLight>();
        types.Register<Collider>();
        types.Register<RigidBody>();
        types.Register<Joint>();
        types.Register<NetworkTransform>();
        types.Register<SaveTransfer>();
        types.Register<TimelineTrack>();
        types.Register<SunAndSky>();
        types.Register<CoastLighting>();
        types.Register<Ocean>();
        types.Register<CoastFilm>();
        types.Register<CoastEffects>();
        foreach (var script in scripts) script.Register(types);
        return new(types, scripts);
    }

    public SceneSchema()
    {
        var builtins = _builtins.Value;
        Scripts = builtins.Scripts;
        Types = new(builtins.Types);
        Serializer = new(Types);
        // Existing scenes implicitly included the headland and its emitters. New scenes opt in.
        Serializer.AddMigration<Coast>(1, fields =>
        {
            fields.TryAdd(nameof(Coast.Terrain), true);
            fields.TryAdd(nameof(Coast.Beacon), true);
        });
        Serializer.AddMigration<CoastEffects>(1, fields =>
        {
            fields.TryAdd(nameof(CoastEffects.Emitter), new System.Text.Json.Nodes.JsonArray(-15.55f, 9.72f, -17.3f));
            fields.TryAdd(nameof(CoastEffects.DistortionSource), new System.Text.Json.Nodes.JsonArray(-10, 18.87f, -18));
            fields.TryAdd(nameof(CoastEffects.SprayCenter), new System.Text.Json.Nodes.JsonArray(-10, -18));
            fields.TryAdd(nameof(CoastEffects.SprayRadius), 9.1f);
        });
    }
}

public enum TraceView { Beauty, Albedo, Normals, Roughness, AmbientOcclusion, Direct, Indirect, Depth }

[EngineType("Scene")]
public sealed class SceneSettings : EngineObject
{
    [EngineProperty] public Vector4 Background { get; set; } = new(0.035f, 0.047f, 0.07f, 1);
    [EngineProperty] public Camera? MainCamera { get; set; }
    [EngineProperty] public Vector3 Gravity { get; set; } = new(0, -9.81f, 0);
    [EngineProperty(Hidden = true)] public string[] CompatibleSaves { get; set; } = [];
    [EngineProperty] public bool GameMenu { get; set; }
    [EngineProperty] public bool PathTracing { get; set; }
    [EngineProperty(Minimum = 1, Maximum = 24)] public int MaxBounces { get; set; } = 8;
    [EngineProperty] public TraceView TraceView { get; set; }
    [EngineProperty(Minimum = 0, Maximum = 10, Step = 0.01)] public float FogDensity { get; set; }
    [EngineProperty(Minimum = 0, Maximum = 2, Step = 0.01)] public float Bloom { get; set; }
    [EngineProperty] public bool Denoise { get; set; } = true;
    [EngineProperty(Minimum = -12, Maximum = 12, Step = 0.1)] public float ExposureEV { get; set; }
}

public sealed partial class SceneWorld : IDisposable
{
    internal const int MaxDepth = 128;
    internal long TransformRevision = 1;
    internal long ScriptRevision, ActivationRevision;
    private readonly ObjectStore _store;
    private readonly HashSet<Material> _prefabMaterials = [];
    private readonly List<GameObject> _nodes = [];
    private long _nextOrder;
    private bool _disposed;
    public SceneSchema Schema { get; }
    public SceneSettings Settings { get; }
    public double SimulationTime { get; internal set; }
    internal Timeline? CameraDirector;
    public Camera? ActiveCamera => CameraDirector?.CurrentCamera ?? Settings.MainCamera;
    public AudioMixer Audio { get; } = new();
    public GameSession? Session { get; internal set; }
    public Multiplayer? Network { get; internal set; }
    public InputActions Input { get; internal set; } = new();
    public Toy3D.Assets.AssetManager? Assets { get; internal set; }
    public SceneStreaming Streaming { get; } = new();
    public PhysicsWorld Physics { get; } = new();
    private EntityStore? _entities;
    public EntityStore Entities
    {
        get
        {
            ThrowIfDisposed();
            return _entities ??= new();
        }
    }
    public int EntityCount => _entities?.Count ?? 0;
    internal void ClearEntities()
    {
        _entities?.Dispose();
        _entities = null;
    }
    public NavigationMap Navigation { get; } = new();
    public IReadOnlyList<GameObject> Nodes => _nodes;
    public IEnumerable<Material> Materials => _store.Objects.OfType<Material>();

    public SceneWorld(SceneSchema? schema = null)
    {
        Schema = schema ?? new();
        _store = new();
        Settings = _store.Create<SceneSettings>("Scene");
    }

    private SceneWorld(SceneSchema schema, ObjectStore store)
    {
        Schema = schema;
        _store = store;
        try
        {
            if (store.Objects.OfType<SceneSettings>().Take(2).ToArray() is not [var settings])
                throw new InvalidDataException("Expected one scene.");
            Settings = settings;
            Bind(store.Objects);
            Validate();
        }
        catch { store.Dispose(); throw; }
    }

    public T? Find<T>(Guid id) where T : EngineObject => _store.Find<T>(id);

    public GameObject Create(string name, GameObject? parent = null)
    {
        CheckParent(parent);
        var node = _store.Create<GameObject>(name);
        node.Parent = parent;
        Add<Transform>(node);
        Register(node);
        return node;
    }

    private void Register(GameObject node)
    {
        node.EnterScene(this, _nextOrder++);
        _nodes.Add(node);
    }

    public Material CreateMaterial(string name) => _store.Create<Material>(name);

    public GameObject CreateMesh(Primitive shape, Material? material = null, GameObject? parent = null)
    {
        if (material != null) Require(material);
        var node = Create(shape.ToString(), parent);
        Add<MeshFilter>(node).Shape = shape;
        Add<MeshRenderer>(node).Material = material ?? CreateMaterial($"{shape} Material");
        return node;
    }

    public T Add<T>(GameObject node) where T : Component, new()
    {
        Require(node);
        var type = Schema.Types.Get<T>();
        if (node.Get<T>() != null) throw new InvalidOperationException($"Duplicate {type.Name}.");
        var part = _store.Create<T>(type.Name);
        Bind(node, part);
        return part;
    }

    private void Bind(GameObject node, Component part)
    {
        node.Bind(part);
        IndexReferences(part);
        if (_indices.TryGetValue(part.GetType(), out var index)) index.Add(part);
        if (part is ScriptComponent) ScriptRevision++;
        if (part is Collider collider) Physics.Register(collider);
    }

    private void Destroy(Component component)
    {
        if (component == CameraDirector) CameraDirector = null;
        if (component is TimelineTrack track) track.ReleaseMedia();
        if (component is Collider collider) Physics.Unregister(collider);
        if (component is ScriptComponent) ScriptRevision++;
        if (_indices.TryGetValue(component.GetType(), out var index)) index.Remove(component);
        _referenceOwners.Remove(component);
        _materialOwners.Remove(component);
        _store.Destroy(component);
    }

    public void Remove(Component component)
    {
        _store.CheckWritable();
        Require(component);
        if (component is Transform) throw new InvalidOperationException("Every GameObject needs a transform.");
        ClearReferences(component, null, null);
        if (component is Camera camera) ForgetCameras([camera]);
        if (component is Timeline)
            foreach (var track in Components<TimelineTrack>())
                if (track.Director == component.Node) track.Director = null;
        if (component is Blackboard)
            foreach (var agent in Components<NavigationAgent>())
                if (agent.BlackboardNode == component.Node) agent.BlackboardNode = null;
        bool release = _prefabMaterials.Count != 0 && (component is MeshRenderer || _materialOwners.ContainsKey(component));
        component.Node.Unbind(component);
        try { Destroy(component); }
        catch (Exception failure) when (release && !component.IsAlive)
        {
            try { ReleaseUnusedPrefabMaterials(); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
        if (release) ReleaseUnusedPrefabMaterials();
    }

    private void ForgetCameras(HashSet<Camera> cameras)
    {
        if (Settings.MainCamera is { } main && cameras.Contains(main)) Settings.MainCamera = null;
        foreach (var timeline in Components<Timeline>()) timeline.RemoveCameras(cameras);
    }

    public void Delete(GameObject root)
    {
        _store.CheckWritable();
        Require(root);
        DeleteSubtrees(Subtree(root), null);
    }

    /// <summary>Validate the entire selection first. Duplicate roots and nested selections are removed once.</summary>
    public void DeleteMany(IEnumerable<GameObject> roots)
    {
        _store.CheckWritable();
        ArgumentNullException.ThrowIfNull(roots);
        int capacity = roots.TryGetNonEnumeratedCount(out var count) ? Math.Min(count, _nodes.Count) : 0;
        var selected = new HashSet<GameObject>(capacity);
        foreach (var node in roots)
        {
            ArgumentNullException.ThrowIfNull(node);
            Require(node);
            selected.Add(node);
        }
        if (selected.Count == 0) return;
        if (selected.Count == 1) { Delete(selected.First()); return; }

        var removed = new List<GameObject>(selected.Count);
        foreach (var node in selected)
        {
            var parent = node.Parent;
            while (parent != null && !selected.Contains(parent)) parent = parent.Parent;
            if (parent == null) removed.Add(node);
        }
        // Parent-first expansion guarantees child-first teardown even if a descendant was selected first.
        for (int i = 0; i < removed.Count; ++i) removed.AddRange(removed[i].Children);
        selected.EnsureCapacity(removed.Count);
        selected.UnionWith(removed);
        DeleteSubtrees(removed, selected);
    }

    private void DeleteSubtrees(List<GameObject> removed, HashSet<GameObject>? membership)
    {
        ClearReferences(null, removed[0], membership);

        HashSet<Camera>? cameras = null;
        foreach (var node in removed)
            if (node.Get<Camera>() is { } camera) (cameras ??= []).Add(camera);
        if (cameras != null) ForgetCameras(cameras);

        List<Exception>? failures = null;
        for (int i = removed.Count - 1; i >= 0; i--)
        {
            var node = removed[i];
            for (int j = 0; j < node.Components.Count; j++)
            {
                // OnDestroyed runs after detachment. Finish the selection even if a
                // script fails, so a deleted component cannot remain on a live node.
                var part = node.Components[j];
                try { Destroy(part); }
                catch (Exception error) when (!part.IsAlive) { (failures ??= []).Add(error); }
            }
            _store.Destroy(node);
        }
        _nodes.RemoveAll(node => !node.IsAlive);
        ReleaseUnusedPrefabMaterials();
        if (failures != null) throw new AggregateException("Scene component cleanup failed.", failures);
    }

    private void ReleaseUnusedPrefabMaterials()
    {
        if (_prefabMaterials.Count == 0) return;
        HashSet<Material> used;
        using (_store.GuardMembership()) used = ReferencedMaterials(_nodes).ToHashSet();
        _prefabMaterials.RemoveWhere(material =>
        {
            if (used.Contains(material)) return false;
            _store.Destroy(material);
            return true;
        });
    }

    public void DeleteMaterial(Material material)
    {
        _store.CheckWritable();
        Require(material);
        using (_store.GuardMembership())
            if (ReferencedMaterials(_nodes).Contains(material))
                throw new InvalidOperationException("Material still in use.");
        _prefabMaterials.Remove(material);
        _store.Destroy(material);
    }

    public void Reparent(GameObject node, GameObject? parent, bool keepWorld = true)
    {
        _store.CheckWritable();
        Require(node);
        if (node.Parent == parent) return;
        int depth = CheckParent(parent, node);
        CheckSubtreeDepth(node, depth);
        if (keepWorld) node.Transform.Local = LocalFromWorld(parent, node.World);
        node.Parent = parent;
    }

    public void SetWorld(GameObject node, Matrix4x4 world)
    {
        Require(node);
        node.Transform.Local = LocalFromWorld(node.Parent, world);
    }

    /// <summary>Move in world space while preserving the exact local rotation and signed scale.</summary>
    public void SetWorldPosition(GameObject node, Vector3 position)
    {
        Require(node);
        if (node.Parent is { } parent)
        {
            var basis = parent.World;
            // Subtract the parent origin before applying the inverse basis to nearby points.
            position = Vector3.TransformNormal(position - basis.Translation, Transform3.Inverse(basis));
        }
        if (!Transform3.Finite(position)) throw new ArgumentException("Expected a finite position.", nameof(position));
        node.Transform.Position = position;
    }

    private static Transform3 LocalFromWorld(GameObject? parent, Matrix4x4 world) =>
        Transform3.FromMatrix(parent == null ? world : world * Transform3.Inverse(parent.World));

    public GameObject Duplicate(GameObject root)
    {
        Require(root);
        var copy = Copy(root, false);
        copy.Name += " Copy";
        return copy;
    }

    public void SaveMaterial(Material material, string path)
    {
        Require(material);
        using var preset = new SceneWorld(Schema);
        Schema.Serializer.CopyTo([material], preset._store);
        preset.Save(path);
    }

    public Material LoadMaterial(string path)
    {
        using var preset = Load(path, Schema);
        return ImportMaterial(preset);
    }

    public Material LoadMaterial(Guid asset)
    {
        using var preset = LoadAsset(asset, AssetKind.Material);
        return ImportMaterial(preset);
    }

    private SceneWorld LoadAsset(Guid asset, AssetKind kind)
    {
        var assets = Assets ?? throw new InvalidOperationException("Scene simulation requires an asset manager.");
        if (!assets.Catalog.TryGet(asset, out var record) || record.Kind != kind)
            throw new InvalidDataException($"Expected a {kind} asset.");
        using var lease = assets.Acquire(asset);
        return Deserialize(lease.Value, Schema);
    }

    private Material ImportMaterial(SceneWorld preset)
    {
        if (preset.Nodes.Count != 0 || preset.Materials.Take(2).ToArray() is not [var source])
            throw new InvalidDataException("Expected a single material.");
        return (Material)Schema.Serializer.CopyTo([source], _store)[source.Id];
    }

    public void SavePrefab(GameObject root, string path)
    {
        Require(root);
        using var prefab = new SceneWorld(Schema);
        prefab.Copy(root, true);
        prefab.Save(path);
    }

    public GameObject Instantiate(string path, GameObject? parent = null)
    {
        using var prefab = Load(path, Schema);
        return Instantiate(prefab, parent, false);
    }

    public GameObject Instantiate(Guid asset, GameObject? parent = null)
    {
        using var prefab = LoadAsset(asset, AssetKind.Prefab);
        return Instantiate(prefab, parent, true);
    }

    // Bound template memory to one prefab for the duration of a spawn batch. Every
    // instance still gets fresh identities, references, component state and materials.
    internal sealed class PrefabBatch(SceneWorld world) : IDisposable
    {
        private Guid _asset;
        private SceneWorld? _template;

        internal GameObject Instantiate(Guid asset)
        {
            if (_template == null || _asset != asset)
            {
                Clear();
                _template = world.LoadAsset(asset, AssetKind.Prefab);
                _asset = asset;
                // Preserve per-load construction and destruction callbacks on project types.
                if (_template._store.Objects.Any(static item => item.GetType().Assembly != typeof(SceneWorld).Assembly))
                {
                    using var single = _template;
                    _template = null;
                    return world.Instantiate(single, null, true);
                }
            }
            return world.Instantiate(_template, null, true);
        }

        public void Dispose() => Clear();

        private void Clear()
        {
            var previous = _template;
            _template = null;
            previous?.Dispose();
        }
    }

    internal SceneWorld ReadCell(byte[] content)
    {
        var prefab = Deserialize(content, Schema);
        try
        {
            foreach (var node in prefab.Nodes)
                foreach (var part in node.Components)
                    if (part is not (Transform or MeshFilter or MeshRenderer or LocalLight or Collider or Spin))
                        throw new InvalidDataException($"Unsupported streaming cell component: {part.Name}.");
            return prefab;
        }
        catch { prefab.Dispose(); throw; }
    }

    internal GameObject InstantiateCell(SceneWorld prefab, GameObject parent) => Instantiate(prefab, parent, true);

    private GameObject Instantiate(SceneWorld prefab, GameObject? parent, bool transientMaterials)
    {
        if (prefab.Nodes.Where(n => n.Parent == null).Take(2).ToArray() is not [var root])
            throw new InvalidDataException("Expected one prefab root.");
        int depth = CheckParent(parent);
        CheckSubtreeDepth(root, depth);
        var copy = Copy(root, true, transientMaterials);
        copy.Parent = parent;
        return copy;
    }

    private GameObject Copy(GameObject root, bool includeMaterials, bool transientMaterials = false)
    {
        var nodes = Subtree(root);
        List<EngineObject> group = [];
        foreach (var node in nodes)
        {
            group.Add(node);
            group.AddRange(node.Components);
        }
        if (includeMaterials)
        {
            using var guard = root.Scene._store.GuardMembership();
            group.AddRange(root.Scene.ReferencedMaterials(nodes, storedOnly: true).Distinct());
        }
        var copies = Schema.Serializer.CopyTo(group, _store);
        Bind(copies.Values);
        if (transientMaterials) _prefabMaterials.UnionWith(copies.Values.OfType<Material>());
        return (GameObject)copies[root.Id];
    }

    private static void CheckSubtreeDepth(GameObject root, int depth)
    {
        if (depth > MaxDepth) throw new InvalidOperationException("Hierarchy is too deep.");
        foreach (var child in root.Children) CheckSubtreeDepth(child, depth + 1);
    }

    private static List<GameObject> Subtree(GameObject root)
    {
        var result = new List<GameObject> { root };
        for (int i = 0; i < result.Count; i++) result.AddRange(result[i].Children);
        return result;
    }

    private void Bind(IEnumerable<EngineObject> items)
    {
        foreach (var item in items)
        {
            switch (item)
            {
                case GameObject node: Register(node); break;
                case Component part when part.Node != null: Bind(part.Node, part); break;
                case Material or SceneSettings: break;
                default: throw new InvalidDataException("Invalid scene entry.");
            }
        }
    }

    private void Require(EngineObject value)
    {
        ThrowIfDisposed();
        if (Find<EngineObject>(value.Id) != value) throw new ArgumentException("Object is outside this scene.");
    }

    internal void CheckPlacement(GameObject? parent, int levels)
    {
        if (levels < 1 || CheckParent(parent) > MaxDepth - levels + 1)
            throw new InvalidOperationException("Hierarchy is too deep.");
    }

    private int CheckParent(GameObject? parent, GameObject? node = null)
    {
        if (parent != null) Require(parent);
        int depth = Depth(parent, node);
        if (depth >= MaxDepth || node != null && IsDescendant(parent, node))
            throw new InvalidOperationException("Invalid parent or excessive hierarchy depth.");
        return depth + 1;
    }

    public static bool IsDescendant(GameObject? node, GameObject ancestor)
    {
        for (var current = node; current != null; current = current.Parent)
            if (current == ancestor) return true;
        return false;
    }

    private static int Depth(GameObject? node, GameObject? until = null)
    {
        int depth = 0;
        for (; node != until && node != null; node = node.Parent)
            if (++depth > MaxDepth) throw new InvalidDataException("Cyclic or excessively deep scene hierarchy.");
        return depth;
    }

    public void Validate()
    {
        ThrowIfDisposed();
        var revisions = Settings.CompatibleSaves;
        if (revisions is not { Length: <= 64 } || revisions.Any(r => r is not { Length: 64 } || !r.All(char.IsAsciiHexDigit)) ||
            revisions.Distinct(StringComparer.OrdinalIgnoreCase).Count() != revisions.Length)
            throw new InvalidDataException("Use up to 64 distinct scene revisions, each with 64 hexadecimal digits.");
        foreach (var node in _nodes)
        {
            Depth(node);
            if (node.Transform == null) throw new InvalidDataException("Missing transform.");
            node.Transform.Local.Validate();
            // Check every attached component, including disabled and inactive ones.
            var parts = node.Components;
            for (int i = 0; i < parts.Count; i++)
            {
                switch (parts[i])
                {
                    case Collider collider: collider.Validate(); break;
                    case RigidBody body: body.Validate(); break;
                    case Joint joint: joint.Describe(); break;
                    case CharacterMotor motor: motor.Validate(); break;
                    case AudioSource audio: audio.Validate(); break;
                    case AnimationPlayer player: player.ValidateBlend(); break;
                    case FullBodyIK rig: rig.Validate(); break;
                    case IKGoal goal: goal.Validate(); break;
                    case IKJoint limit: limit.Validate(); break;
                    case LocalLight light: light.Validate(); break;
                    case ParticleEmitter emitter: emitter.ValidateGraph(); break;
                    case StreamingCell cell: cell.Validate(); break;
                    case NavigationAgent agent: agent.ValidateTree(); break;
                    case NavigationLink link: link.Validate(); break;
                    case Timeline timeline: timeline.Validate(); break;
                    case TimelineTrack track: track.Validate(); break;
                    case Camera camera when camera.Near >= camera.Far:
                        throw new InvalidDataException("Expected camera near < far.");
                    case MeshRenderer { Material: { } material }: Require(material); break;
                }
            }
        }
        if (Settings.MainCamera != null) Require(Settings.MainCamera);
    }

    public byte[] Serialize() => Serialize(null);

    internal byte[] Serialize(byte[]? reusable)
    {
        Validate();
        return Schema.Serializer.Serialize(_store, SnapshotExclusions(), reusable);
    }

    internal ObjectSerializer.DocumentBuffer CaptureSnapshot(int maxBytes)
    {
        Validate();
        return Schema.Serializer.Capture(_store, SnapshotExclusions(), maxBytes);
    }

    internal bool ContentEquals(ReadOnlySpan<byte> expected)
    {
        Validate();
        return Schema.Serializer.ContentEquals(_store, expected, SnapshotExclusions());
    }

    public void Save(string path)
    {
        Validate();
        Schema.Serializer.Save(path, _store, SnapshotExclusions());
    }

    public static SceneWorld Load(string path, SceneSchema? schema = null) =>
        new(schema ??= new(), schema.Serializer.Load(path));

    public static SceneWorld Deserialize(ReadOnlyMemory<byte> bytes, SceneSchema? schema = null) =>
        new(schema ??= new(), schema.Serializer.Deserialize(bytes));

    public static SceneWorld Demo(SceneSchema? schema = null)
    {
        var scene = new SceneWorld(schema);
        var camera = scene.Create("Main Camera");
        var eye = new Vector3(4, 3.2f, 6);
        camera.Transform.Local = Transform3.FromMatrix(Matrix4x4.CreateWorld(eye, -eye, Vector3.UnitY));
        scene.Settings.MainCamera = scene.Add<Camera>(camera);
        var light = scene.Create("Sun");
        light.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(0.6f, -0.95f, 0);
        scene.Add<DirectionalLight>(light).Intensity = 1.15f;
        var coral = scene.CreateMaterial("Coral");
        coral.Tint = new(1, 0.26f, 0.1f, 1);
        var cube = scene.CreateMesh(Primitive.Cube, coral);
        cube.Transform.Position = new(-1.08f, 0, 0);
        cube.Transform.Scale = new(1.7f);
        scene.Add<Spin>(cube);
        var blue = scene.CreateMaterial("Cerulean");
        blue.Tint = new(0.12f, 0.55f, 1, 1);
        var sphere = scene.CreateMesh(Primitive.Sphere, blue);
        sphere.Transform.Position = new(1.08f, 0, 0);
        sphere.Transform.Scale = new(1.7f);
        var floor = scene.CreateMaterial("Slate");
        floor.Tint = new(0.19f, 0.24f, 0.32f, 1);
        floor.Tiling = new(8);
        var plane = scene.CreateMesh(Primitive.Plane, floor);
        plane.Transform.Position = new(0, -0.86f, 0);
        plane.Transform.Scale = new(11, 1, 9);
        return scene;
    }

    internal void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    internal void RequireIdle()
    {
        ThrowIfDisposed();
        CheckCanDispose();
    }

    // Check before a document swaps worlds. An active owner must keep its live handles.
    internal void CheckCanDispose()
    {
        if (_disposed) return;
        Physics.RequireIdle();
        CheckAccess();
    }

    internal void CheckAccess()
    {
        _store.CheckWritable();
        _entities?.CheckAccess();
    }

    /// <summary>Stop the owning engine first. A stopped scene can be played again until disposed.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        CheckCanDispose();
        ClearEntities();
        _disposed = true;
        try { _store.Dispose(); }
        finally
        {
            Settings.MainCamera = null;
            CameraDirector = null;
            _indices.Clear();
            _referenceFields.Clear();
            _referenceOwners.Clear();
            _referenceOwners.TrimExcess();
            _materialOwners.Clear();
            _materialOwners.TrimExcess();
            _prefabMaterials.Clear();
            _prefabMaterials.TrimExcess();
            _nodes.Clear();
            _nodes.TrimExcess();
            Physics.Release();
            Audio.Stop();
        }
    }
}
