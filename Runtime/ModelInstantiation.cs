using Toy3D.Assets;
using Toy3D.Core.Geometry;

namespace Toy3D.Scenes;

public static class ModelInstantiation
{
    /// <summary>Read and validate the hierarchy and its material settings once. Prepare again after reimport.</summary>
    public static ModelTemplate PrepareModel(this AssetManager assets, Guid id) => new(assets, id);

    /// <summary>Instantiate a model once. For repeated spawns, reuse a prepared template.</summary>
    public static GameObject InstantiateModel(this SceneWorld world, AssetManager assets, Guid id, GameObject? parent = null) =>
        assets.PrepareModel(id).Instantiate(world, parent);

    public static Material LoadModelMaterial(this SceneWorld world, AssetManager assets, Guid id)
    {
        var data = assets.ReadFields(id, AssetKind.ModelMaterial, ModelMaterialData.Load);
        return CreateSurface(world, Path.GetFileNameWithoutExtension(assets.Catalog[id].Path), data);
    }

    internal static Material CreateSurface(SceneWorld world, string name, ModelMaterialData? data)
    {
        var material = world.CreateMaterial(name);
        if (data == null) return material;
        material.Tint = data.BaseColor;
        material.Emission = data.Emission;
        material.Roughness = Math.Clamp(data.Roughness, 0, 1);
        material.Surface = data.Metallic >= 0.5f ? SurfaceModel.Metal : SurfaceModel.Diffuse;
        foreach (var map in data.Textures)
        {
            switch (map.Usage)
            {
                case TextureUsage.Color:
                    if (map.Property.Contains("Diffuse", StringComparison.OrdinalIgnoreCase) ||
                        map.Property.Contains("Base", StringComparison.OrdinalIgnoreCase) ||
                        map.Property.Contains("Albedo", StringComparison.OrdinalIgnoreCase)) material.Texture = map.Texture;
                    break;
                case TextureUsage.Normal: material.NormalMap = map.Texture; break;
                case TextureUsage.Height: material.HeightMap = map.Texture; break;
                case TextureUsage.Opacity: material.OpacityMap = map.Texture; break;
            }
        }
        material.Transparent = material.Tint.W < 1 || material.OpacityMap != Guid.Empty;
        return material;
    }
}

/// <summary>
/// A snapshot of model hierarchy and component defaults. Instances share no mutable scene objects.
/// Meshes, textures and animation payloads remain unloaded until requested by the engine.
/// </summary>
public sealed class ModelTemplate
{
    private readonly record struct Slot(int Material, string? Child);
    private readonly record struct Node(string Name, int Element, int Parent, Transform3 Local, bool Visible,
        CameraData? Camera, LightData? Light, Guid Mesh, Slot[] Slots);

    private readonly Node[] _nodes;
    private readonly (string Name, ModelMaterialData? Data)[] _surfaces;
    private readonly int _levels;
    private readonly Guid _model, _clip;
    private readonly bool _animated;

