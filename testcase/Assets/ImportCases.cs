using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using SkiaSharp;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Scenes;
using static Tests;

internal static class ImportCases
{
    public static void ModelBindings()
    {
        using var temp = new TestDirectory();
        var paths = ProjectPaths.Create(Path.Combine(temp.Root, "project"), "Nested models");
        var model = new ProjectBuilder(paths).Import(ModelFixture.Create(Path.Combine(temp.Root, "inputs")));
        using var assets = new AssetManager(paths, 0);
        var data = assets.ReadFields(model.Id, model.Kind, f => ModelSceneData.Load(f));
        var clip = data.Elements.Single(e => e.Type == ModelElementType.AnimationStack).Asset;
        using var world = new SceneWorld();
        var stray = world.Create("Outside");
        stray.Transform.ModelElement = data.Nodes[2].Element;
        var actors = new List<(AnimationPlayer Player, GameObject Target)>();
        GameObject Actor(GameObject? parent)
        {
            var target = world.Create("Animated");
            target.Transform.ModelElement = data.Nodes[2].Element;
            var root = world.Create("Model", parent);
            root.Transform.ModelElement = data.Nodes[0].Element;
            var player = world.Add<AnimationPlayer>(root);
            player.Model = model.Id;
            player.Clip = clip;
            var mount = world.Create("Socket", root);
            mount.Transform.ModelElement = data.Nodes[1].Element;
            // A standalone clip player does not own the model below it.
            world.Add<AnimationPlayer>(mount).PlayOnStart = false;
            world.Reparent(target, mount, false);
            target.Active = false;
            actors.Add((player, target));
            return root;
        }
        for (int i = 0; i < 48; i++) Actor(Actor(null));
        var dormant = Actor(actors[0].Player.Node);
        dormant.Active = false;
        for (int pass = 0; pass < 2; pass++)
        {
            if (pass != 0)
            {
                var branch = stray;
                for (int i = 0; i < 48; i++) branch = world.Create("Branch", branch);
                for (int i = 0; i < 8192; i++) world.Create("Other", branch);
            }
            using (var engine = new Toy3D.Core.EngineHost())
            {
                engine.Add(new SceneSimulation(world, assets));
                long before = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                engine.Start();
                double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                Console.WriteLine($"[Model binding] 96 players in {world.Nodes.Count} nodes, startup {ms:F2} ms, {bytes} B");
                Check(assets.ResidentCount == 1 && !actors[^1].Player.Playing);
                for (int i = 0; i < actors.Count - 1; i++) actors[i].Player.Seek(i / 96.0);
                for (int i = 0; i < actors.Count - 1; i++)
                    Check(Math.Abs(actors[i].Target.Transform.Position.X - (3 + i / 48.0)) < 1e-5);
                Check(actors[^1].Target.Transform.Position.X == 0 && stray.Transform.Position.X == 0);
            }
            Check(assets.ResidentCount == 0);
        }
    }

