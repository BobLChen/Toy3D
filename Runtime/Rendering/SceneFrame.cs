using System.Numerics;
using System.Runtime.InteropServices;
using Toy3D.Assets;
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
public readonly record struct InstanceData(Matrix4x4 Model, Vector4 Tint, Vector2 Tiling);

[StructLayout(LayoutKind.Sequential)]
public readonly record struct SceneData(Matrix4x4 ViewProjection, Vector4 LightDirection, Vector4 LightColor);

public readonly record struct DrawBatch(ShaderVariant Shader, TextureData Texture, Sampling Sampler, MeshData Mesh,
    int Part, int FirstInstance, int Count);

internal readonly record struct TraceObject(MeshData Mesh, int Part, InstanceData Instance,
    SurfaceModel Surface, float Roughness, float Ior, Vector3 Emission, TextureData Color,
    Sampling Sampler, TextureData? Height, float BumpScale, TextureData? Opacity, TextureData? Normal);

internal readonly record struct TraceSettings(int Bounces, float Aspect, float Aperture, float Focus,
    TraceView View, bool Denoise, float Exposure, Vector3 Sky, Vector3 Sun, float Fog, float Bloom);

/// <summary>Reusable, backend-independent camera queue. A frame retains only the assets it references.</summary>
public sealed class SceneFrame(AssetManager assets) : IDisposable
{
    private readonly record struct Key(ShaderVariant Shader, TextureData Texture, Sampling Sampler, MeshData Mesh, int Part);
    private readonly record struct Item(int Group, Guid Node, InstanceData Data, Bounds Bounds);
    private readonly Dictionary<Key, int> _groups = [];
    private readonly Dictionary<ShaderVariant, int> _programs = [];
    private readonly Dictionary<TextureData, int> _images = [];
    internal List<TraceObject> TraceObjects { get; } = [];
    internal TraceSettings? Trace { get; private set; }
    internal CoastFrame? Coast { get; private set; }
    private readonly List<Key> _keys = [];
    private readonly List<Item> _visible = [];
    private readonly List<InstanceData> _instances = [];
    private readonly List<DrawBatch> _batches = [];
    private readonly Leases<Guid, MeshData> _models = new();
    private readonly Leases<Guid, TextureData> _textures = new();
    private readonly Leases<(Guid Id, string Names), ShaderVariant> _shaders = new();
    private static readonly TextureData White = new(1, 1, 1, false, [255, 255, 255, 255]);
    private AssetCatalog? _catalog;
    private long _generation;
    private bool _disposed;
    private Comparison<Item>? _sort;

    internal AssetManager Assets => assets;
    public CameraView Camera { get; private set; }
    public SceneData Scene { get; private set; }
    public Vector4 ClearColor { get; private set; }
    public bool TransparentBackground { get; set; }
    public IReadOnlyList<DrawBatch> Batches => _batches;
    public ReadOnlySpan<InstanceData> Instances => CollectionsMarshal.AsSpan(_instances);
    public int Culled { get; private set; }
    public int Triangles { get; private set; }

    public static CameraView GameCamera(SceneWorld world, float aspect)
    {
        if (world.Settings.MainCamera is { Enabled: true } main && main.Node.ActiveInHierarchy) return main.View(aspect);
        for (int i = 0; i < world.Nodes.Count; i++)
            if (world.Nodes[i].Get<Camera>() is { Enabled: true } camera && camera.Node.ActiveInHierarchy)
                return camera.View(aspect);
        var eye = new Vector3(4, 3.2f, 6);
        return new(Matrix4x4.CreateWorld(eye, -eye, Vector3.UnitY), aspect, 0.05f, 1000, float.DegreesToRadians(55));
    }