    internal ModelTemplate(AssetManager assets, Guid id)
    {
        ArgumentNullException.ThrowIfNull(assets);
        var catalog = assets.Catalog;
        var scene = assets.ReadFields(id, AssetKind.ModelScene, f => ModelSceneData.Load(f, includeConnections: false));
        var materials = new Dictionary<Guid, int>();
        var surfaces = new List<(string, ModelMaterialData?)>();
        var cameras = new Dictionary<Guid, CameraData>();
        var lights = new Dictionary<Guid, LightData>();
        _nodes = new Node[scene.Nodes.Length];
        var levels = new int[_nodes.Length];
        for (int i = 0; i < _nodes.Length; i++)
        {
            ref readonly var source = ref scene.Nodes[i];
            string name = i == 0 ? Path.GetFileNameWithoutExtension(catalog[id].Path) : scene.Elements[source.Element].Name;
            if (string.IsNullOrWhiteSpace(name)) name = $"Node {i}";
            var local = new Transform3(source.Position, source.Rotation, source.Scale);
            local.Validate();
            levels[i] = i == 0 ? 1 : levels[source.Parent] + 1;
            CameraData? camera = null;
            if (source.Camera != Guid.Empty && !cameras.TryGetValue(source.Camera, out camera))
            {
                camera = assets.ReadFields(source.Camera, AssetKind.Camera, CameraData.Load);
                float near = Math.Max(0.001f, camera.Near), far = Math.Max(camera.Far, near + 0.01f);
                if (near >= far) throw new InvalidDataException("Invalid camera clipping planes.");
                camera = camera with { Near = near, Far = far };
                cameras.Add(source.Camera, camera);
            }
            LightData? light = null;
            if (source.Light != Guid.Empty && !lights.TryGetValue(source.Light, out light))
            {
                light = assets.ReadFields(source.Light, AssetKind.Light, LightData.Load);
                lights.Add(source.Light, light);
            }

            Slot[] slots = [];
            if (source.Mesh != Guid.Empty)
            {
                if (catalog[source.Mesh].Kind != AssetKind.Model || source.Materials.Length == 0)
                    throw new InvalidDataException("Invalid mesh binding.");
                slots = new Slot[source.Materials.Length];
                for (int j = 0; j < slots.Length; j++)
                {
                    Guid asset = source.Materials[j];
                    if (!materials.TryGetValue(asset, out int index))
                    {
                        index = surfaces.Count;
                        materials.Add(asset, index);
                        if (asset == Guid.Empty) surfaces.Add(("Default", null));
                        else surfaces.Add((Path.GetFileNameWithoutExtension(catalog[asset].Path),
                            assets.ReadFields(asset, AssetKind.ModelMaterial, ModelMaterialData.Load)));
                    }
                    slots[j] = new(index, slots.Length == 1 ? null : $"{name} · {j + 1}");
                }
            }
            _levels = Math.Max(_levels, levels[i] + (slots.Length > 1 ? 1 : 0));
            _nodes[i] = new(name, source.Element, source.Parent, local, source.Visible, camera, light, source.Mesh, slots);
        }
        _surfaces = surfaces.ToArray();
        _model = id;
        _clip = scene.Elements.FirstOrDefault(e => e.Type == ModelElementType.AnimationStack).Asset;
        _animated = _clip != Guid.Empty || scene.Elements.Any(e =>
            e.Type is ModelElementType.SkinCluster or ModelElementType.BlendChannel);
        if (!ReferenceEquals(catalog, assets.Catalog))
            throw new InvalidOperationException("Asset catalog changed while preparing the model.");
    }

    public GameObject Instantiate(SceneWorld world, GameObject? parent = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        world.CheckPlacement(parent, _levels);
        var materials = new Material?[_surfaces.Length];
        var nodes = new GameObject[_nodes.Length];
        for (int i = 0; i < nodes.Length; i++)
        {
            ref readonly var source = ref _nodes[i];
            var node = nodes[i] = world.Create(source.Name, i == 0 ? parent : nodes[source.Parent]);
            node.Transform.ModelElement = source.Element;
            node.Transform.Local = source.Local;
            node.Active = source.Visible;
            if (source.Camera is { } data)
            {
                var camera = world.Add<Camera>(node);
                camera.Orthographic = data.Orthographic;
                camera.Height = Math.Clamp(data.OrthoExtent * 2, 0.01f, 10000);
                camera.FieldOfViewDegrees = Math.Clamp(data.VerticalFov, 1, 175);
                camera.AspectRatio = Math.Clamp(data.Aspect, 0, 8);
                camera.Near = data.Near;
                camera.Far = data.Far;
                world.Settings.MainCamera ??= camera;
            }
            if (source.Light is { Type: ModelLightType.Directional } sun)
            {
                var light = world.Add<DirectionalLight>(node);
                light.Color = sun.Color;
                light.Intensity = Math.Clamp(sun.Intensity, 0, 16);
            }
            for (int j = 0; j < source.Slots.Length; j++)
            {
                var slot = source.Slots[j];
                var surface = _surfaces[slot.Material];
                var material = materials[slot.Material] ??= ModelInstantiation.CreateSurface(world, surface.Name, surface.Data);
                var target = slot.Child == null ? node : world.Create(slot.Child, node);
                var filter = world.Add<MeshFilter>(target);
                filter.Shape = Primitive.Imported;
                filter.Mesh = source.Mesh;
                filter.Submesh = j;
                world.Add<MeshRenderer>(target).Material = material;
            }
        }
        if (_animated)
        {
            var player = world.Add<AnimationPlayer>(nodes[0]);
            player.Model = _model;
            player.Clip = _clip;
        }
        return nodes[0];
    }
}
