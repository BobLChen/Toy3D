using System.Numerics;
using RuntimeProfiling;
using Silk.NET.Vulkan;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;
using static Tests;
using F = Toy3D.Scenes.RenderFeature;

internal sealed class CoastFixture : IDisposable
{
    private readonly AssetManager _assets;
    private readonly FloatRenderTarget _target;
    private readonly string? _directory;
    private int _tick;
    public int W { get; }
    public int H { get; }
    public int Center => W * H / 2;
    public SceneWorld Scene { get; }
    public SceneFrame Frame { get; }
    public SceneRenderer Device { get; }
    public CoastFrame Coast => Frame.Coast!;
    public Coast World => Coast.World;
    public Transform Camera => Coast.Lens!.Node.Transform;

    public CoastFixture(string? directory, int width = 513, int height = 289, string? profile = null,
        RenderPipelineAsset? pipeline = null)
    {
        W = width;
        H = height;
        _directory = directory;
        var project = new ProjectPaths("Examples/Headland");
        _ = new ProjectBuilder(project).Build();
        _assets = new(project);
        Scene = SceneLoading.Startup(project, _assets);
        Frame = new(_assets, pipeline);
        Device = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf, profile);
        _target = new(Device, width, height);
        Frame.Build(Scene, (float)W / H);
        Coast.Film.Reconstruction = Reconstruction.Native;
        Coast.Film.FilmGrain = 0;
        Coast.Film.AutoExposure = false;
        Coast.Film.FrameGeneration = false;
        Coast.Lighting.Shadows = ShadowFilter.PCSS;
        Coast.Lighting.Occlusion = AmbientOcclusion.GTAO;
        Coast.Lighting.RayGI = false;
        Coast.Sky.DayLengthSeconds = 0;
        Coast.Sky.Weather = Weather.Clear;
        World.Animate = true;
        Console.WriteLine($"[Check] {Device.DeviceName} · {W} × {H}");
    }

    public void Tick(double dt) => World.Update(new(++_tick, dt, World.Elapsed + dt, _tick, dt));

    public Vector4[] Draw(F feature = F.None, int samples = 1, Action<CommandBuffer>? capture = null)
    {
        World.DebugFeature = feature;
        Frame.Build(Scene, (float)W / H);
        var pixels = TerrainCases.Settled(Device, _target, Frame, samples, capture);
        Check(pixels.All(p => float.IsFinite(p.LengthSquared()) && p.W == 1), feature.ToString());
        return pixels;
    }

    public void Render()
    {
        Frame.Build(Scene, (float)W / H);
        _target.RenderScene(Frame);
    }

    public void Save(string name, Vector4[] pixels)
    {
        if (_directory != null) VisibilityCases.Save(_directory, name, pixels, W, H);
    }

    public static double Difference(Vector4[] a, Vector4[] b)
    {
        if (a.Length != b.Length || a.Length == 0) throw new ArgumentException("Image extents must match.");
        double sum = 0;
        for (int i = 0; i < a.Length; i++) sum += Vector4.Distance(a[i], b[i]);
        return sum / a.Length;
    }

    public void Dispose()
    {
        _target.Dispose();
        Device.Dispose();
        Frame.Dispose();
        Scene.Dispose();
        _assets.Dispose();
    }
}
