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

if (args is ["--trace-edits"] or ["--trace-edits", _])
{
    Measure("Path tracing material edits", () => PathTracingCases.Edits(World(), args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--path"] or ["--path", _])
{
    Measure("Path tracing", () => PathTracingCases.Run(World(), args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--pipelines"])
{
    Measure("Vulkan 1.4 readback", Gpu);
    return;
}

if (args is [] or ["--cpu"] or ["--controls"])
{
    Measure("Player device events, focus and hotplug", PlayerInputCases.Run);
    Measure("Local overrides, defaults, map upgrades and invalid profiles", ControlProfileCases.Run);
    if (args is ["--controls"]) return;
}

if (args is ["--surface"] or ["--surface", _])
{
    Measure("Vulkan surface graph paths, animation and live rebuild", () => SurfaceCases.Run(args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--map"] or ["--map", _])
{
    Measure("Baked material graph and Vulkan readback", () => Map(args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--split"] or ["--split", _])
{
    Measure("Split cameras and viewport picking", () => SplitCases.Views(args.Length == 2 ? args[1] : null));
    Measure("Two local players and a shared HUD", () => SplitCases.Relay(args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--cells"] or ["--cells", _])
{
    Measure("Streaming cell appearance and eviction", () => SceneRenderingCases.Cells(args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--relay"] or ["--relay", _])
{
    Measure("PC project from cooked assets", () => SceneRenderingCases.Relay(args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--entities"] or ["--entities", _])
{
    Measure("Chunk jobs, entity picking and instanced Vulkan draws", () => EntityRenderingCases.Run(args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--prism"] or ["--prism", _])
{
    Measure("Solid mesh collision, interiors and rebuilt fragments", () => SceneRenderingCases.Prism(args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--pennant"] or ["--pennant", _])
{
    Measure("Imported cloth, UV seams and topology changes", () => SceneRenderingCases.Pennant(args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--physics"] or ["--physics", _])
{
    Measure("PhysX impact and Vulkan transform sync", () => SceneRenderingCases.Physics(args.Length == 2 ? args[1] : null));
    Measure("Wind cloth and fractured panel rendered in Vulkan", () => SceneRenderingCases.Fabric(args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--ui-atlas"])
{
    Measure("Long-lived font atlas", FontCacheCases.Stream);
    Measure("Shared glyph page eviction", FontCacheCases.Reuse);
    return;
}

if (args is ["--ui-fonts"])
{
    Measure("Glyph coverage, atlas pages and reuse", UiGpuCases.Glyphs);
    return;
}

if (args is ["--ui-input"])
{
    Measure("UI widgets and input", UiCases.Widgets);
    return;
}

if (args is ["--ui"] or ["--ui", _])
{
    Measure("UI widgets and input", UiCases.Widgets);
    Measure("Indexed geometry, fonts and hit masks", UiGpuCases.Geometry);
    Measure("Vulkan UI batches, clipping and coverage", () => UiGpuCases.Pixels(args.Length == 2 ? args[1] : null));
    Measure("Player rendering controls", UiCases.Controls);
    Measure("Screen and world canvases", () => UiCases.Render(args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--skin-batch"] or ["--skin"] or ["--skin", _])
{
    Measure("Shared rig data and independent actor poses", SkinBatchCases.Run);
    if (args is ["--skin-batch"]) return;
    Measure("Vulkan skinning and CPU reference", () => SkinningCases.Run(args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--imports"] or ["--imports", _])
{
    Measure("Imported FBX and BC1-BC7 readback", () => Imported(args.Length == 2 ? args[1] : null));
    Measure("Vulkan skinning and CPU reference", () => SkinningCases.Run(args.Length == 2 ? args[1] : null));
    return;
}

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

if (args is ["--mesh-order"] or ["--mesh-order", _])
{
    Measure("Indirect mesh order on depth ties", () => SceneRenderingCases.MeshOrder(args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--scene"] or ["--scene", _])
{
    Measure("Scene rendering controls and migrations", SceneRenderingCases.RoundTrip);
    Measure("Real-time pipeline without sample content", () => SceneRenderingCases.OrdinaryScene(args.Length == 2 ? args[1] : null));
    Measure("Indirect mesh order on depth ties", () => SceneRenderingCases.MeshOrder(args.Length == 2 ? args[1] : null));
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

if (args is ["--emitter"] or ["--emitter", _])
{
    Measure("Particle graph mesh instances", () => EmitterCases.Run(args.Length == 2 ? args[1] : null));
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

if (args is ["--cuts"] or ["--cuts", _])
{
    Measure("Timeline cameras and history reset", () => SceneRenderingCases.CameraCuts(args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--lamps"] or ["--lamps", _])
{
    Measure("Point and spot shadow visibility", () => LampCases.Run(args.Length == 2 ? args[1] : null));
    Measure("Local shadows without hardware ray queries", () => LampCases.Run(null, "triangle"));
    return;
}

if (args is ["--lighting"] or ["--lighting", _])
{
    Measure("Material and light readback", () => LightingCases.Run(args.Length == 2 ? args[1] : null));
    Measure("Minimum Vulkan profile", IndirectCases.Baseline);
    Measure("Indirect light and cascades", () => IndirectCases.Run(args.Length == 2 ? args[1] : null));
    return;
}

if (args is ["--terrain-cpu"] or ["--terrain"] or ["--terrain", _])
{
    Measure("R32 height tile validation", TerrainTileCases.Run);
    Measure("Partition, streaming and height tiles", TerrainCases.Streaming);
    if (args is ["--terrain-cpu"]) return;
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

if (args is [] or ["--cpu"] or ["--graph"])
    Measure("Render graph access ordering and transient slots", GraphCases.Run);
if (args is ["--graph"]) return;

if (args is [] or ["--cpu"] or ["--extraction"])
    Measure("Scene extraction, edits and component order", ExtractionCases.Run);
if (args is ["--extraction"]) return;

if (args is [] or ["--cpu"] or ["--batches"])
    Measure("Batch order, instance bounds and shadow metadata", BatchCases.Run);
if (args is ["--batches"]) return;

if (args is [] or ["--cpu"] or ["--trace-geometry"])
    Measure("Path tracing multipart mesh streams", PathTracingCases.Geometry);
if (args is ["--trace-geometry"]) return;

if (args is [] or ["--cpu"] or ["--picking"])
    Measure("Dense mesh picking and spatial index lifetime", PickingCases.Run);
if (args is ["--picking"]) return;

Measure("Render graph", Graph);
Measure("Graph and feature settings", VisibilityCases.Graph);
Measure("Queue, culling and picking", Queue);
if (args is not ["--cpu"])
{
    Measure("Vulkan 1.4 readback", Gpu);
    Measure("Imported FBX and BC1-BC7 readback", () => Imported(null));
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
    foreach (var shape in new[] { Primitive.Cube, Primitive.Sphere, Primitive.Plane, Primitive.Quad, Primitive.Triangle })
    {
        var mesh = Primitives.Get(shape);
        Check(mesh.Indices.All(i => i < mesh.Vertices.Length));
        Check(mesh.Vertices.All(v => Math.Abs(v.Normal.LengthSquared() - 1) < 0.0001f));
    }
}

static void Map(string? directory)
{
    using var temp = new TestDirectory();
    var project = ProjectPaths.Create(temp.Root, "Material graph");
    var graph = TextureGraph.Stripes();
    int size = graph.Size;
    var file = ProjectPaths.Resolve(project.Sources, "Plate.texgraph");
    File.WriteAllBytes(file, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(graph, ProjectPaths.Json));
    var builder = new ProjectBuilder(project);
    var map = builder.Build().Catalog["Plate.texgraph"];
    using var assets = new AssetManager(project, 0);
    using var frame = new SceneFrame(assets);
    using var world = World();
    var plate = world.CreateMaterial("Plate");
    plate.Texture = map.Id;
    plate.Keywords = ["UNLIT"];
    var quad = world.CreateMesh(Primitive.Quad, plate);
    quad.Transform.Scale = new(2, 2, 1);
    using var gpu = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
    using var target = new FloatRenderTarget(gpu, size, size);
    var preview = graph.Render(file, size);
    frame.Build(world, 1);
    var pixels = target.DrawScene(frame).ToArray();
    Check(pixels.Length * 4 == preview.Length && pixels.All(p => p.W == 1));
    Check(frame.Batches.Count == 1 && frame.Batches[0].Texture.Format == TextureFormat.BC1);
    if (directory != null) VisibilityCases.Save(directory, "Plate", pixels, size, size);
    int amber = 0, agreement = 0;
    double error = 0;
    for (int i = 0; i < pixels.Length; ++i)
    {
        var pixel = pixels[i];
        if (pixel.X > pixel.Z) ++amber;
        if ((pixel.X > pixel.Z) == (preview[4 * i] > preview[4 * i + 2])) ++agreement;
        error += Math.Abs(ToByte(pixel.X) - preview[4 * i]) + Math.Abs(ToByte(pixel.Y) - preview[4 * i + 1]) +
            Math.Abs(ToByte(pixel.Z) - preview[4 * i + 2]);
    }
    double mean = error / (pixels.Length * 3);
    Console.WriteLine($"[Map] {gpu.DeviceName}, coverage {(double)amber / pixels.Length:P2}, " +
        $"agreement {(double)agreement / pixels.Length:P2}, mean RGB error {mean:F2}/255");
    Check(amber > pixels.Length * 0.28 && amber < pixels.Length * 0.36);
    Check(agreement > pixels.Length * 0.98 && mean < 10);
    File.WriteAllBytes(file, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(graph with { Output = 2 }, ProjectPaths.Json));
    var updated = builder.Build().Catalog[map.Id];
    Check(updated.Revision != map.Revision);
    assets.Reload();
    frame.Build(world, 1);
    var changed = target.DrawScene(frame).ToArray();
    Check(changed.All(c => c.X > 0.95f && c.Z < 0.14f));
    frame.Dispose();
    Check(assets.ResidentCount == 0);
    static float ToByte(float x) => 255 * (x <= 0.0031308f ? x * 12.92f : 1.055f * MathF.Pow(x, 1 / 2.4f) - 0.055f);
}

static void OffscreenTargets(SceneRenderer device, SceneFrame frame)
{
    const int count = 24, width = 192, height = 128;
    var targets = new FloatRenderTarget[count];
    var baseline = device.GetAllocatorUsage();
    try
    {
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < count; i++) targets[i] = new(device, width, height);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        var images = device.GetAllocatorUsage();
        Console.WriteLine($"[Offscreen] {count} targets, {bytes} B managed, {images.AllocationCount - baseline.AllocationCount} VMA allocations, " +
            $"{images.BlockCount - baseline.BlockCount} new blocks, {images.AllocationBytes - baseline.AllocationBytes} B");
        Check(bytes < count * width * height * 16);
        Check(images.AllocationCount == baseline.AllocationCount + count);
        Check(images.BlockCount < baseline.BlockCount + count);
    }
    finally
    {
        foreach (var target in targets) target?.Dispose();
    }
    var released = device.GetAllocatorUsage();
    Check(released.AllocationCount == baseline.AllocationCount && released.AllocationBytes == baseline.AllocationBytes);
    targets[0].Dispose();
    Reject<ObjectDisposedException>(() => targets[0].DrawScene(frame));
    Reject<ObjectDisposedException>(() => targets[0].RenderScene(frame));
    Reject<ArgumentOutOfRangeException>(() => new FloatRenderTarget(device, int.MaxValue, 1));
    using var preview = new FloatRenderTarget(device, width, height);
    preview.RenderScene(frame);
    preview.RenderScene(frame);
    var drawn = device.GetAllocatorUsage();
    var first = preview.DrawScene(frame).ToArray();
    var copied = device.GetAllocatorUsage();
    Check(copied.AllocationCount == drawn.AllocationCount + 1 && first.Length == width * height);
    Check(first[height / 2 * width + width / 2].X > .99f);
    Check(preview.DrawScene(frame).SequenceEqual(first));
    Check(device.GetAllocatorUsage().AllocationCount == copied.AllocationCount);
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
    BatchCases.Pipelines(device, frame);
    OffscreenTargets(device, frame);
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
    material.Keywords[0] = "GRAYSCALE";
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

static void Imported(string? output)
{
    using var temp = new TestDirectory();
    string folder = Path.Combine(temp.Root, "source");
    string file = ModelFixture.Create(folder);
    var project = ProjectPaths.Create(Path.Combine(temp.Root, "project"), "Imported");
    var builder = new ProjectBuilder(project);
    var root = builder.Import(file);
    var rig = builder.Import(ModelFixture.Rig(folder));
    var textures = new Dictionary<TextureFormat, Guid>();
    foreach (var format in new[] { TextureFormat.BC1, TextureFormat.BC2, TextureFormat.BC3, TextureFormat.BC4,
        TextureFormat.BC5, TextureFormat.BC6H, TextureFormat.BC7 })
    {
        if (format == TextureFormat.BC6H)
        {
            string hdr = Path.Combine(folder, "sun.hdr");
            using (var stream = File.Create(hdr))
            {
                stream.Write("#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y 2 +X 2\n"u8);
                for (int i = 0; i < 4; i++) stream.Write([128, 64, 32, 130]);
            }
            textures[format] = builder.Import(hdr).Id;
        }
        else textures[format] = builder.Import(Path.Combine(folder, "paint.png"), $"{format}.png",
            new ImportSettings(Guid.NewGuid(), Format: format)).Id;
    }
    foreach (string source in Directory.GetFiles(folder)) File.Delete(source);
    File.Delete(project.Manifest);
    builder.Build();
    using var assets = new AssetManager(project, 0);
    string sceneFile = Path.Combine(project.Sources, "test.toy3d");
    using (var original = World())
    {
        original.InstantiateModel(assets, root.Id);
        Check(assets.ResidentBytes == 0);
        Check(original.Nodes.Count(n => n.Get<MeshFilter>() != null) == 4);
        foreach (var n in original.Nodes)
            if (n.Get<MeshRenderer>()?.Material is { } material) material.Keywords = ["UNLIT"];
        original.Save(sceneFile);
    }
    builder.Build();
    assets.Reload();
    using var scene = SceneWorld.Load(sceneFile);
    using var frame = new SceneFrame(assets);
    using var device = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
    Console.WriteLine($"[GPU] {device.DeviceName}");
    using var target = new FloatRenderTarget(device, 256, 256);
    frame.Build(scene, 1);
    var image = target.DrawScene(frame).ToArray();
    if (output != null) VisibilityCases.Save(output, "FBX", image, 256, 256);
    Check(device.Statistics is { Triangles: 2, DrawCalls: 2 });
    int red = image.Count(v => v.X > 0.98f && v.Y < 0.02f && v.Z < 0.02f);
    int blue = image.Count(v => v.Z > 0.98f && v.Y < 0.02f && v.X < 0.02f);
    Console.WriteLine($"[Import] {red} red pixels · {blue} blue pixels");
    Check(red > 19000 && blue > 19000);
    using (var engine = new Toy3D.Core.EngineHost())
    {
        var animator = scene.Nodes.Select(n => n.Get<AnimationPlayer>()).OfType<AnimationPlayer>().Single();
        engine.Add(new SceneSimulation(scene, assets));
        engine.Start();
        var doc = assets.ReadFields(root.Id, AssetKind.ModelScene, f => ModelSceneData.Load(f));
        var animated = scene.Nodes.Single(n => n.Transform.ModelElement == doc.Nodes[2].Element);
        Check(Math.Abs(animated.Transform.Position.X - 3) < 1e-4);
        engine.Tick(0.25);
        animator.Seek(0.5);
        Check(Math.Abs(animated.Transform.Position.X - 4) < 0.001);
        animator.Pause(true);
        engine.Tick(0.1);
        Check(animator.Time == 0.5);
        animator.Seek(1);
        Check(Math.Abs(animated.Transform.Position.X - 5) < 0.001);
        frame.Build(scene, 1);
        target.DrawScene(frame);
    }
    using (var model = World())
    using (var player = new Toy3D.Core.EngineHost())
    {
        var instance = model.InstantiateModel(assets, rig.Id);
        foreach (var n in model.Nodes)
            if (n.Get<MeshRenderer>()?.Material is { } material) material.Keywords = ["UNLIT"];
        var animation = instance.Get<AnimationPlayer>()!;
        player.Add(new SceneSimulation(model, assets));
        player.Start();
        var channel = animation.Morphs.Values.Single();
        var filters = model.Nodes.Select(n => n.Get<MeshFilter>()).OfType<MeshFilter>().ToArray();
        Check(filters.Length == 2 && filters.All(f => f.Deformed != null));
        using var original = assets.AcquireMesh(filters[0].Mesh);
        int DrawRig(double time, float upperOffset, float lowerOffset, string name)
        {
            animation.Seek(time);
            foreach (var filter in filters)
            {
                var rest = original.Value.Vertices;
                var pose = filter.Deformed!.Vertices;
                for (int v = 0; v < rest.Length; v++)
                {
                    var offset = rest[v].Position.Y > 0 ? Vector3.UnitX * upperOffset : Vector3.UnitY * lowerOffset;
                    Check(Vector3.Distance(pose[v].Position, rest[v].Position + offset) < 0.0001f,
                        $"Rig {name} vertex {v}: {pose[v].Position} vs {rest[v].Position + offset}");
                    Check(rest[v].UV == pose[v].UV && float.IsFinite(pose[v].Normal.LengthSquared()));
                }
            }
            frame.Build(model, 1);
            var rendered = target.DrawScene(frame).ToArray();
            if (output != null) VisibilityCases.Save(output, name, rendered, 256, 256);
            return rendered.Count(p => (p.X > 0.98f || p.Z > 0.98f) && p.Y < 0.02f);
        }
        int start = DrawRig(0, 0, 0, "bind");
        int half = DrawRig(0.5, 0.25f, 0.1f, "middle");
        int end = DrawRig(1, 0.5f, 0.4f, "pose");
        Console.WriteLine($"[Import] FBX deformation area {start} / {half} / {end}");
        Check(start > half + 1000 && half > end + 4000);
        channel.Override(0.75f);
        int manual = DrawRig(0, 0, 0.25f, "manual");
        Check(manual < half && manual > end);
        channel.Reset();
        Check(DrawRig(0, 0, 0, "reset") == start);
        var from = AnimationRetargeter.ReadRig(assets, root.Id);
        var to = AnimationRetargeter.ReadRig(assets, rig.Id);
        int src = from.Nodes.Single(n => from.Elements[n.Element].Name == "Other").Element;
        int dst = to.Nodes.Single(n => to.Elements[n.Element].Name == "Upper").Element;
        using var take = assets.AcquireAnimation(from.Elements.Single(e => e.Type == ModelElementType.AnimationStack).Asset);
        var baked = AnimationRetargeter.Bake(from, to, take.Value, new Dictionary<int, int> { [src] = dst }, src, 0.25f);
        AnimationRetargeter.Save(project, baked, "Motion.anim");
        builder.Build();
        assets.Reload();
        animation.Play(assets.Catalog["Motion.anim"].Id);
        Check(DrawRig(0, 0, 0, "retarget-rest") == start);
        DrawRig(0.5, 0.25f, 0, "retarget-half");
        int transferred = DrawRig(1, 0.5f, 0, "retarget");
        Console.WriteLine($"[Import] Retarget {src} -> {dst} · {transferred} pixels");
        Check(transferred > end && transferred < start);
        var idle = animation.ActiveClip;
        var rigTake = to.Elements.Single(e => e.Type == ModelElementType.AnimationStack).Asset;
        animation.BlendClips = [idle, rigTake];
        animation.Thresholds = [0, 1];
        animation.MotionMatching = true;
        animation.PlayBlend();
        animation.Pause(true);
        animation.Seek(0.5);
        animation.SetParameter(1);
        Check(animation.ActiveClip == rigTake && Math.Abs(animation.Time - 0.5) <= 1.0 / 30);
        Check(animation.MotionClipIndex == 1 && animation.IndexedPoses > 0 && animation.MotionScores(1).Length > 0);
        frame.Build(model, 1);
        var matched = target.DrawScene(frame).ToArray();
        int area = matched.Count(p => (p.X > 0.98f || p.Z > 0.98f) && p.Y < 0.02f);
        Console.WriteLine($"[Import] Motion matching · {animation.IndexedPoses} poses · {animation.Time:F3} s · area {area}");
        Check(Math.Abs(area - half) < 1200);
        if (output != null) VisibilityCases.Save(output, "motion", matched, 256, 256);
        player.Dispose();
        Check(filters.All(f => f.Deformed == null) && animation.Morphs.Count == 0);
    }
    int sample = Array.FindIndex(image, v => v.X > 0.98f && v.Y < 0.02f);
    var paint = scene.Nodes.Select(n => n.Get<MeshRenderer>()?.Material).First(m => m != null && m.Texture != Guid.Empty)!;
    Check(assets.DescribeTexture(paint.NormalMap).Format == TextureFormat.BC5);
    foreach (var (format, id) in textures)
    {
        Check(assets.DescribeTexture(id).Format == format);
        paint.Texture = id;
        frame.Build(scene, 1);
        var v = target.DrawScene(frame)[sample];
        Vector3 expected = format switch
        {
            TextureFormat.BC6H => new(2, 1, 0.5f),
            TextureFormat.BC4 => Vector3.One,
            _ => Vector3.UnitX,
        };
        using var lease = assets.AcquireTexture(id);
        var cpu = BlockCompression.Expand(lease.Value);
        Vector3 decoded = format == TextureFormat.BC6H
            ? new((float)BitConverter.ToHalf(cpu.Pixels, 0), (float)BitConverter.ToHalf(cpu.Pixels, 2), (float)BitConverter.ToHalf(cpu.Pixels, 4))
            : new Vector3(cpu.Pixels[0], cpu.Pixels[1], cpu.Pixels[2]) / 255;
        Check(Vector3.Distance(new(v.X, v.Y, v.Z), decoded) < 0.08f);
        Console.WriteLine($"[Import] {format} {v}");
        Check(Vector3.Distance(new(v.X, v.Y, v.Z), expected) < 0.08f, $"{format} returned {v}");
    }
}
