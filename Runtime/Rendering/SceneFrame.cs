using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Core.Entities;
using Toy3D.Core.Geometry;
using Toy3D.Scenes;
using Toy3D.Shaders;

namespace Toy3D.Rendering;

public interface IRenderDevice : IDisposable
{
    string DeviceName { get; }
    RenderStatistics Statistics { get; }
    void Render(SceneFrame frame, int width, int height);
}

public readonly record struct RenderStatistics(int DrawCalls, int Instances, int Culled, int Triangles,
    int Pipelines, int Textures, ulong BufferCapacity, ulong ImageBytes, double? GpuMilliseconds, int InFlight);

[StructLayout(LayoutKind.Sequential)]
public readonly record struct InstanceData(Matrix4x4 Model, Vector4 Tint, Vector2 Tiling)
{
    public Vector2 Surface { get; init; }
    public Vector3 Emission { get; init; }
    public Matrix4x4 Previous { get; init; }
    public float Dissolve { get; init; }
}

[StructLayout(LayoutKind.Sequential)]
public readonly record struct SceneData(Matrix4x4 ViewProjection, Vector4 LightDirection, Vector4 LightColor);

public readonly record struct DrawBatch(ShaderVariant Shader, TextureData Texture, Sampling Sampler, MeshData Mesh,
    int Part, int FirstInstance, int Count)
{
    internal int ParticleBatch { get; init; }
    internal bool AllParts { get; init; }
}

internal readonly record struct TraceObject(MeshData Mesh, int Part, InstanceData Instance,
    SurfaceModel Surface, float Roughness, float Ior, Vector3 Emission, TextureData Color,
    Sampling Sampler, TextureData? Height, float BumpScale, TextureData? Opacity, TextureData? Normal);

internal readonly record struct TraceSettings(int Bounces, float Aspect, float Aperture, float Focus,
    TraceView View, bool Denoise, float Exposure, Vector3 Sky, Vector3 Sun, float Fog, float Bloom);

/// <summary>Reusable, backend-independent camera queue. A frame retains only the assets it references.</summary>
public sealed partial class SceneFrame(AssetManager assets, RenderPipelineAsset? pipeline = null) : IDisposable
{
    private readonly RenderPipelineAsset? _pipelineAsset = pipeline;
    public RenderPipeline Pipeline { get; } = pipeline == null ? new() :
        pipeline.CreatePipeline() ?? throw new InvalidOperationException("The asset returned no pipeline.");
    private Coast? _fallbackWorld;

    private readonly record struct Key(ShaderVariant Shader, TextureData Texture, Sampling Sampler, MeshData Mesh, int Part,
        bool SolidMeshShadow = false);
    private enum Queue : byte { Visible, Shadow, Transparent }
    private readonly record struct Item(int Group, Guid Node, Bounds Bounds, int ParticleBatch, EntityId Entity,
        Queue Queue, bool HiddenByPvs);
    internal readonly record struct ParticleBatch(ParticleStream Stream, InstanceData Material, MeshPart Part);
    internal List<ParticleBatch> ParticleBatches { get; } = [];
    internal Dictionary<ShaderVariant, ShaderVariant?> SurfacePrograms { get; } = [];
    private readonly Dictionary<Key, int> _groups = [];
    private readonly Dictionary<ShaderVariant, int> _programs = [];
    private readonly Dictionary<TextureData, int> _images = [];
    internal List<TraceObject> TraceObjects { get; } = [];
    internal TraceSettings? Trace { get; private set; }
    internal CoastFrame? Coast { get; private set; }
    private readonly List<Key> _keys = [];
    private readonly List<Item> _items = [];
    private int _visibleCount, _casterCount;
    private readonly List<DrawBatch> _transparentBatches = [], _uploads = [];
    private readonly List<DrawBatch> _shadowBatches = [];
    private Dictionary<Guid, Matrix4x4> _lastTransforms = [], _transforms = [];
    private Vector3 _eye;
    private Frustum _relativeFrustum;
    private readonly List<InstanceData> _instances = [];
    private readonly List<DrawBatch> _batches = [];
    private readonly Leases<Guid, MeshData> _models = new();
    private readonly Leases<Guid, TextureData> _textures = new();
    private readonly Leases<(Guid Id, string Names), ShaderVariant> _shaders = new();
    private static readonly TextureData White = new(1, 1, 1, false, [255, 255, 255, 255]);
    private readonly MeshStreaming _stream = new(assets);
    public MeshStreamStatus StreamStatus { get; private set; }
    private long _historyRevision;
    internal long StreamRevision => unchecked(_stream.Revision + _historyRevision);
    /// <summary>Discard temporal history after editing generated geometry or abruptly changing illumination.</summary>
    public void InvalidateHistory() => _historyRevision++;
    private AssetCatalog? _catalog;
    private long _generation;
    private bool _disposed;
    private readonly List<(int Queue, int Program, int Texture, int Bucket)> _drawOrder = [];
    private readonly List<int> _sortStorage = [];

