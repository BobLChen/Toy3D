using System.Numerics;
using RuntimeProfiling;
using Silk.NET.Vulkan;
using SkiaSharp;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;
using static Tests;

if (args is ["--gallery", var directory])
{
    Measure("Headland · GPU gallery", () => CoastCases.Gallery(directory));
    return;
}

if (args is ["--compare-frames", var expected, var actual])
{
    Measure("Reference frame comparison", () => LoadCases.Compare(expected, actual));
    return;
}

if (args is ["--srp"])
{
    Measure("Scriptable pipeline recording and lifetimes", PipelineCases.Graph);
    Measure("Scriptable camera and GPU post-processing", PipelineCases.Render);
    return;
}

if (args is ["--profile-features", _] or ["--profile-features", _, "--steady"])
{
    Measure("Render feature profiles", () => FeatureProfileCases.Run(args[1], args.Length == 3));
    return;
}

if (args is ["--travel"])
{
    Measure("World streaming under camera motion", LoadCases.Travel);
    return;
}

if (args is ["--load"] or ["--load", _])
{
    string? output = args.Length == 2 ? args[1] : null;
    Measure("Render feature transitions", () => LoadCases.Switches(output));
    Measure("720p TAA steady state", () => LoadCases.Sequence(output, 1280, 720, Reconstruction.TAA));
    Measure("1080p TAAU steady state", () => LoadCases.Sequence(output, 1920, 1080, Reconstruction.TAAU));
    Measure("1080p TAA steady state", () => LoadCases.Sequence(output, 1920, 1080, Reconstruction.TAA));
    return;
}

if (args is ["--scene"] or ["--scene", _])
{
    Measure("Scene rendering controls and migrations", SceneRenderingCases.RoundTrip);
    Measure("Real-time pipeline without sample content", () => SceneRenderingCases.OrdinaryScene(args.Length == 2 ? args[1] : null));
    Measure("Indexed indirect scene meshes", () => SceneRenderingCases.MeshVisibility(args.Length == 2 ? args[1] : null));
    Measure("Minimum Vulkan profile scene meshes", () => SceneRenderingCases.MeshVisibility(null, "triangle"));
    return;
}

