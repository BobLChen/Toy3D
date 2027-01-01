using System.Numerics;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Scenes;
using static Tests;

internal static class ShaderGraphCases
{
    public static void Template()
    {
        var graph = new ShaderGraph(1, ShaderGraph.Iridescent());
        var source = graph.Save();
        Check(ShaderGraph.Read(source).Nodes.SequenceEqual(graph.Nodes));
        string expanded = graph.Source();
        Check(!expanded.Contains("#include") && !expanded.Contains("// Evaluate surface graph here."));
        Check(ShaderGraph.Read(source).Source() == expanded);
        Reject<InvalidDataException>(() => ShaderGraph.Read("{"u8));
        Reject<InvalidDataException>(() => ShaderGraph.Read(new byte[128 * 1024 + 1]));
        Reject<InvalidDataException>(() => (graph with { Version = 2 }).Validate());
        Reject<InvalidDataException>(() => (graph with { Nodes = null! }).Validate());
        static void Bad(params SurfaceNode[] nodes) => Reject<InvalidDataException>(() => new ShaderGraph(1, nodes).Source());
        Bad(new SurfaceNode(0, SurfaceOp.Constant, 0, 0));
        Bad(new SurfaceNode(1, (SurfaceOp)666, 0, 0));
        Bad(new SurfaceNode(1, SurfaceOp.Constant, 0, 0, Value: new(float.NaN)));
        Bad(new SurfaceNode(1, SurfaceOp.Constant, float.PositiveInfinity, 0));
        Bad(new SurfaceNode(1, SurfaceOp.Sine, 0, 0, 1));
        Bad(new(1, SurfaceOp.Add, 0, 0, 2), new(2, SurfaceOp.Sine, 0, 0, 1));
        Bad(new(1, SurfaceOp.Tint, 0, 0), new(1, SurfaceOp.BaseColor, 0, 0, 1));
        Bad(new(1, SurfaceOp.BaseColor, 0, 0), new(2, SurfaceOp.BaseColor, 0, 0, 1));
        Bad(new(1, SurfaceOp.BaseColor, 0, 0), new(2, SurfaceOp.Emission, 0, 0, 1));
        Bad(new(1, SurfaceOp.UV, 0, 0), new(2, SurfaceOp.SampleTexture, 0, 0, 0, 1));
        Bad(new SurfaceNode(1, SurfaceOp.BaseColor, 0, 0, 66));
        Bad(Enumerable.Range(1, 65).Select(i => new SurfaceNode(i, SurfaceOp.Time, 0, 0)).ToArray());
        var unused = graph with { Nodes = [.. graph.Nodes, new(64, SurfaceOp.Cosine, 0, 0, 1)] };
        Check(unused.Source() == expanded);
    }

    public static void Run()
    {
        using var temp = new TestDirectory();
        var project = ProjectPaths.Create(temp.Root, "Surface");
        var file = ProjectPaths.Resolve(project.Sources, "Metal.shadergraph");
        var source = new ShaderGraph(1, ShaderGraph.Iridescent()).Save();

        // Exercise the GLSL compiler on every operation in a single connected graph.
        var nodes = new List<SurfaceNode>();
        int last = 0;
        int Add(SurfaceOp op, int a = 0, int b = 0)
        {
            var n = new SurfaceNode(nodes.Count + 1, op, 0, 0, Value: new(0.35f));
            for (int port = 0; port < n.Ports; port++) n = n.Connect(port, port == 0 ? a : port == 1 ? b : 1);
            nodes.Add(n);
            return n.Id;
        }
        foreach (var op in Enum.GetValues<SurfaceOp>())
        {
            if (op >= SurfaceOp.BaseColor) Add(op, last);
            else if (op < SurfaceOp.SampleTexture && last > 0) last = Add(SurfaceOp.Add, last, Add(op));
            else last = Add(op, last, 1);
        }
        var all = new ShaderGraph(1, nodes.ToArray());
        File.WriteAllBytes(file, all.Save());
        var builder = new ProjectBuilder(project);
        var first = builder.Build().Catalog["Metal.shadergraph"];
        Check(first.Kind == AssetKind.Shader && builder.Build().Built == 0);
        Reject<IOException>(() => builder.Move(first.Path, "Metal.shader"));
        File.WriteAllText(file, "{}");
        Reject<InvalidDataException>(() => builder.Build());
        Check(AssetCatalog.Open(project)[first.Id].Revision == first.Revision);
        Check(!Directory.EnumerateDirectories(project.Library, ".shader-*").Any());
        File.WriteAllBytes(file, source);
        var updated = builder.Build().Catalog[first.Id];
        Check(updated.Revision != first.Revision);
        using (var scene = SceneWorld.Demo())
        {
            var material = scene.Materials.First();
            material.Shader = first.Id;
            material.Keywords = [];
            scene.Save(ProjectPaths.Resolve(project.Sources, "Start.toy3d"));
        }
        project.Configure(project.Settings with { StartupScene = "Start.toy3d" });
        string game = Path.Combine(temp.Root, "Game");
        string stem = ProjectPaths.Resolve(project.Library, updated.Blob + "/program");
        foreach (string suffix in new[] { ".vert.spv", ".frag.spv", ".variants" })
        {
            string module = stem + suffix;
            byte[] original = File.ReadAllBytes(module);
            var damaged = original.ToArray();
            damaged[^1] ^= 1;
            File.WriteAllBytes(module, damaged);
            try
            {
                Reject<InvalidDataException>(() => builder.Cook(game), suffix);
                Check(!Directory.Exists(game));
            }
            finally { File.WriteAllBytes(module, original); }
        }
        builder.Cook(game);
        using var assets = new AssetManager(new ProjectPaths(game), 0);
        Check(!Directory.Exists(Path.Combine(game, "Assets")) && assets.ResidentCount == 0);
        Check(!Directory.EnumerateFiles(game, "*.shadergraph", SearchOption.AllDirectories).Any());
        var hashes = new HashSet<string>();
        foreach (var (pass, outputs) in new[] { ("", 1), ("DEFERRED", 3), ("FORWARD", 3), ("TRANSPARENT", 2), ("SHADOW", 0) })
        {
            using var shader = assets.Shader(first.Id, pass == "" ? [] : [pass]);
            var data = shader.Value.Interface;
            Check(data.Definition.VariantCount == 5 && data.Fragment.Outputs.Length == outputs && assets.ResidentCount == 1);
            hashes.Add(data.Vertex.CodeHash);
            shader.Value.ReadVertex(new uint[shader.Value.VertexBytes / 4]);
            shader.Value.ReadFragment(new uint[shader.Value.FragmentBytes / 4]);
        }
        Check(hashes.Count < 5 && assets.ResidentCount == 0);
        Console.WriteLine($"[Surface] {Enum.GetValues<SurfaceOp>().Length} operations, 5 paths, {hashes.Count} distinct vertex stages");
        Reject<InvalidDataException>(() => assets.Shader(first.Id, ["DEFERRED", "SHADOW"]));
    }
}
