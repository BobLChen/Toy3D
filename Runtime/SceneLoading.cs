using System.Text.Json;
using Toy3D.Assets;
using Toy3D.Scenes;

namespace Toy3D;

public static class SceneLoading
{
    public static ProjectPaths? FindProject(string path)
    {
        for (var dir = Directory.GetParent(Path.GetFullPath(path)); dir?.Parent != null; dir = dir.Parent)
            if (dir.Name.Equals("Assets", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(Path.Combine(dir.Parent.FullName, ProjectPaths.SettingsFile)))
                return new(dir.Parent.FullName);
        return null;
    }

    public static bool IsTriangle(string path)
    {
        if (new FileInfo(path).Length > 64 * 1024) return false;
        using var json = JsonDocument.Parse(ProjectPaths.ReadBytes(path, 64 * 1024));
        var objects = json.RootElement.GetProperty("objects");
        return objects.GetArrayLength() == 1 && objects[0].GetProperty("type").GetString() == "Toy3D.Triangle";
    }

    public static SceneWorld Startup(ProjectPaths project, AssetManager assets, SceneSchema? schema = null)
    {
        var path = project.Settings.StartupScene ?? throw new InvalidDataException("Configure the project's startup scene.");
        var record = assets.Catalog[path];
        if (record.Kind != AssetKind.Scene) throw new InvalidDataException("Expected a .toy3d scene.");
        using var lease = assets.Acquire(record.Id);
        return SceneWorld.Deserialize(lease.Value, schema);
    }
}
