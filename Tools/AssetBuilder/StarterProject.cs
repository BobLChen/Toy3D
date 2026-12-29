using SkiaSharp;
using Toy3D.Scenes;

namespace Toy3D.Assets.Build;

public static class StarterProject
{
    public static ProjectPaths Create(string root)
    {
        var directory = new DirectoryInfo(root);
        if (directory.Exists && directory.EnumerateFileSystemInfos().Any())
            throw new IOException("Choose an empty directory for the project.");
        var paths = ProjectPaths.Create(root, directory.Name);
        string scenes = Directory.CreateDirectory(Path.Combine(paths.Sources, "Scenes")).FullName;
        string maps = Directory.CreateDirectory(Path.Combine(paths.Sources, "Textures")).FullName;
        Pattern("Grid", (x, y) => x < 3 || y < 3 ? (byte)152 : (byte)234);
        Pattern("Weave", (x, y) => (x / 32 + y / 32) % 2 == 0 ? (byte)246 : (byte)201);
        var builder = new ProjectBuilder(paths);
        var textures = builder.Build().Catalog;
        using var world = SceneWorld.Demo();
        var cube = world.Nodes.Single(n => n.Get<MeshFilter>()?.Shape == Primitive.Cube);
        var plane = world.Nodes.Single(n => n.Get<MeshFilter>()?.Shape == Primitive.Plane);
        var material = cube.Get<MeshRenderer>()!.Material!;
        material.Texture = textures["Textures/Weave.png"].Id;
        plane.Get<MeshRenderer>()!.Material!.Texture = textures["Textures/Grid.png"].Id;
        world.Save(Path.Combine(scenes, "Main.toy3d"));
        world.SavePrefab(cube, Path.Combine(paths.Sources, "Cube.prefab"));
        world.SaveMaterial(material, Path.Combine(paths.Sources, "Coral.material"));
        builder.Build();
        paths.Configure(paths.Settings with { StartupScene = "Scenes/Main.toy3d" });
        return paths;

        void Pattern(string name, Func<int, int, byte> brightness)
        {
            using var image = new SKBitmap(128, 128);
            for (int y = 0; y < 128; y++)
            for (int x = 0; x < 128; x++)
            {
                byte v = brightness(x, y);
                image.SetPixel(x, y, new(v, v, v));
            }
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            ProjectPaths.WriteAtomic(Path.Combine(maps, name + ".png"), png.ToArray());
        }
    }
}