    internal AssetManager Assets => assets;
    /// <summary>Append after Build, back to front. Layers are composited after camera post-processing.</summary>
    public List<CanvasLayer> Overlays { get; } = [];
    public CameraView Camera { get; private set; }
    public SceneData Scene { get; private set; }
    public Vector4 ClearColor { get; private set; }
    /// <summary>Use compute for eligible raster meshes. Disable for a reference CPU render.</summary>
    public bool GpuSkinning { get; set; } = true;
    internal Dictionary<MeshData, SkinInstance> Skins { get; } = [];
    private readonly Dictionary<ReadOnlyMemory<Vertex>, (SkinInstance Skin, MeshData Mesh)> _rasterPoses = [];
    public bool TransparentBackground { get; set; }
    public IReadOnlyList<DrawBatch> Batches => _batches;
    public ReadOnlySpan<InstanceData> Instances => UploadInstances[.._visibleCount];
    /// <summary>Reserved CPU bytes for instance rows, picking metadata and grouping scratch across all views.</summary>
    public long InstanceQueueBytes
    {
        get
        {
            long bytes = (long)_instances.Capacity * Unsafe.SizeOf<InstanceData>() +
                (long)_items.Capacity * Unsafe.SizeOf<Item>() +
                (long)_sortStorage.Capacity * sizeof(int) + (long)_drawOrder.Capacity * Unsafe.SizeOf<(int, int, int, int)>();
            foreach (var view in _views) bytes += view.InstanceQueueBytes;
            return bytes;
        }
    }

    internal ReadOnlySpan<InstanceData> UploadInstances => CollectionsMarshal.AsSpan(_instances);
    private ref readonly Item OpaqueItem(int index) => ref CollectionsMarshal.AsSpan(_items)[..OpaqueCount][index];
    internal bool HiddenByPvs(int index) => OpaqueItem(index).HiddenByPvs;
    internal bool SolidMeshShadow(int index) => _keys[OpaqueItem(index).Group].SolidMeshShadow;
    internal int OpaqueCount => _visibleCount + _casterCount;
    internal Bounds OpaqueBounds(int index) => OpaqueItem(index).Bounds;
    internal IReadOnlyList<DrawBatch> TransparentBatches => _transparentBatches;
    internal IReadOnlyList<DrawBatch> UploadBatches => _items.Count == OpaqueCount ? ShadowBatches : _uploads;
    internal IReadOnlyList<DrawBatch> ShadowBatches => _casterCount == 0 ? _batches : _shadowBatches;
    internal const int MaxLights = 64;
    internal const int MaxLocalShadows = 16;
    public int LocalShadowCount { get; private set; }
    internal readonly List<(LocalLight Source, Matrix4x4 World, float Distance)> Lights = new(MaxLights);
    public int LocalLightCount => Lights.Count;
    public int Culled { get; private set; }
    public int Triangles { get; private set; }

    public static CameraView GameCamera(SceneWorld world, float aspect)
    {
        if (world.ActiveCamera is { Enabled: true } main && main.Node.ActiveInHierarchy) return main.View(aspect);
        if (world.FirstActive<Camera>() is { } camera) return camera.View(aspect);
        var eye = new Vector3(4, 3.2f, 6);
        return new(Matrix4x4.CreateWorld(eye, -eye, Vector3.UnitY), aspect, 0.05f, 1000, float.DegreesToRadians(55));
    }

