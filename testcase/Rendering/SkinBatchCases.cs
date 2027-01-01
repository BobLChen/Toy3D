using System.Diagnostics;
using System.Numerics;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class SkinBatchCases
{
    private sealed class Store(ProjectPaths project) : IAssetStore
    {
        private readonly ProjectAssetStore _source = new(project);
        public readonly Dictionary<AssetKind, int> Reads = [];

        public Stream OpenRead(AssetRecord record)
        {
            Reads[record.Kind] = Reads.GetValueOrDefault(record.Kind) + 1;
            return _source.OpenRead(record);
        }
    }

    private static void LargePalette()
    {
        const int count = 129;
        using var temp = new TestDirectory();
        var project = ProjectPaths.Create(Path.Combine(temp.Root, "project"), "Bones");
        var path = SkinningCases.Rig(Path.Combine(temp.Root, "source"), count);
        var model = new ProjectBuilder(project).Import(path);
        using var assets = new AssetManager(project, 0);
        using var scene = new SceneWorld();
        var player = scene.InstantiateModel(assets, model.Id).Get<AnimationPlayer>()!;
        player.PlayOnStart = false;
        using var host = new EngineHost();
        host.Add(new SceneSimulation(scene, assets));
        host.Start();
        var bones = scene.Nodes.Where(n => n.Name == "Upper" || n.Name.StartsWith("Extra", StringComparison.Ordinal)).ToArray();
        var filter = scene.Nodes.Select(n => n.Get<MeshFilter>()).First(f => f?.Skin != null)!;
        var skin = filter.Skin!;
        Check(bones.Length == count && skin.Palette.Length == count * 2);
        for (int i = 0; i < count; i++)
        {
            bones[i].Transform.Scale = new(2, 3, 1);
            bones[i].Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, i / 41f);
            player.ApplySkin();
            if (i % 2 == 0) _ = filter.Deformed;
            else Check(skin.RasterStream() != null);
            for (int j = 0; j < count; j++)
            {
                Check(Matrix4x4.Invert(skin.Palette[j], out var inverse));
                Check(skin.Palette[count + j] == Matrix4x4.Transpose(inverse));
            }
        }
    }

    public static void Run()
    {
        LargePalette();
        using var temp = new TestDirectory();
        var project = ProjectPaths.Create(Path.Combine(temp.Root, "project"), "Actors");
        string folder = Path.Combine(temp.Root, "source");
        ModelFixture.Create(folder);
        var builder = new ProjectBuilder(project);
        var model = builder.Import(ModelFixture.Rig(folder));
        var store = new Store(project);
        using var assets = new AssetManager(builder.Build().Catalog, store, 0);
        using var scene = new SceneWorld();
        const int actors = 48;
        var players = new AnimationPlayer[actors];
        var bones = new GameObject[actors];
        var filters = new MeshFilter[actors];
        for (int i = 0; i < actors; i++)
        {
            int start = scene.Nodes.Count;
            var root = scene.InstantiateModel(assets, model.Id);
            players[i] = root.Get<AnimationPlayer>()!;
            players[i].PlayOnStart = false;
            bones[i] = scene.Nodes.Skip(start).Single(n => n.Name == "Upper");
            filters[i] = scene.Nodes.Skip(start).Select(n => n.Get<MeshFilter>()).First(f => f != null)!;
            if (i == 7) bones[i].Transform.ModelElement = -1;
        }
        store.Reads.Clear();
        using var host = new EngineHost();
        host.Add(new SceneSimulation(scene, assets));
        long before = GC.GetAllocatedBytesForCurrentThread();
        long begin = Stopwatch.GetTimestamp();
        host.Start();
        long end = Stopwatch.GetTimestamp();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Bind] {actors} actors, {Stopwatch.GetElapsedTime(begin, end).TotalMilliseconds:F2} ms, {bytes} B, " +
            string.Join(", ", store.Reads.Select(r => $"{r.Key} {r.Value}")));
        Check(store.Reads[AssetKind.ModelScene] == 1 && store.Reads[AssetKind.Skin] == 1);
        Check(store.Reads[AssetKind.Model] == 2 && store.Reads[AssetKind.Morph] == 2);
        var first = filters[0].Skin!;
        var second = filters[1].Skin!;
        Check(first.Offsets.Overlaps(second.Offsets) && first.Weights.Overlaps(second.Weights));
        Check(!first.Palette.Overlaps(second.Palette) && !first.Input.Overlaps(second.Input));
        var rest = filters[0].Deformed!.Vertices.ToArray();
        for (int i = 0; i < actors; i++)
        {
            var skin = filters[i].Skin!;
            Check(skin.Palette.Length == (i == 7 ? 0 : 2));
            Check(filters[i].Deformed!.Vertices.AsSpan().SequenceEqual(rest));
            Check(players[i].Morphs.Values.Single().Weight == 0);
        }

        var unmodified = filters[2].Deformed;
        bones[0].Transform.Position += Vector3.UnitX;
        players[1].Morphs.Values.Single().Override(1);
        host.Tick(0);
        Check(!filters[0].Deformed!.Vertices.AsSpan().SequenceEqual(rest));
        Check(!filters[1].Deformed!.Vertices.AsSpan().SequenceEqual(rest));
        Check(!filters[0].Deformed!.Vertices.AsSpan().SequenceEqual(filters[1].Deformed!.Vertices));
        Check(filters[2].Deformed == unmodified && filters[2].Deformed!.Vertices.AsSpan().SequenceEqual(rest));
        Check(players[2].Morphs.Values.Single().Weight == 0);
        players[0].Enabled = false;
        host.Tick(0);
        Check(filters[0].Skin == null && filters[1].Skin != null && assets.ResidentCount == 1);
        players[0].Enabled = true;
        host.Tick(0);
        Check(filters[0].Skin != null && filters[0].Skin != filters[1].Skin);
        Check(store.Reads[AssetKind.ModelScene] == 2 && store.Reads[AssetKind.Skin] == 2);
        Check(store.Reads[AssetKind.Model] == 3 && store.Reads[AssetKind.Morph] == 4);
        host.Dispose();
        Check(assets.ResidentCount == 0 && assets.ResidentBytes == 0 && filters.All(f => f.Skin == null));
    }
}