    public static void RoundTrip()
    {
        using var temp = new TestDirectory();
        string folder = Path.Combine(temp.Root, "inputs");
        var source = ModelFixture.Create(folder);
        var paths = ProjectPaths.Create(Path.Combine(temp.Root, "project"), "Source free");
        var builder = new ProjectBuilder(paths);
        var model = builder.Import(source);
        Check(model.Kind == AssetKind.ModelScene && model.Storage == AssetStorage.Imported);
        using var assets = new AssetManager(paths, 0);
        var scene = assets.ReadFields(model.Id, model.Kind, f => ModelSceneData.Load(f));
        Check(scene.Nodes.Length == 3 && scene.Nodes[1].Mesh == scene.Nodes[2].Mesh);
        var clip = scene.Elements.Single(e => e.Type == ModelElementType.AnimationStack);
        var animation = assets.ReadFields(clip.Asset, AssetKind.Animation, ModelAnimation.Load);
        var track = animation.Tracks.Single(t => t.Type == TrackType.Position && t.Element == scene.Nodes[2].Element);
        Check(track.Keys.Length >= 2 && track.Keys[0].Time == 0 && Math.Abs(track.Keys[^1].Time - 1) < 1e-6);
        Check(track.Keys[0].Value.X == 3 && track.Keys[^1].Value.X == 5);
        var mesh = scene.Nodes[1].Mesh;
        Check(scene.Nodes[1].Materials.Length == 2);
        Check(scene.Nodes[1].Materials.SequenceEqual(scene.Nodes[2].Materials.Reverse()));
        Check(assets.ResidentCount == 0);
        using (var lease = assets.AcquireMesh(mesh))
            Check(lease.Value.Indices.Length == 6 && lease.Value.Parts.Length == 2 && lease.Value.Vertices.Length == 4);
        var doc = assets.ReadFields(mesh, AssetKind.Model, ModelDocument.Load);
        Check(doc.Children.Single(n => n.Name == "VendorArray").Values.Select(v => v.Integer)
            .SequenceEqual(Enumerable.Range(0, 12).Select(n => (long)n)));
        var custom = doc.Children.Single(n => n.Name == "VendorField");
        Check(Encoding.UTF8.GetString(custom.Values[0].Bytes) == "custom payload");
        Check(custom.Values[1].Integer == 9223372036854775000L && custom.Values[2].Number == 0.125);
        var paint = assets.ReadFields(scene.Nodes[1].Materials[0], AssetKind.ModelMaterial, ModelMaterialData.Load);
        Check(paint.Textures.Length == 2);
        var normal = paint.Textures.Single(t => t.Usage == TextureUsage.Normal).Texture;
        var color = paint.Textures.Single(t => t.Usage == TextureUsage.Color).Texture;
        Check(assets.DescribeTexture(normal) is { Format: TextureFormat.BC5, Srgb: false });
        Check(assets.DescribeTexture(color) is { Format: TextureFormat.BC1, Srgb: true });
        Check(assets.Catalog.Entries.Count(a => a.Kind == AssetKind.Texture) == 2);
        var copy = builder.Import(Path.Combine(folder, "paint.png"));
        Check(assets.Catalog[color].Blob == copy.Blob && copy.Id != color);
        Check(Directory.GetFiles(paths.Sources, "*", SearchOption.AllDirectories).All(p => p.EndsWith(".toyimport")));
        Check(builder.Import(source).Revision == model.Revision);
        ModelFixture.Image(folder, "paint.png", SKColors.Green);
        var next = builder.Import(source);
        Check(next.Id == model.Id && next.Revision != model.Revision);
        assets.Reload();
        Check(assets.Catalog[color].Blob != copy.Blob);
        var manifest = File.ReadAllBytes(paths.Manifest);
        string index = ProjectPaths.Resolve(paths.Sources, model.Path + ".toyimport");
        var before = File.ReadAllBytes(index);
        File.WriteAllText(source, ModelFixture.Text.Replace("paint.png", "../outside.png"));
        Reject<InvalidDataException>(() => builder.Import(source));
        File.WriteAllText(source, "invalid file");
        Reject<InvalidDataException>(() => builder.Import(source));
        Check(before.SequenceEqual(File.ReadAllBytes(index)) && manifest.SequenceEqual(File.ReadAllBytes(paths.Manifest)));
        Reject<InvalidDataException>(() => builder.Import(source, "../other.fbx"));
        Reject<OperationCanceledException>(() => builder.Import(source, token: new CancellationToken(true)));

        using (var world = new SceneWorld())
        {
            var node = world.CreateMesh(Primitive.Imported);
            node.Get<MeshFilter>()!.Mesh = mesh;
            node.Get<MeshRenderer>()!.Material!.Texture = color;
            world.Save(Path.Combine(paths.Sources, "saved.toy3d"));
        }
        foreach (var file in Directory.GetFiles(folder)) File.Delete(file);
        File.Delete(paths.Manifest);
        var rebuilt = new ProjectBuilder(new ProjectPaths(paths.Root)).Build();
        Check(rebuilt.Catalog[model.Id].Revision == next.Revision);
        Check(rebuilt.Catalog["saved.toy3d"].Dependencies.ToHashSet().SetEquals([color, mesh]));
        Validate(paths);
        BinaryProperties(builder, folder);
        string linked = ModelFixture.Create(paths.Sources);
        var direct = builder.Build().Catalog["panel.fbx"];
        ModelFixture.Image(paths.Sources, "paint.png", SKColors.Yellow);
        var refreshed = builder.Build().Catalog["panel.fbx"];
        Check(refreshed.Id == direct.Id && refreshed.Revision != direct.Revision);
        File.Delete(linked);
        foreach (var image in Directory.GetFiles(paths.Sources, "*.png")) File.Delete(image);
        Check(builder.Build().Catalog[direct.Id].Revision == refreshed.Revision);
        File.Delete(new ProjectAssetStore(paths).Location(copy));
        Reject<InvalidDataException>(() => builder.Build());
    }