    private void BeginBuild()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_catalog != assets.Catalog)
        {
            Release();
            _catalog = assets.Catalog;
        }
        _generation++;
        (_lastTransforms, _transforms) = (_transforms, _lastTransforms);
        ClearDraws();
    }

    private void ClearDraws()
    {
        Lights.Clear();
        LocalShadowCount = 0;
        _items.Clear();
        _visibleCount = _casterCount = 0;
        Skins.Clear();
        _rasterPoses.Clear();
        ParticleBatches.Clear();
        _prototypes.Clear();
        _instanceMaterials.Clear();
        SurfacePrograms.Clear();
        _transparentBatches.Clear();
        _uploads.Clear();
        _shadowBatches.Clear();
        _transforms.Clear();
        _instances.Clear();
        _batches.Clear();
        _groups.Clear();
        _keys.Clear();
        _programs.Clear();
        _images.Clear();
        Triangles = Culled = 0;
        TraceObjects.Clear();
        Overlays.Clear();
    }

    internal void BuildPreview(SceneWorld world, ShaderVariant shader, float seconds)
    {
        Build(world, 1);
        if (_batches.Count != 1 || Coast != null || Trace != null)
        {
            Release();
            throw new InvalidOperationException("A preview requires one forward mesh.");
        }
        _batches[0] = _batches[0] with { Shader = shader };
        Scene = Scene with { LightColor = new(Scene.LightColor.AsVector3(), seconds) };
    }

    public void Build(SceneWorld world, float aspect, CameraView? camera = null) =>
        BuildScene(world, aspect, camera, default);

    private void BuildScene(SceneWorld world, float aspect, CameraView? camera, ReadOnlySpan<ProceduralSurface> surfaces)
    {
        BeginBuild();
        try
        {
            var lens = camera == null && world.ActiveCamera is { Enabled: true } main && main.Node.ActiveInHierarchy
                ? main : null;
            if (lens != null && BuildSplit(world, aspect, lens)) return;
            TrimViews(0);
            BuildCamera(world, aspect, camera, lens, surfaces);
        }
        catch (Exception failure)
        {
            Discard(failure);
            throw;
        }
    }

    private void Discard(Exception failure)
    {
        // Partial rows must not become pickable or feed the next frame's motion history.
        Array.Clear(_subjects);
        InvalidateHistory();
        try { Release(); }
        catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
    }

    private void BuildCamera(SceneWorld world, float aspect, CameraView? camera, Camera? lens,
        ReadOnlySpan<ProceduralSurface> surfaces = default)
    {
        var settings = world.Settings;
        var previous = Coast;
        Coast = CoastFrame.Read(world, lens, previous);
        var options = new CameraPipelineSettings(Coast, settings.PathTracing, settings.Background);
        Pipeline.ConfigureCamera(world, ref options);
        if (options.Path == RenderPath.Realtime)
        {
            Coast ??= CoastFrame.Read(world, lens, previous, _fallbackWorld ??= new())!;
            options.BindDefaults(Coast);
            Coast.Settings = options;
        }
        else Coast = null;
        options.Validate();
        Trace = options.Path == RenderPath.PathTracing ? new(settings.MaxBounces, lens?.AspectRatio ?? 0,
            lens?.ApertureRadius ?? 0, lens?.FocusDistance ?? 1, settings.TraceView, settings.Denoise,
            MathF.Pow(2, settings.ExposureEV), new(options.Background.X, options.Background.Y, options.Background.Z),
            default, settings.FogDensity, settings.Bloom) : null;
        Camera = camera ?? GameCamera(world, Trace is { Aspect: > 0 } trace ? trace.Aspect : aspect);
        if (Coast != null)
        {
            _eye = Camera.World.Translation;
            _relativeFrustum = new(Camera.ViewRelativeTo(_eye) * Camera.Projection);
            GatherLights(world, Coast);
        }
        _stream.Begin(Coast, _eye);
        ClearColor = TransparentBackground ? default : options.Background;
        Vector3 direction = Vector3.Normalize(new Vector3(1, 2, 1)), radiance = Vector3.One;
        var light = world.FirstActive<DirectionalLight>();
        if (light != null)
        {
            direction = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, light.Node.World));
            radiance = light.Color * light.Intensity;
        }
        RecentGroups recent = default;
        foreach (var filter in world.Components<MeshFilter>())
        {
            var node = filter.Node;
            if (!filter.Enabled || !node.ActiveInHierarchy ||
                node.Get<MeshRenderer>() is not { Enabled: true } renderer) continue;
            var emitter = node.Get<ParticleEmitter>();
            if (emitter != null && (!emitter.Enabled || emitter.Live.IsEmpty && emitter.Stream == null)) continue;
            var transform = node.World;
            if (Coast != null && renderer.StreamWithWorld &&
                !_stream.Include(node.Id, transform.Translation, filter, renderer, Coast.Rays)) continue;
            MeshData mesh;
            if (GpuSkinning && Trace == null && Coast?.Rays != true && filter.Skin is { } skin &&
                RasterMesh(skin) is { } stream)
                mesh = stream;
            else mesh = filter.Deformed ?? (filter.Shape == Primitive.Imported
                ? _models.Get(filter.Mesh, _generation, assets, static (a, id) => a.AcquireMesh(id))
                : Primitives.Get(filter.Shape));
            if (filter.Submesh >= mesh.Parts.Length || filter.Submesh < -1)
                throw new InvalidDataException("Submesh outside model.");
            if (node.Get<EntityRenderer>() is { Enabled: true, Running: true })
            {
                if (Coast != null) _transforms[node.Id] = transform;
                _prototypes.Add(node.Id, new(renderer, mesh, filter.Submesh, transform,
                    _lastTransforms.GetValueOrDefault(node.Id, transform), KeywordNames(renderer.Material)));
                continue;
            }
            if (emitter != null)
            {
                var live = emitter.Live;
                string shaderKeywords = KeywordNames(renderer.Material);
                int first = Math.Max(0, filter.Submesh);
                int end = filter.Submesh < 0 ? mesh.Parts.Length : first + 1;
                if (emitter.Stream is { } particleStream && Trace == null)
                {
                    for (int part = first; part < end; ++part)
                        Add(node.Id, renderer, transform, mesh, part, shaderKeywords: shaderKeywords, particles: particleStream);
                }
                bool reusable = live.Length > 1 && CanReuseMaterial;
                for (int index = 0; index < live.Length; index++)
                {
                    ref readonly var particle = ref live[index];
                    var (size, tint) = emitter.Appearance(index);
                    if (size < 1e-5f) continue;
                    var model = Matrix4x4.CreateScale(size) * Matrix4x4.CreateRotationY(particle.Angle);
                    model.Translation = particle.Position;
                    var prior = model;
                    prior.Translation = particle.Previous;
                    for (int part = first; part < end; part++)
                        AddInstance(node.Id, renderer, mesh, part, tint, in model, in prior, shaderKeywords, reusable);
                }
                continue;
            }
            if (Coast != null) _transforms[node.Id] = transform;
            if (filter.Submesh >= 0) Add(node.Id, renderer, transform, mesh, filter.Submesh, recent: recent);
            else for (int part = 0; part < mesh.Parts.Length; part++) Add(node.Id, renderer, transform, mesh, part, recent: recent);
        }
        if (_prototypes.Count > 0 && world.EntityCount > 0)
            world.Entities.Run(world.Entities.Query.With<EntityVisual>(), new GatherEntities(this), workers: 1);
        if (Trace is { } config && light != null) Trace = config with { Sun = radiance };
        Scene = new(Camera.ViewProjection, new(direction, 0), new(radiance, (float)world.SimulationTime));
        if (!surfaces.IsEmpty) AddSurfaces(surfaces);
        GroupItems();
        Append(0, _visibleCount, _batches);
        if (_casterCount > 0)
        {
            _shadowBatches.AddRange(_batches);
            Append(_visibleCount, OpaqueCount, _shadowBatches);
        }
        if (_items.Count > OpaqueCount)
        {
            Append(OpaqueCount, _items.Count, _transparentBatches);
            _uploads.AddRange(ShadowBatches);
            _uploads.AddRange(_transparentBatches);
        }
        TrimPickIndices();
        StreamStatus = _stream.End();
        _models.Trim(_generation);
        _textures.Trim(_generation);
        _shaders.Trim(_generation);
    }

    private MeshData? RasterMesh(SkinInstance skin)
    {
        // Only the most recent pose per source. A crowd with different animations never
        // degenerates into a pairwise search. Submeshes keep their own materials and IDs.
        var input = skin.InputMemory;
        if (_rasterPoses.TryGetValue(input, out var last) && ReferenceEquals(last.Skin.Influences, skin.Influences))
        {
            // Normal matrices are derived lazily from these transforms. Ignore their cache state.
            var a = skin.Palette[..(skin.Palette.Length / 2)];
            var b = last.Skin.Palette[..(last.Skin.Palette.Length / 2)];
            if (MemoryMarshal.AsBytes(a).SequenceEqual(MemoryMarshal.AsBytes(b))) return last.Mesh;
        }
        if (skin.RasterStream() is not { } mesh) return null;
        Skins.Add(mesh, skin);
        _rasterPoses[input] = (skin, mesh);
        return mesh;
    }

    // Collect before mesh extraction so off-camera casters are included even when a lamp follows its geometry.
    private void GatherLights(SceneWorld world, CoastFrame coast)
    {
        coast.LocalRays = false;
        foreach (var local in world.Components<LocalLight>())
        {
            var node = local.Node;
            if (local is { Enabled: true, Intensity: > 0 } && node.ActiveInHierarchy)
            {
                var pose = node.World;
                var relative = pose.Translation - _eye;
                var radius = new Vector3(local.Range);
                if (_relativeFrustum.Intersects(new(relative - radius, relative + radius)))
                {
                    float distance = relative.LengthSquared();
                    int at = Lights.Count;
                    while (at > 0 && Lights[at - 1].Distance > distance) at--;
                    if (at < MaxLights)
                    {
                        if (Lights.Count == MaxLights) Lights.RemoveAt(MaxLights - 1);
                        Lights.Insert(at, (local, pose, distance));
                    }
                }
            }
        }
        if (!coast.On(RenderFeature.Deferred)) return;
        foreach (var (light, _, _) in Lights)
        {
            if (light.Shadows == LocalShadow.Off || light.ShadowStrength <= 0) continue;
            if (light.Shadows == LocalShadow.RayTraced && coast.On(RenderFeature.RayTracedShadow) && coast.On(RenderFeature.RayTracing))
                coast.LocalRays = true;
            if (++LocalShadowCount == MaxLocalShadows) break;
        }
    }

    private void Enqueue(int group, Guid node, in InstanceData data, Bounds bounds, ParticleStream? particles,
        EntityId entity, bool visible, bool transparent, bool hidden = false)
    {
        var queue = transparent ? Queue.Transparent : visible ? Queue.Visible : Queue.Shadow;
        if (queue == Queue.Visible) _visibleCount++;
        else if (queue == Queue.Shadow) _casterCount++;
        // Keep rare GPU stream references out of the per-instance sort and clear path.
        int batch = 0;
        if (particles != null)
        {
            var key = _keys[group];
            ParticleBatches.Add(new(particles, data, key.Mesh.Parts[key.Part]));
            batch = ParticleBatches.Count;
        }
        _items.Add(new(group, node, bounds, batch, entity, queue, hidden));
        _instances.Add(data);
    }

    private void Append(int start, int end, List<DrawBatch> batches)
    {
        var rows = CollectionsMarshal.AsSpan(_items);
        for (int i = start; i < end;)
        {
            ref readonly var item = ref rows[i];
            var key = _keys[item.Group];
            if (item.ParticleBatch != 0)
            {
                batches.Add(new(key.Shader, key.Texture, key.Sampler, key.Mesh, key.Part, i, 1)
                    { ParticleBatch = item.ParticleBatch });
                i++;
                continue;
            }
            int first = i++;
            while (i < end && rows[i].Group == item.Group && rows[i].ParticleBatch == 0) i++;
            batches.Add(new(key.Shader, key.Texture, key.Sampler, key.Mesh, key.Part, first, i - first));
        }
    }

    private void GroupItems()
    {
        var rows = CollectionsMarshal.AsSpan(_items);
        int groups = _keys.Count;
        if (rows.Length < 2 || groups == 1 && (_visibleCount == rows.Length ||
            _casterCount == rows.Length || OpaqueCount == 0)) return;
        // Each queue gets a separate range for every draw key. Preserve first-use
        // ordering within queues, even when one key is both visible and shadow-only.
        int queues = rows.Length > OpaqueCount ? 3 : _casterCount > 0 ? 2 : 1;
        int buckets = checked(queues * groups);
        CollectionsMarshal.SetCount(_sortStorage, checked(buckets + rows.Length));
        var storage = CollectionsMarshal.AsSpan(_sortStorage);
        var offsets = storage[..buckets];
        var order = storage[buckets..];
        offsets.Clear();
        foreach (ref readonly var row in rows) offsets[(int)row.Queue * groups + row.Group]++;
        _drawOrder.Clear();
        for (int queue = 0; queue < queues; ++queue)
        for (int group = 0; group < groups; ++group)
        {
            int bucket = queue * groups + group;
            if (offsets[bucket] == 0) continue;
            var key = _keys[group];
            _drawOrder.Add((queue, _programs[key.Shader], _images[key.Texture], bucket));
        }
        if (_drawOrder.Count == 1) return;
        _drawOrder.Sort();
        int start = 0;
        foreach (var key in _drawOrder)
        {
            int count = offsets[key.Bucket];
            offsets[key.Bucket] = start;
            start += count;
        }
        // Permute the upload buffer alongside its metadata. Picking reads the
        // same transform by index and never needs a second copy of each instance.
        var instances = CollectionsMarshal.AsSpan(_instances);
        for (int i = 0; i < rows.Length; i++) order[offsets[(int)rows[i].Queue * groups + rows[i].Group]++] = i;
        for (int i = 0; i < rows.Length; i++)
        {
            if (order[i] == i) continue;
            var saved = rows[i];
            var data = instances[i];
            int index = i;
            while (order[index] != i)
            {
                int next = order[index];
                rows[index] = rows[next];
                instances[index] = instances[next];
                order[index] = index;
                index = next;
            }
            rows[index] = saved;
            instances[index] = data;
            order[index] = index;
        }
    }

    private static string KeywordNames(Material? material) => material?.KeywordKey() ?? "";

    // The far cascade extends 800 m along the light and 380 m on either side, centred up to 236 m ahead.
    private bool InShadowRange(Bounds bounds) =>
        Vector3.DistanceSquared(_eye, Vector3.Clamp(_eye, bounds.Min, bounds.Max)) <= 1210 * 1210;

    private bool IsVisible(Bounds bounds) => Coast == null ? Camera.Frustum.Intersects(bounds) :
        !Coast.On(RenderFeature.FrustumCulling) || _relativeFrustum.Intersects(new(bounds.Min - _eye, bounds.Max - _eye));

    // Only the current camera build can reuse these draw groups. Per-node tint,
    // temporal transforms, bounds and pick identity are still evaluated for each row.
    private readonly record struct MeshGroup(MeshData Mesh, int Part, Material? Material,
        bool Imported, Guid? Texture, int Group);

    [InlineArray(4)]
    private struct RecentGroups
    {
        private MeshGroup _first;
    }

    private Key ResolveKey(MeshRenderer renderer, MeshData mesh, int index, bool transparent, string? shaderKeywords)
    {
        ref readonly var part = ref mesh.Parts[index];
        var material = renderer.Material;
        var shaderId = material?.Shader ?? default;
        bool graph = shaderId != Guid.Empty && assets.Catalog[shaderId].Path.EndsWith(".shadergraph", StringComparison.OrdinalIgnoreCase);
        string names = shaderKeywords ?? KeywordNames(material);
        if (graph) names = Coast == null ? "" : transparent ? "TRANSPARENT" :
            Coast.On(RenderFeature.Deferred) ? "DEFERRED" : "FORWARD";
        var shader = ResolveShader(shaderId, names);
        if (graph && Coast != null && !SurfacePrograms.ContainsKey(shader))
            SurfacePrograms.Add(shader, transparent ? null : ResolveShader(shaderId, "SHADOW"));

        ShaderVariant ResolveShader(Guid id, string flags) => _shaders.Get((id, flags), _generation, assets, static (a, key) =>
        {
            string[] keywords = key.Names.Length == 0 ? [] : key.Names.Split(' ');
            return key.Id == Guid.Empty ? a.BuiltInShader("mesh", keywords) : a.Shader(key.Id, keywords);
        });
        bool imported = renderer.UseModelMaterials;
        var id = renderer.TextureOverride ?? material?.Texture ?? default;
        bool useModelTexture = imported && id == Guid.Empty && renderer.TextureOverride == null;
        if (useModelTexture) id = part.Texture;
        var texture = id != Guid.Empty
            ? _textures.Get(id, _generation, assets, static (a, id) => a.AcquireTexture(id))
            : useModelTexture && part.Embedded >= 0 ? mesh.Images[part.Embedded] : White;
        return new(shader, texture, useModelTexture ? part.Sampler : default, mesh, index);
    }

    private void Add(Guid node, MeshRenderer renderer, Matrix4x4 model, MeshData mesh, int index,
        Vector4? instanceTint = null, Matrix4x4? previousPose = null, string? shaderKeywords = null,
        ParticleStream? particles = null, EntityId entity = default, bool reusable = false, Span<MeshGroup> recent = default)
    {
        var bounds = mesh.Bounds[index].Transform(model);
        // A single emitter marker stands in for the whole indirect draw. Its bounds do not enclose the particles.
        bool visible = particles != null || IsVisible(bounds);
        bool caster = !visible && Coast != null && InShadowRange(bounds);
        if (!visible) Culled++;
        if (!visible && !caster && Trace == null && Coast?.Rays != true) return;
        ref readonly var part = ref mesh.Parts[index];
        var material = renderer.Material;
        bool transparent = Coast != null && material?.Transparent == true;
        if (transparent && !visible) return;
        int group = -1;
        foreach (ref readonly var entry in recent)
        {
            if (entry.Mesh == null) break;
            if (entry.Mesh == mesh && entry.Part == index && entry.Material == material &&
                entry.Imported == renderer.UseModelMaterials && entry.Texture == renderer.TextureOverride)
            {
                group = entry.Group;
                break;
            }
        }
        var key = group < 0 ? ResolveKey(renderer, mesh, index, transparent, shaderKeywords) : _keys[group];
        var color = renderer.TintOverride ?? material?.Tint ?? Vector4.One;
        if (renderer.UseModelMaterials) color *= part.Tint;
        var baseTint = color;
        if (instanceTint != null && !reusable) color *= instanceTint.Value;
        float exposure = material?.Exposure ?? 1;
        color *= new Vector4(exposure, exposure, exposure, 1);
        var data = new InstanceData(model, color, material?.Tiling ?? Vector2.One)
        {
            Surface = new(material?.Surface == SurfaceModel.Mirror ? 0 : material?.Roughness ?? 0.55f,
                material?.Surface is SurfaceModel.Metal or SurfaceModel.Mirror ? 1 : 0),
            Emission = material?.Emission ?? default,
            Dissolve = Coast?.On(RenderFeature.Dissolve) == true ? Math.Clamp(material?.Dissolve ?? 0, 0, 1) : 0,
        };
        if (particles == null && !transparent && (Trace != null || Coast?.Rays == true))
        {
            // Mirrors, secondary rays and shadows all need geometry outside the primary frustum.
            TraceObjects.Add(new(mesh, index, data, material?.Surface ?? SurfaceModel.Diffuse,
                material?.Roughness ?? 0, material?.Ior ?? 1.5f, material?.Emission ?? default, key.Texture, key.Sampler,
                Map(material?.HeightMap), material?.BumpScale ?? 0, Map(material?.OpacityMap), Map(material?.NormalMap)));
            if (!visible && !caster) return;
        }
        if (Coast != null) data = data with { Previous = previousPose ?? _lastTransforms.GetValueOrDefault(node, model) };
        if (Coast?.World.DebugFeature is RenderFeature.WorldStreaming or RenderFeature.WorldPartition)
            data = data with { Tint = new(_stream.Diagnostic(model.Translation, renderer.StreamWithWorld), data.Tint.W) };
        if (group < 0)
        {
            if (!_groups.TryGetValue(key, out group))
            {
                _groups.Add(key, group = _keys.Count);
                _keys.Add(key);
                _programs.TryAdd(key.Shader, _programs.Count);
                _images.TryAdd(key.Texture, _images.Count);
            }
            if (!recent.IsEmpty)
            {
                recent[..^1].CopyTo(recent[1..]);
                recent[0] = new(mesh, index, material, renderer.UseModelMaterials, renderer.TextureOverride, group);
            }
        }
        if (reusable)
        {
            // Preserve the original multiplication order. Particles apply exposure
            // after their animated tint. Entities tint an already exposed prototype.
            bool particle = entity == default;
            var basis = new InstanceMaterial(group, particle ? baseTint : data.Tint, data.Tiling, data.Surface,
                data.Emission, data.Dissolve, transparent, particle ? exposure : 1);
            _instanceMaterials.Add((node, index), basis);
            data = data with { Tint = basis.Color(instanceTint.GetValueOrDefault(Vector4.One)) };
        }
        Enqueue(group, node, in data, bounds, particles, entity, visible, transparent);
        if (visible) Triangles += part.IndexCount / 3;
    }

    private TextureData? Map(Guid? id) => id is { } key && key != Guid.Empty
        ? _textures.Get(key, _generation, assets, static (a, value) => a.AcquireTexture(value))
        : null;

    public bool TryGetMesh(Guid id, out MeshData mesh) => _models.TryGet(id, out mesh);

    public Guid? Pick(Vector2 screen) => Pick(screen, out _);

    /// <summary>Returns the owning node, and a live entity handle when hitting an instanced entity.</summary>
    public Guid? Pick(Vector2 screen, out EntityId entity)
    {
        entity = default;
        if (_views.Count > 0)
        {
            for (int i = 0; i < _views.Count; i++)
            {
                var rect = Viewport(i);
                var local = (screen - new Vector2(rect.X, rect.Y)) / new Vector2(rect.Z, rect.W);
                if (local is { X: >= 0 and < 1, Y: >= 0 and < 1 }) return _views[i].Pick(local, out entity);
            }
            return null;
        }
        var ray = Camera.Ray(screen);
        Guid? hit = null;
        EntityId selected = default;
        float closest = float.PositiveInfinity;
        Hit(0, _visibleCount);
        Hit(OpaqueCount, _items.Count);
        entity = selected;
        return hit;

        void Hit(int first, int end)
        {
            var rows = CollectionsMarshal.AsSpan(_items);
            var instances = UploadInstances;
            for (int i = first; i < end; i++)
            {
                ref readonly var item = ref rows[i];
                if (item.ParticleBatch != 0 || !ray.Intersect(item.Bounds, out float entry) || entry > closest) continue;
                var key = _keys[item.Group];
                var mesh = Skins.TryGetValue(key.Mesh, out var skin) ? skin.CpuMesh : key.Mesh;
                float distance = PickMesh(mesh, key.Part, instances[i].Model, ray, closest);
                if (distance >= closest) continue;
                closest = distance;
                hit = item.Node;
                selected = item.Entity;
            }
        }
    }

    private void Release()
    {
        ClearDraws();
        _lastTransforms.Clear();
        Coast = null;
        Trace = null;
        Camera = default;
        Scene = default;
        ClearColor = default;
        ClearPickIndices();
        // This is a camera teardown, catalog change or failed build. Normal
        // frames retain their capacity and perform only the logical clear.
        _items.TrimExcess();
        _instances.TrimExcess();
        _sortStorage.Clear();
        _sortStorage.TrimExcess();
        _drawOrder.Clear();
        _drawOrder.TrimExcess();
        _transforms.TrimExcess();
        _lastTransforms.TrimExcess();
        _batches.TrimExcess();
        _shadowBatches.TrimExcess();
        _transparentBatches.TrimExcess();
        _uploads.TrimExcess();
        _keys.TrimExcess();
        _groups.TrimExcess();
        TraceObjects.TrimExcess();
        ParticleBatches.TrimExcess();
        _stream.Reset();
        StreamStatus = default;
        _models.Trim(-1);
        _textures.Trim(-1);
        _shaders.Trim(-1);
        TrimViews(0);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _catalog = null;
        Array.Clear(_subjects);
        try { Release(); }
        catch (Exception failure)
        {
            try { Pipeline.Dispose(); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
        Pipeline.Dispose();
    }

    private sealed class Leases<TKey, T> where TKey : notnull where T : class
    {
        private sealed class Entry(AssetLease<T> lease)
        {
            public AssetLease<T> Lease => lease;
            public long Used;
        }

        private readonly Dictionary<TKey, Entry> _active = [];

        public T Get(TKey key, long generation, AssetManager manager, Func<AssetManager, TKey, AssetLease<T>> load)
        {
            if (!_active.TryGetValue(key, out var entry)) _active.Add(key, entry = new(load(manager, key)));
            entry.Used = generation;
            return entry.Lease.Value;
        }

        public bool TryGet(TKey key, out T value)
        {
            if (_active.TryGetValue(key, out var entry))
            {
                value = entry.Lease.Value;
                return true;
            }
            value = null!;
            return false;
        }

        public void Trim(long generation)
        {
            foreach (var (key, entry) in _active)
            {
                if (entry.Used == generation) continue;
                _active.Remove(key);
                entry.Lease.Dispose();
            }
        }
    }
}
