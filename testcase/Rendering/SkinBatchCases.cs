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
        public int FailMaterial;

        public Stream OpenRead(AssetRecord record)
        {
            Reads[record.Kind] = Reads.GetValueOrDefault(record.Kind) + 1;
            if (record.Kind == AssetKind.ModelMaterial && Reads[record.Kind] == FailMaterial)
                throw new IOException("Model material unavailable.");
            return _source.OpenRead(record);
        }
    }

    private sealed class Metadata : IAssetStore
    {
        private readonly Dictionary<Guid, byte[]> _files = [];
        private readonly List<AssetRecord> _records = [];
        public int Reads;
        public AssetManager Open() => new(new AssetCatalog(new(1, _records.ToArray())), this);

        public Guid Add(AssetKind kind, Action<Stream> write)
        {
            using var stream = new MemoryStream();
            write(stream);
            var id = Guid.NewGuid();
            var data = stream.ToArray();
            string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
            _records.Add(new(id, $"{id:N}.asset", kind, hash, hash, data.Length, [], AssetStorage.Imported));
            _files.Add(id, data);
            return id;
        }

        public Stream OpenRead(AssetRecord record)
        {
            Reads++;
            return new MemoryStream(_files[record.Id], false);
        }
    }

    private static void TemplateDefaults()
    {
        var store = new Metadata();
        var view = new CameraData(85, -1, -2, 1.75f, 3, 50, true);
        var sun = new LightData(Vector3.UnitX, Vector3.UnitY, 9, 0, 0, ModelLightType.Directional, false);
        var camera = store.Add(AssetKind.Camera, s => AssetFile.Write(s, AssetKind.Camera, view.Write));
        var light = store.Add(AssetKind.Light, s => AssetFile.Write(s, AssetKind.Light, sun.Write));
        var mesh = store.Add(AssetKind.Model, s => s.WriteByte(0));
        var root = new ModelNode(0, -1, Vector3.One, Quaternion.Identity, Vector3.One, true, default, [], camera, light, default);
        var child = root with { Parent = 0, Element = 1, Mesh = mesh, Materials = [Guid.Empty, Guid.Empty] };
        Guid AddModel(ModelNode second) => store.Add(AssetKind.ModelScene, new ModelSceneData(7500, 30, [root, second],
            [new(ModelElementType.Node, "", default), new(ModelElementType.Node, "View", default)], []).Save);
        var id = AddModel(child);
        var invalid = AddModel(child with { Scale = Vector3.Zero });
        var wrong = AddModel(child with { Mesh = camera });
        using var scene = new SceneWorld();
        ModelTemplate template;
        using (var assets = store.Open())
        {
            template = assets.PrepareModel(id);
            Check(store.Reads == 3 && assets.ResidentBytes == 0);
            Reject<ArgumentException>(() => scene.InstantiateModel(assets, invalid));
            Reject<InvalidDataException>(() => scene.InstantiateModel(assets, wrong));
            Check(scene.Nodes.Count == 0 && !scene.Materials.Any() && scene.Settings.MainCamera == null);
        }

        var instance = template.Instantiate(scene);
        var main = scene.Settings.MainCamera;
        Check(main != null && main == instance.Get<Camera>() && main.Orthographic && main.Height == 6 && main.Far > main.Near);
        var node = instance.Children[0];
        Check(node.Get<Camera>() != main && node.Get<DirectionalLight>() is { Intensity: 9 } lamp && lamp.Color == sun.Color);
        Check(node.Children.Length == 2 && node.Children[1].Get<MeshFilter>()!.Submesh == 1);
        Check(scene.Materials.Single() == node.Children[1].Get<MeshRenderer>()!.Material);
        var parent = scene.Create("Top");
        for (int i = 1; i < SceneWorld.MaxDepth - 3; i++) parent = scene.Create("Deep", parent);
        var placed = template.Instantiate(scene, parent);
        Check(placed.Parent == parent && scene.Settings.MainCamera == main && scene.Materials.Count() == 2);
        int count = scene.Nodes.Count;
        Reject<InvalidOperationException>(() => template.Instantiate(scene, placed));
        Check(scene.Nodes.Count == count && scene.Materials.Count() == 2);
        scene.Validate();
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

    private static void FailedPlacement(AssetManager assets, Store store, Guid id)
    {
        using var scene = new SceneWorld();
        var parent = scene.Create("Parent");
        var existing = scene.CreateMesh(Primitive.Cube, parent: parent);
        var material = scene.Materials.Single();
        store.Reads.Clear();
        store.FailMaterial = 2;
        Reject<IOException>(() => scene.InstantiateModel(assets, id, parent));
        store.FailMaterial = 0;
        Check(scene.Nodes.Count == 2 && parent.Children is [var child] && child == existing);
        Check(scene.Materials.Single() == material && scene.Settings.MainCamera == null);
        Check(assets.ResidentBytes == 0 && assets.ResidentCount == 0);
        scene.Validate();

        for (int i = 1; i < SceneWorld.MaxDepth - 1; i++) parent = scene.Create("Deep", parent);
        int before = scene.Nodes.Count;
        Reject<InvalidOperationException>(() => scene.InstantiateModel(assets, id, parent));
        Check(parent.Children.IsEmpty && scene.Nodes.Count == before && scene.Materials.Single() == material);
        scene.Validate();
    }

    public static void Run()
    {
        TemplateDefaults();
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
        long spawnBytes = GC.GetAllocatedBytesForCurrentThread();
        long spawnTime = Stopwatch.GetTimestamp();
        var template = assets.PrepareModel(model.Id);
        for (int i = 0; i < actors; i++)
        {
            int start = scene.Nodes.Count;
            var root = template.Instantiate(scene);
            players[i] = root.Get<AnimationPlayer>()!;
            players[i].PlayOnStart = false;
            bones[i] = scene.Nodes.Skip(start).Single(n => n.Name == "Upper");
            filters[i] = scene.Nodes.Skip(start).Select(n => n.Get<MeshFilter>()).First(f => f != null)!;
            if (i == 7) bones[i].Transform.ModelElement = -1;
        }
        spawnBytes = GC.GetAllocatedBytesForCurrentThread() - spawnBytes;
        Console.WriteLine($"[Spawn] {actors} actors, {Stopwatch.GetElapsedTime(spawnTime).TotalMilliseconds:F2} ms, {spawnBytes} B, " +
            string.Join(", ", store.Reads.Select(r => $"{r.Key} {r.Value}")));
        Check(store.Reads.Count == 2 && store.Reads[AssetKind.ModelScene] == 1 && store.Reads[AssetKind.ModelMaterial] == 2);
        Check(assets.ResidentCount == 0 && assets.ResidentBytes == 0);
        Check(scene.Materials.Count() == actors * 2);
        var m0 = filters[0].Node.Get<MeshRenderer>()!.Material!;
        var m1 = filters[1].Node.Get<MeshRenderer>()!.Material!;
        var previous = m1.Tint;
        m0.Tint = Vector4.One - previous;
        Check(m1.Tint == previous && m0 != m1);
        FailedPlacement(assets, store, model.Id);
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
        var skins = scene.Nodes.Select(n => n.Get<MeshFilter>()?.Skin).OfType<SkinInstance>().ToArray();
        int InputCount()
        {
            int count = 0;
            for (int i = 0; i < skins.Length; i++)
            {
                int j = 0;
                while (j < i && !skins[i].Input.Overlaps(skins[j].Input)) j++;
                if (i == j) count++;
            }
            return count;
        }
        int inputs = InputCount();
        Console.WriteLine($"[Morph] {skins.Length} submeshes, {inputs} input streams, {inputs * first.Input.Length * 32} vertex bytes");
        Check(!first.Palette.Overlaps(second.Palette) && skins.Length == 2 * actors && inputs == 1);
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
        Check(InputCount() == 2 && !first.Input.Overlaps(second.Input) && skins[2].Input.Overlaps(skins[3].Input));
        players[2].Morphs.Values.Single().Override(0.5f);
        host.Tick(0);
        Check(InputCount() == 3 && !skins[2].Input.Overlaps(skins[4].Input) && skins[4].Input.Overlaps(skins[5].Input));
        var independent = skins[4].Input.ToArray();
        players[1].Morphs.Values.Single().Override(0);
        host.Tick(0);
        Check(skins[4].Input.SequenceEqual(independent) && !skins[4].Input.SequenceEqual(skins[2].Input));
        Check(skins[2].Input.SequenceEqual(skins[0].Input));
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