if (args is ["--film"] or ["--film", _])
{
    Measure("Color LUT parsing and sampling", FilmCases.Tables);
    Measure("Reconstruction and film readback", () => FilmCases.Gpu(args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--particles"] or ["--particles", _])
{
    Measure("Particle and trail sampling", ParticleCases.Cpu);
    Measure("Particles, fluid and transparency", () => ParticleCases.Gpu(args.Length == 2 ? args[1] : null));
    Measure("Ribbon, intersections and material effects", () => EffectCases.Run(args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--ocean"] or ["--ocean", _])
{
    Measure("Ocean simulation readback", () => OceanCases.Run(args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--atmosphere"] or ["--atmosphere", _])
{
    Measure("Daylight and weather transitions", AtmosphereCases.Clock);
    Measure("Atmosphere readback", () => AtmosphereCases.Gpu(args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--lighting"] or ["--lighting", _])
{
    Measure("Material and light readback", () => LightingCases.Run(args.Length == 2 ? args[1] : null));
    Measure("Minimum Vulkan profile", IndirectCases.Baseline);
    Measure("Indirect light and cascades", () => IndirectCases.Run(args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--terrain"] or ["--terrain", _])
{
    Measure("Partition, streaming and height tiles", TerrainCases.Streaming);
    Measure("Terrain diagnostics", () => TerrainCases.Gpu(args.Length == 2 ? args[1] : null));
    Measure("Vegetation ranges and LOD", VegetationCases.Layout);
    Measure("Impostors, wind and camera precision", () => VegetationCases.Gpu(args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--visibility"] or ["--visibility", _])
{
    Measure("Graph and feature settings", VisibilityCases.Graph);
    Measure("Visibility and depth readback", () => VisibilityCases.Gpu(args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--headland"] or ["--dlss"])
{
    if (args[0] == "--headland") Measure("World streaming", CoastCases.Streaming);
    Measure(args[0], () => CoastCases.Render(args[0] == "--dlss"));
    return;
}

if (args is ["--bathroom", var reference])
{
    Measure("Bathroom · 1024 spp", () => PathTracingCases.Reference(reference));
    return;
}

Measure("Render graph", Graph);
Measure("Graph and feature settings", VisibilityCases.Graph);
Measure("Queue, culling and picking", Queue);
if (args is not ["--cpu"])
{
    Measure("Vulkan 1.4 readback", Gpu);
    Measure("Path tracing", () => PathTracingCases.Run(World()));
}

#if DEBUG
// Native diagnostics can report a spec violation even if every pixel matches the reference.
static void Measure(string name, Action test) => Tests.Measure(name, () =>
{
    int previous = Toy3D.Vulkan.VulkanContext.ValidationErrors;
    test();
    int errors = Toy3D.Vulkan.VulkanContext.ValidationErrors - previous;
    if (errors != 0) throw new InvalidOperationException($"{name} raised {errors} Vulkan validation errors.");
});
#endif

static void Graph()
{
    var graph = new RenderGraph();
    foreach (string name in new[] { "A", "B", "C" }) graph.Temporary(name, "RGBA");
    graph.Add("Last", new ResourceUse("C", ResourceState.TransferSource));
    graph.Add("B", new("A", ResourceState.Sampled), new("B", ResourceState.Color));
    graph.Add("A", new ResourceUse("A", ResourceState.Color));
    graph.Add("C", new("B", ResourceState.Sampled), new("C", ResourceState.Color));
    var plan = graph.Compile();
    Check(plan.Select(p => p.Name).SequenceEqual(["A", "B", "C", "Last"]));
    Check(plan[0].Transitions[0].Slot == plan[2].Transitions[1].Slot);
    Check(plan[1].Transitions[1].Slot != plan[0].Transitions[0].Slot);
    Check(plan[1].Transitions[0] is { From: ResourceState.Color, To: ResourceState.Sampled });
    Reject<ArgumentException>(() => graph.Add("Bad", new ResourceUse("X", ResourceState.Sampled)));
    graph.Add("Bad", new ResourceUse("A", ResourceState.Color));
    Reject<InvalidOperationException>(() => graph.Compile());
    graph = new();
    graph.Import("X");
    graph.Import("Y");
    graph.Add("One", new("X", ResourceState.Color), new("Y", ResourceState.Sampled));
    Reject<InvalidOperationException>(() => graph.Compile());
    graph.Add("Two", new("Y", ResourceState.Color), new("X", ResourceState.Sampled));
    Reject<InvalidOperationException>(() => graph.Compile());
}

static SceneWorld World()
{
    var world = new SceneWorld();
    var camera = world.Add<Camera>(world.Create("Camera"));
    camera.Node.Transform.Position = new(0, 0, 4);
    camera.Orthographic = true;
    camera.Height = 2;
    world.Settings.MainCamera = camera;
    return world;
}

static void Queue()
{
    using var assets = new AssetManager();
    using var frame = new SceneFrame(assets);
    using var world = World();
    var material = world.CreateMaterial("Shared");
    var near = world.CreateMesh(Primitive.Cube, material);
    near.Transform.Position = Vector3.UnitZ;
    for (int i = 0; i < 1000; i++)
    {
        var node = world.CreateMesh(Primitive.Cube, material);
        node.Transform.Position = i % 2 == 0 ? new(4, 0, 0) : new(0, 0, -i * 0.1f);
    }
    frame.Build(world, 1);
    Check(frame.Instances.Length == 501 && frame.Culled == 500 && frame.Triangles == 501 * 12);
    Check(frame.Batches is [{ Count: 501 }]);
    Check(frame.Pick(new(0.5f)) == near.Id && frame.Pick(new(0.01f)) == null);
    near.Get<MeshRenderer>()!.TintOverride = new(0, 1, 0, 1);
    var sphere = world.CreateMesh(Primitive.Sphere, material);
    frame.Build(world, 1);
    Check(frame.Batches.Count == 2 && frame.Instances.Length == 502);
    Check(frame.Pick(new(0.5f)) == near.Id);
    sphere.Active = false;
    near.Get<MeshRenderer>()!.Enabled = false;
    frame.Build(world, 1);
    Check(frame.Instances.Length == 500);
    material.Keywords = ["UNDECLARED"];
    Reject<InvalidDataException>(() => frame.Build(world, 1));
    material.Keywords = [];
    frame.Build(world, 1);
    Check(assets.ResidentCount == 1);
    foreach (var shape in new[] { Primitive.Cube, Primitive.Sphere, Primitive.Plane, Primitive.Triangle })
    {
        var mesh = Primitives.Get(shape);
        Check(mesh.Indices.All(i => i < mesh.Vertices.Length));
        Check(mesh.Vertices.All(v => Math.Abs(v.Normal.LengthSquared() - 1) < 0.0001f));
    }
}

static void Gpu()
{
    using var temp = new TestDirectory();
    var project = ProjectPaths.Create(temp.Root, "GPU");
    string path = Path.Combine(project.Sources, "map.png");
    Fill(SKColors.Red);
    var builder = new ProjectBuilder(project);
    var image = builder.Build().Catalog["map.png"];
    using var assets = new AssetManager(project, 0);
    using var frame = new SceneFrame(assets);
    using var world = World();
    var material = world.CreateMaterial("Test");
    material.Keywords = ["UNLIT"];
    var near = world.CreateMesh(Primitive.Cube, material);
    near.Transform.Position = Vector3.UnitZ;
    var renderer = near.Get<MeshRenderer>()!;
    renderer.TintOverride = new(1, 0, 0, 1);
    var far = world.CreateMesh(Primitive.Cube, material);
    far.Get<MeshRenderer>()!.TintOverride = new(0, 0, 1, 1);
    using var device = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
    Console.WriteLine($"[GPU] {device.DeviceName}");
    using var target = new FloatRenderTarget(device, 128, 128);
    frame.Build(world, 1);
    device.PrewarmAsync(frame, Format.R32G32B32A32Sfloat).GetAwaiter().GetResult();
    var pixels = target.DrawScene(frame);
    Check(Vector4.Distance(pixels[64 * 128 + 64], new(1, 0, 0, 1)) < 0.001f);
    Check(Vector4.Distance(pixels[0], world.Settings.Background) < 0.001f);
    Check(device.Statistics is { DrawCalls: 1, Instances: 2, Textures: 1, Triangles: 24, ImageBytes: > 0, BufferCapacity: > 0 });
    near.Active = false;
    Check(Center().Z > 0.99f);
    near.Active = true;
    renderer.TintOverride = null;
    material.Texture = image.Id;
    Check(Center().X > 0.99f);
    material.Keywords = ["BGR", "UNLIT"];
    Check(Center().Z > 0.99f);
    material.Keywords = ["GRAYSCALE", "UNLIT"];
    Check(Math.Abs(Center().X - 0.2126f) < 0.001f);
    Fill(SKColors.Lime);
    builder.Build();
    assets.Reload();
    material.Keywords = ["UNLIT"];
    Check(Center().Y > 0.99f);
    if (device.SupportsPathTracing)
    {
        var settings = world.Settings;
        settings.PathTracing = true;
        settings.TraceView = TraceView.Normals;
        Fill(new SKColor(255, 188, 255));
        builder.Build();
        assets.Reload();
        material.NormalMap = image.Id;
        var normal = Center();
        Check(normal.X > 0.82f && normal.Z is > 0.8f and < 0.9f);
        material.NormalMap = Guid.Empty;
        Check(Center().Z > 0.99f && device.TraceSamples == 1);
        settings.PathTracing = false;
        settings.TraceView = TraceView.Beauty;
        Fill(SKColors.Lime);
        builder.Build();
        assets.Reload();
    }
    foreach (var strategy in new[] { BufferAlgorithms.FirstFit, BufferAlgorithms.Linear, BufferAlgorithms.Buddy, BufferAlgorithms.Tlsf })
    {
        device.SwitchStrategy(strategy);
        for (int i = 0; i < 16; i++)
        {
            renderer.TextureOverride = (i % 2) == 0 ? Guid.Empty : null;
            var pixel = Center();
            Check(pixel.Y > 0.99f && Math.Abs(pixel.X - (1 - i % 2)) < 0.001f);
        }
    }
    using var demo = SceneWorld.Demo();
    for (int i = 0; i < 6; i++)
    {
        foreach (var mat in demo.Materials) mat.Keywords = frame.Batches[0].Shader.Interface.Definition.Variant(i).EnabledKeywords;
        frame.Build(demo, 1);
        pixels = target.DrawScene(frame);
        int covered = 0;
        foreach (var pixel in pixels) if (Vector4.Distance(pixel, demo.Settings.Background) > 0.01f) covered++;
        Check(covered > 128 * 24 && covered < 128 * 128);
    }
    Check(device.Statistics.Pipelines == 6);
    Console.WriteLine($"[GPU] {device.Statistics}");
    // Import two identical primitives with different source materials. Selecting just the second
    // must honor its nonzero base index as well as its material.
    var positions = new float[] { -1, -1, 0, 1, -1, 0, 0, 1, 0 };
    string binary = Convert.ToBase64String(System.Runtime.InteropServices.MemoryMarshal.AsBytes(positions.AsSpan()));
    File.WriteAllText(Path.Combine(project.Sources, "parts.gltf"), """
        {
          "asset":{"version":"2.0"},
          "buffers":[{"uri":"data:application/octet-stream;base64,PAYLOAD","byteLength":36}],
          "bufferViews":[{"buffer":0,"byteLength":36}],
          "accessors":[{"bufferView":0,"type":"VEC3","count":3,"componentType":5126}],
          "meshes":[{"primitives":[{"attributes":{"POSITION":0},"material":0},{"attributes":{"POSITION":0},"material":1}]}],
          "materials":[
            {"pbrMetallicRoughness":{"baseColorTexture":{"index":0}}},
            {"pbrMetallicRoughness":{"baseColorFactor":[1,0,0,1]}}],
          "textures":[{"source":0}],"images":[{"uri":"map.png"}]
        }
        """.Replace("PAYLOAD", binary));
    for (int i = 0; i < 24; i++)
        File.Copy(path, Path.Combine(project.Sources, $"stream-{i}.png"));
    var model = builder.Build().Catalog["parts.gltf"];
    assets.Reload();
    near.Active = far.Active = false;
    material.Texture = Guid.Empty;
    var imported = world.CreateMesh(Primitive.Imported, material);
    var filter = imported.Get<MeshFilter>()!;
    filter.Mesh = model.Id;
    filter.Submesh = 0;
    Check(Center().Y > 0.99f && device.Statistics.Triangles == 1);
    filter.Submesh = 1;
    Check(Center().X > 0.99f && device.Statistics.Triangles == 1);
    filter.Submesh = -1;
    Center();
    Check(device.Statistics is { DrawCalls: 2, Triangles: 2 });
    Check(frame.Pick(new(0.5f)) == imported.Id);
    MeshStreamingCases.Run(world, imported, frame, assets, device, target);

    foreach (var node in world.Nodes) node.Active = false;
    Check(Vector4.Distance(Center(), world.Settings.Background) < 0.001f);
    Check(device.Statistics is { DrawCalls: 0, Textures: 0 } && assets.ResidentCount == 0);

    Vector4 Center()
    {
        frame.Build(world, 1);
        return target.DrawScene(frame)[64 * 128 + 64];
    }

    void Fill(SKColor color)
    {
        using var bmp = new SKBitmap(7, 5);
        bmp.Erase(color);
        using var encoded = bmp.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, encoded.ToArray());
    }
}