    public void Build(SceneWorld world, float aspect, CameraView? camera = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_catalog != assets.Catalog)
        {
            Release();
            _catalog = assets.Catalog;
        }
        _generation++;
        _visible.Clear();
        _instances.Clear();
        _batches.Clear();
        _groups.Clear();
        _keys.Clear();
        _programs.Clear();
        _images.Clear();
        Triangles = Culled = 0;
        TraceObjects.Clear();
        var settings = world.Settings;
        var lens = camera == null && settings.MainCamera is { Enabled: true } main && main.Node.ActiveInHierarchy
            ? main : null;
        Coast = CoastFrame.Read(world, lens);
        Trace = Coast == null && settings.PathTracing ? new(settings.MaxBounces, lens?.AspectRatio ?? 0,
            lens?.ApertureRadius ?? 0, lens?.FocusDistance ?? 1, settings.TraceView, settings.Denoise,
            MathF.Pow(2, settings.ExposureEV), new(settings.Background.X, settings.Background.Y, settings.Background.Z),
            default, settings.FogDensity, settings.Bloom) : null;
        Camera = camera ?? GameCamera(world, Trace is { Aspect: > 0 } trace ? trace.Aspect : aspect);
        ClearColor = TransparentBackground ? default : world.Settings.Background;
        Vector3 direction = Vector3.Normalize(new Vector3(1, 2, 1)), radiance = Vector3.One;
        bool hasLight = false;
        for (int i = 0; i < world.Nodes.Count; i++)
        {
            var node = world.Nodes[i];
            if (!node.ActiveInHierarchy) continue;
            if (!hasLight && node.Get<DirectionalLight>() is { Enabled: true } light)
            {
                direction = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, node.World));
                radiance = light.Color * light.Intensity;
                hasLight = true;
            }
            if (node.Get<MeshFilter>() is not { Enabled: true } filter ||
                node.Get<MeshRenderer>() is not { Enabled: true } renderer) continue;
            var mesh = filter.Shape == Primitive.Imported
                ? _models.Get(filter.Mesh, _generation, assets, static (a, id) => a.Acquire(id, MeshData.Decode))
                : Primitives.Get(filter.Shape);
            if (filter.Submesh >= mesh.Parts.Length || filter.Submesh < -1)
                throw new InvalidDataException("Submesh outside model.");
            var transform = node.World;
            if (filter.Submesh >= 0) Add(node.Id, renderer, transform, mesh, filter.Submesh);
            else for (int part = 0; part < mesh.Parts.Length; part++) Add(node.Id, renderer, transform, mesh, part);
        }
        if (Trace is { } config && hasLight) Trace = config with { Sun = radiance };
        Scene = new(Camera.ViewProjection, new(direction, 0), new(radiance, 0));
        _visible.Sort(_sort ??= Compare);
        foreach (var item in _visible)
        {
            var key = _keys[item.Group];
            if (_batches.Count > 0 && _visible[_instances.Count - 1].Group == item.Group)
                _batches[^1] = _batches[^1] with { Count = _batches[^1].Count + 1 };
            else _batches.Add(new(key.Shader, key.Texture, key.Sampler, key.Mesh, key.Part, _instances.Count, 1));
            _instances.Add(item.Data);
        }
        _models.Trim(_generation);
        _textures.Trim(_generation);
        _shaders.Trim(_generation);
    }

    private int Compare(Item a, Item b)
    {
        var x = _keys[a.Group];
        var y = _keys[b.Group];
        int order = _programs[x.Shader].CompareTo(_programs[y.Shader]);
        if (order != 0) return order;
        order = _images[x.Texture].CompareTo(_images[y.Texture]);
        return order == 0 ? a.Group.CompareTo(b.Group) : order;
    }

    private void Add(Guid node, MeshRenderer renderer, Matrix4x4 model, MeshData mesh, int index)
    {
        var bounds = mesh.Bounds[index].Transform(model);
        bool visible = Coast?.On(RenderFeature.FrustumCulling) == false || Camera.Frustum.Intersects(bounds);
        if (!visible && Trace == null && Coast?.Rays != true) { Culled++; return; }
        var part = mesh.Parts[index];
        var material = renderer.Material;
        var keywords = material?.Keywords ?? [];
        string names = keywords.Length == 0 ? "" : string.Join(' ', keywords.Order(StringComparer.Ordinal));
        var shader = _shaders.Get((material?.Shader ?? default, names), _generation, assets, static (a, key) =>
        {
            string[] keywords = key.Names.Length == 0 ? [] : key.Names.Split(' ');
            return key.Id == Guid.Empty ? a.BuiltInShader("mesh", keywords) : a.Shader(key.Id, keywords);
        });
        bool imported = renderer.UseModelMaterials;
        var id = renderer.TextureOverride ?? material?.Texture ?? default;
        bool useModelTexture = imported && id == Guid.Empty && renderer.TextureOverride == null;
        if (useModelTexture) id = part.Texture;
        var texture = id != Guid.Empty
            ? _textures.Get(id, _generation, assets, static (a, id) => a.Acquire(id, TextureData.Decode))
            : useModelTexture && part.Embedded >= 0 ? mesh.Images[part.Embedded] : White;
        var key = new Key(shader, texture, useModelTexture ? part.Sampler : default, mesh, index);
        var color = renderer.TintOverride ?? material?.Tint ?? Vector4.One;
        if (imported) color *= part.Tint;
        float exposure = material?.Exposure ?? 1;
        color *= new Vector4(exposure, exposure, exposure, 1);
        var data = new InstanceData(model, color, material?.Tiling ?? Vector2.One);
        if (Trace != null || Coast?.Rays == true)
        {
            // Mirrors, secondary rays and shadows all need geometry outside the primary frustum.
            TraceObjects.Add(new(mesh, index, data, material?.Surface ?? SurfaceModel.Diffuse,
                material?.Roughness ?? 0, material?.Ior ?? 1.5f, material?.Emission ?? default, texture, key.Sampler,
                Map(material?.HeightMap), material?.BumpScale ?? 0, Map(material?.OpacityMap), Map(material?.NormalMap)));
            if (!visible) { Culled++; return; }
        }
        if (!_groups.TryGetValue(key, out var group))
        {
            _groups.Add(key, group = _keys.Count);
            _keys.Add(key);
            _programs.TryAdd(shader, _programs.Count);
            _images.TryAdd(texture, _images.Count);
        }
        _visible.Add(new(group, node, data, bounds));
        Triangles += part.IndexCount / 3;
    }

    private TextureData? Map(Guid? id) => id is { } key && key != Guid.Empty
        ? _textures.Get(key, _generation, assets, static (a, value) => a.Acquire(value, TextureData.Decode))
        : null;

    public bool TryGetMesh(Guid id, out MeshData mesh) => _models.TryGet(id, out mesh);

    public Guid? Pick(Vector2 screen)
    {
        var ray = Camera.Ray(screen);
        Guid? hit = null;
        float closest = float.PositiveInfinity;
        foreach (var item in _visible)
        {
            if (!ray.Intersect(item.Bounds, out float entry) || entry > closest) continue;
            var key = _keys[item.Group];
            var mesh = key.Mesh;
            var part = mesh.Parts[key.Part];
            for (int i = part.FirstIndex; i < part.FirstIndex + part.IndexCount; i += 3)
            {
                if (!ray.Intersect(Position(i), Position(i + 1), Position(i + 2), out var distance) || distance >= closest)
                    continue;
                closest = distance;
                hit = item.Node;
            }
            Vector3 Position(int i) => Vector3.Transform(mesh.Vertices[mesh.Indices[i]].Position, item.Data.Model);
        }
        return hit;
    }

    private void Release()
    {
        _models.Trim(-1);
        _textures.Trim(-1);
        _shaders.Trim(-1);
    }

    public void Dispose()
    {
        Release();
        _disposed = true;
        _groups.Clear();
        _keys.Clear();
        _programs.Clear();
        _images.Clear();
        _batches.Clear();
        TraceObjects.Clear();
        Coast = null;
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
