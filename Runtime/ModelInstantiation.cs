using Toy3D.Assets;

namespace Toy3D.Scenes;

/// <summary>Instantiate the hierarchy using asset references. Meshes and images remain unloaded until rendering.</summary>
public static class ModelInstantiation
{
    public static GameObject InstantiateModel(this SceneWorld world, AssetManager assets, Guid id, GameObject? parent = null)
    {
        var scene = assets.ReadFields(id, AssetKind.ModelScene, f => ModelSceneData.Load(f, includeConnections: false));
        var materials = new Dictionary<Guid, Material>();
        var nodes = new GameObject[scene.Nodes.Length];
        for (int i = 0; i < nodes.Length; i++)
        {
            var source = scene.Nodes[i];
            string name = i == 0 ? Path.GetFileNameWithoutExtension(assets.Catalog[id].Path) : scene.Elements[source.Element].Name;
            var node = nodes[i] = world.Create(string.IsNullOrWhiteSpace(name) ? $"Node {i}" : name,
                i == 0 ? parent : nodes[source.Parent]);
            node.Transform.ModelElement = source.Element;
            node.Transform.Local = new(source.Position, source.Rotation, source.Scale);
            node.Active = source.Visible;
            if (source.Camera != Guid.Empty)
            {
                var data = assets.ReadFields(source.Camera, AssetKind.Camera, CameraData.Load);
                var camera = world.Add<Camera>(node);
                camera.Orthographic = data.Orthographic;
                camera.Height = Math.Clamp(data.OrthoExtent * 2, 0.01f, 10000);
                camera.FieldOfViewDegrees = Math.Clamp(data.VerticalFov, 1, 175);
                camera.AspectRatio = Math.Clamp(data.Aspect, 0, 8);
                camera.Near = Math.Max(0.001f, data.Near);
                camera.Far = Math.Max(data.Far, camera.Near + 0.01f);
                world.Settings.MainCamera ??= camera;
            }
            if (source.Light != Guid.Empty &&
                assets.ReadFields(source.Light, AssetKind.Light, LightData.Load) is { Type: ModelLightType.Directional } sun)
            {
                var light = world.Add<DirectionalLight>(node);
                light.Color = sun.Color;
                light.Intensity = Math.Clamp(sun.Intensity, 0, 16);
            }
            if (source.Mesh == Guid.Empty) continue;
            if (assets.Catalog[source.Mesh].Kind != AssetKind.Model || source.Materials.Length == 0)
                throw new InvalidDataException("Invalid mesh binding.");
            for (int j = 0; j < source.Materials.Length; j++)
            {
                Guid asset = source.Materials[j];
                if (!materials.TryGetValue(asset, out var material))
                {
                    material = asset == Guid.Empty ? world.CreateMaterial("Default") : world.LoadModelMaterial(assets, asset);
                    materials.Add(asset, material);
                }
                GameObject target = source.Materials.Length == 1 ? node : world.Create($"{node.Name} · {j + 1}", node);
                var filter = world.Add<MeshFilter>(target);
                filter.Shape = Primitive.Imported;
                filter.Mesh = source.Mesh;
                filter.Submesh = j;
                world.Add<MeshRenderer>(target).Material = material;
            }
        }
        var clip = scene.Elements.FirstOrDefault(e => e.Type == ModelElementType.AnimationStack);
        if (clip.Asset != Guid.Empty || scene.Elements.Any(e => e.Type is ModelElementType.SkinCluster or ModelElementType.BlendChannel))
        {
            var player = world.Add<AnimationPlayer>(nodes[0]);
            player.Model = id;
            player.Clip = clip.Asset;
        }
        return nodes[0];
    }

    public static Material LoadModelMaterial(this SceneWorld world, AssetManager assets, Guid id)
    {
        var data = assets.ReadFields(id, AssetKind.ModelMaterial, ModelMaterialData.Load);
        var material = world.CreateMaterial(Path.GetFileNameWithoutExtension(assets.Catalog[id].Path));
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