    private static void BinaryProperties(ProjectBuilder builder, string folder)
    {
        string path = Path.Combine(folder, "arrays.fbx");
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.SmallestSize, true))
        using (var data = new BinaryWriter(zlib))
            for (int i = 0; i < 40000; ++i) data.Write(i);
        using (var file = File.Create(path))
        using (var w = new BinaryWriter(file))
        {
            w.Write("Kaydara FBX Binary  \0\u001a\0"u8);
            w.Write(7400);
            Node("Objects", 0, 0);
            Node("VendorCurve", 1, 13 + (int)packed.Length);
            w.Write((byte)'i');
            w.Write(40000);
            w.Write(1);
            w.Write((int)packed.Length);
            w.Write(packed.ToArray());
            Node("LongProperties", 12, 12 * 9);
            for (int i = 0; i < 12; ++i) { w.Write((byte)'L'); w.Write(123456789012345678L + i); }
            Node("Connections", 0, 0);
            w.Write(new byte[25]);

            void Node(string name, int count, int length)
            {
                w.Write(checked((int)file.Position + 13 + name.Length + length));
                w.Write(count);
                w.Write(length);
                w.Write((byte)name.Length);
                w.Write(Encoding.ASCII.GetBytes(name));
            }
        }
        var model = builder.Import(path);
        using var manager = new AssetManager(builder.Paths);
        var doc = model.Dependencies.Single(id => manager.Catalog[id].Kind == AssetKind.Metadata);
        var tree = manager.ReadFields(doc, AssetKind.Metadata, ModelDocument.Load);
        var values = tree.Children.Single(c => c.Name == "VendorCurve").Values.Single();
        Check(values.Type == ModelValueType.Int32Array && values.Bytes.Length == 160000);
        Check(BitConverter.ToInt32(values.Bytes, values.Bytes.Length - 4) == 39999);
        var fields = tree.Children.Single(c => c.Name == "LongProperties").Values;
        Check(fields.Length == 12 && fields[^1].Integer == 123456789012345689L);
    }

    public static void Validate(ProjectPaths paths)
    {
        using var assets = new AssetManager(paths, 0);
        int scenes = 0, tracks = 0, keys = 0, properties = 0, controls = 0, images = 0, documents = 0;
        foreach (var record in assets.Catalog.Entries.Where(e => e.Storage == AssetStorage.Imported))
        {
            try
            {
                assets.ReadFields(record.Id, record.Kind, f =>
                {
                    foreach (var tag in f.Fields) _ = f.Bytes(tag);
                    if (f.Has(ModelDocument.Tag))
                    {
                        documents++;
                        Inspect(ModelDocument.Load(f));
                    }
                    switch (record.Kind)
                    {
                        case AssetKind.ModelScene:
                            var scene = ModelSceneData.Load(f);
                            foreach (var e in scene.Elements) Check(assets.Catalog.TryGet(e.Asset, out _));
                            foreach (var node in scene.Nodes.Where(n => n.Mesh != Guid.Empty))
                            {
                                var slots = assets.ReadFields(node.Mesh, AssetKind.Model, MeshData.LoadMaterialSlots);
                                Check(node.Materials.Length == slots.Length);
                                foreach (var id in node.Materials)
                                    Check(id == Guid.Empty || assets.Catalog[id].Kind == AssetKind.ModelMaterial);
                            }
                            scenes++;
                            break;
                        case AssetKind.Model:
                            var mesh = MeshData.Load(f);
                            Check(MeshData.LoadControlPoints(f).Length == mesh.Vertices.Length);
                            Check(MeshData.LoadMaterialSlots(f).Length == mesh.Parts.Length);
                            break;
                        case AssetKind.ModelMaterial:
                            foreach (var map in ModelMaterialData.Load(f).Textures)
                                Check(assets.Catalog[map.Texture].Kind == AssetKind.Texture && record.Dependencies.Contains(map.Texture));
                            break;
                        case AssetKind.Texture:
                            var image = TextureData.Load(f);
                            Check(image.Format is >= TextureFormat.BC1 and <= TextureFormat.BC7);
                            images++;
                            break;
                        case AssetKind.Animation:
                            foreach (var track in ModelAnimation.Load(f).Tracks)
                            {
                                tracks++;
                                keys += track.Keys.Length;
                                if (track.Type == TrackType.Property) properties++;
                            }
                            break;
                        case AssetKind.Skin: controls += SkinCluster.Load(f).Weights.Length; break;
                        case AssetKind.Morph: Check(MorphTarget.Load(f).Positions.Length > 0); break;
                        case AssetKind.Camera: _ = CameraData.Load(f); break;
                        case AssetKind.Light: _ = LightData.Load(f); break;
                    }
                    return true;
                });
            }
            catch (Exception ex) { throw new InvalidDataException($"Failed reading {record.Path}", ex); }
        }
        Check(scenes > 0 && documents >= scenes && assets.ResidentBytes == 0);
        Console.WriteLine($"[Import] {scenes} scenes, {documents} property trees, {images} textures, {tracks} tracks " +
            $"({properties} properties), {keys} keys, {controls} skin weights");

        void Inspect(ModelDocument node)
        {
            if (node.Reference != Guid.Empty) Check(assets.Catalog.TryGet(node.Reference, out _));
            if (node.Name == "Content") Check(node.Values.Length == 0 || node.Values.All(v => v.Bytes.Length == 0));
            foreach (var child in node.Children) Inspect(child);
        }
    }
}
