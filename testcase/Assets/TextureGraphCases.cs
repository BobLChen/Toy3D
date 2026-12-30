using System.Text.Json;
using SkiaSharp;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Scenes;
using static Tests;

internal static class TextureGraphCases
{
    public static void Run()
    {
        using var temp = new TestDirectory();
        var project = ProjectPaths.Create(temp.Root, "Material lab");
        var file = ProjectPaths.Resolve(project.Sources, "Plate.texgraph");
        var graph = TextureGraph.Stripes() with { Size = 128 };
        byte[] Serialize(TextureGraph value) => JsonSerializer.SerializeToUtf8Bytes(value, ProjectPaths.Json);
        var copy = TextureGraph.Read(Serialize(graph));
        Check(copy.Nodes.SequenceEqual(graph.Nodes) && copy.Output == 6);
        var original = graph.Render(file, 128);
        Check(original.SequenceEqual(copy.Render(file, 128)) && original.Distinct().Count() > 100);
        Check(!original.SequenceEqual((graph with { Nodes = [.. graph.Nodes.Select(n => n with { Seed = 2 })] }).Render(file, 128)));
        Reject<InvalidDataException>(() => TextureGraph.Read("{"u8));
        Reject<InvalidDataException>(() => TextureGraph.Read(new byte[128 * 1024 + 1]));
        Reject<InvalidDataException>(() => (graph with { Size = 999 }).Validate());
        Reject<InvalidDataException>(() => (graph with { Output = 9 }).Validate());
        Reject<InvalidDataException>(() => (graph with { Nodes = [.. graph.Nodes, graph.Nodes[0]] }).Validate());
        Reject<InvalidDataException>(() => (graph with { Nodes = [.. graph.Nodes, new(7, MapOperation.Invert, 0, 0, 7)] }).Validate());
        Reject<InvalidDataException>(() => (graph with { Nodes = [.. graph.Nodes, new(7, MapOperation.Invert, 0, 0, 8),
            new(8, MapOperation.Add, 0, 0, 1, 7)] }).Validate());
        Reject<InvalidDataException>(() => (graph with { Nodes = [.. graph.Nodes, new(7, MapOperation.Color, float.NaN, 0)] }).Validate());
        Reject<OperationCanceledException>(() => graph.Render(file, 128, token: new(true)));
        foreach (var bad in new[] { "../image.png", "C:/secret.png", "other.texgraph", "image.png:extra" })
            Reject<InvalidDataException>(() => (graph with { Nodes = [.. graph.Nodes, new(7, MapOperation.Image, 0, 0, Image: bad)] }).Validate());
        foreach (var op in Enum.GetValues<MapOperation>())
        {
            var single = new TextureGraph(1, 32, 1, [new(1, op, 0, 0)]);
            var pixels = single.Render(file, 32);
            Check(pixels.Length == 4096 && Enumerable.Range(0, 1024).All(i => pixels[4 * i + 3] == 255));
        }
        var blend = new TextureGraph(1, 32, 1, [new(1, MapOperation.Blend, 0, 0)]);
        Check(blend.Render(file, 4, false)[0] == 128 && blend.Render(file, 4)[0] == 188);
        var src = ProjectPaths.Resolve(project.Sources, "Image.png");
        using var bmp = new SKBitmap(4, 4);
        void Paint(SKColor color)
        {
            bmp.Erase(color);
            using var png = bmp.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(src, png.ToArray());
        }
        Paint(SKColors.Red);
        var maps = new TextureGraph(1, 64, 3,
        [
            new(1, MapOperation.Image, 0, 0, Image: "Image.png"),
            new(2, MapOperation.Invert, 160, 0, 1),
            new(3, MapOperation.Multiply, 300, 0, 2, 2),
            new(4, MapOperation.Image, 0, 100, Image: "Dormant.png"),
        ]);
        File.WriteAllBytes(file, Serialize(maps));
        var mask = TextureImporter.Load(file, new ImportSettings(Guid.Empty, Usage: TextureUsage.Metallic));
        Check(mask is { Srgb: false, Format: TextureFormat.BC4 });
        var builder = new ProjectBuilder(project);
        var first = builder.Build().Catalog;
        var map = first["Plate.texgraph"];
        Check(map.Kind == AssetKind.Texture && map.Storage == AssetStorage.Imported && map.Dependencies.Length == 0);
        Check(builder.Build().Built == 0);
        Reject<IOException>(() => builder.Move("Plate.texgraph", "Plate.png"));
        Check(maps.Render(file, 1).SequenceEqual(new byte[] { 0, 255, 255, 255 }));
        Paint(SKColors.Blue);
        var changed = builder.Build();
        var second = changed.Catalog[map.Id];
        Check(changed.Built == 2 && second.Revision != map.Revision && second.Blob != map.Blob);
        var worldFile = ProjectPaths.Resolve(project.Sources, "Start.toy3d");
        using (var scene = SceneWorld.Demo())
        {
            scene.Materials.First().Texture = map.Id;
            scene.Save(worldFile);
        }
        project.Configure(project.Settings with { StartupScene = "Start.toy3d" });
        string game = Path.Combine(temp.Root, "Game");
        builder.Cook(game);
        using var assets = new AssetManager(new ProjectPaths(game), 0);
        Check(assets.Catalog[map.Id].Dependencies.Length == 0 && assets.ResidentCount == 0);
        Check(!assets.Catalog.Entries.Any(e => e.Path == "Image.png") && !Directory.Exists(Path.Combine(game, "Assets")));
        using (var lease = assets.AcquireTexture(map.Id))
            Check(lease.Value is { Width: 64, Height: 64, Levels: 7, Format: TextureFormat.BC1 }, lease.Value.Info.ToString());
        Check(assets.ResidentCount == 0);
        File.WriteAllBytes(file, Serialize(maps with { Output = 4 }));
        Reject<FileNotFoundException>(() => builder.Build());
        Check(AssetCatalog.Open(project)[map.Id].Revision == second.Revision);
    }
}
