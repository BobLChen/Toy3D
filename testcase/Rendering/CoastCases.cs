using System.Numerics;
using RuntimeProfiling;
using SkiaSharp;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;
using static Tests;

internal static class CoastCases
{
    public static void Streaming()
    {
        using var world = new CoastTerrain();
        var eye = new Vector3(4, 8.55f, 20);
        Check(world.Update(eye, 87, true, true, true));
        Check(world.Resident == CoastTerrain.Capacity && world.Changes.Count == world.Resident);
        Check(world.Changes.Select(p => p.Slot).Distinct().Count() == world.Resident);
        Check(world.Table.Where(e => e.X >= 0).Select(e => e.X).Distinct().Count() == world.Resident);
        Check(world.Dirty.All(d => world.Table[new CoastTerrain.Address((int)d.Y, (int)d.Z, (int)d.W).VirtualId] == d));
        static bool Valid(ReadOnlySpan<Vector4> samples)
        {
            foreach (var v in samples)
                if (!float.IsFinite(v.LengthSquared()) || v.W is < 0 or > 1) return false;
            return true;
        }
        Check(world.Changes.All(p => Valid(p.Values.Span)));
        int count = world.Items.Count;
        Check(count < CoastTerrain.MaxObjects);
        foreach (var kind in Enum.GetValues<CoastTerrain.Kind>())
            Check(world.Items.Any(item => item.Shape.W == (int)kind));
        float height = world.Height(32, 42);
        Check(!world.Update(eye, 87, true, true, true) && world.Changes.Count == 0);
        Check(world.Update(eye + Vector3.UnitX * 32, 87, true, true, true));
        Check(world.Evicted is > 0 and < CoastTerrain.Capacity && world.Changes.Count >= world.Evicted && world.Changes.Count < CoastTerrain.Capacity);
        Check(world.Update(new(1025, 3, -1050), 87, true, true, true));
        Check(world.Origin == new Vector3(1024, 0, -1152) && world.Resident == CoastTerrain.Capacity);
        int builds = world.VisibilityBuilds;
        Check(world.Update(eye, 87, true, true, true) && world.Height(32, 42) == height && world.Items.Count == count);
        Check(world.VisibilityBuilds == builds);
        Check(world.Update(eye, 87, false, false, false));
        Check(world.Items.Count < count && world.Changes.Count == 0 && world.HiddenCells == 0);
        Check(world.Update(eye, 122, true, true, true) && world.Height(32, 42) != height);
        Reject<ArgumentOutOfRangeException>(() => world.Update(new(float.NaN), 87, true, true, true));
        var atlas = CoastParticles.BakeAtlas(87);
        Check(atlas.Length == 20480 && atlas[1024 + 528] != atlas[528]);
        var sparks = new CoastParticles();
        var first = sparks.Animate(1, Vector2.One, Vector3.Zero).ToArray();
        Check(first.Length == 384 && !sparks.Animate(2, Vector2.One, Vector3.Zero).SequenceEqual(first));
    }

    public static void Gallery(string directory)
    {
        const int width = 960, height = 540;
        var path = Directory.CreateDirectory(directory);
        var project = new ProjectPaths("Examples/Headland");
        _ = new ProjectBuilder(project).Build();
        using var assets = new AssetManager(project);
        using var world = SceneLoading.Startup(project, assets);
        using var frame = new SceneFrame(assets);
        using var device = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(device, width, height);
        frame.Build(world, (float)width / height);
        var coast = frame.Coast!;
        coast.Lighting.RayGI = true;
        coast.Lighting.Occlusion = AmbientOcclusion.RayTraced;
        foreach (var (name, weather, hour, clouds) in new[]
        {
            ("Squall", Weather.Rain, 15.6f, 0.64f),
            ("Winter", Weather.Snow, 10.6f, 0.32f),
            ("Night", Weather.Clear, 21.6f, 0.31f),
        })
        {
            coast.Sky.Weather = weather;
            coast.Sky.Hour = hour;
            coast.Sky.CloudCover = clouds;
            coast.Sky.Intensity = 0.88f;
            coast.Sky.HeightFog = weather == Weather.Clear ? 1.1f : 0.56f;
            coast.Ocean!.Swell = weather == Weather.Rain ? 1.4f : 0.69f;
            frame.Build(world, (float)width / height);
            var hdr = target.DrawScene(frame, 32);
            using var image = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
            var pixels = new SKColor[hdr.Length];
            for (int i = 0; i < hdr.Length; i++)
            {
                var p = hdr[i];
                if (!float.IsFinite(p.LengthSquared())) throw new InvalidDataException("Non-finite render.");
                pixels[i] = new(Encode(p.X), Encode(p.Y), Encode(p.Z));
            }
            Check(pixels.Any(c => c.Red > 180) && pixels.Any(c => c.Blue < 140));
            image.Pixels = pixels;
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            using var file = new FileStream(Path.Combine(path.FullName, name + ".png"), FileMode.CreateNew, FileAccess.Write);
            png.SaveTo(file);
            Console.WriteLine($"[Gallery] {name} · {device.DeviceName} · {device.RayTriangles:N0} triangles in TLAS");
        }
        static byte Encode(float linear)
        {
            double s = linear <= 0.0031308f ? linear * 12.92 : 1.055 * Math.Pow(linear, 1.0 / 2.4) - 0.055;
            return (byte)Math.Round(Math.Clamp(s, 0, 1) * 255);
        }
    }

    public static void Render(bool dlss)
    {
        var project = new ProjectPaths("Examples/Headland");
        _ = new ProjectBuilder(project).Build();
        using var assets = new AssetManager(project);
        using var world = SceneLoading.Startup(project, assets);
        using var frame = new SceneFrame(assets);
        using var device = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(device, dlss ? 1280 : 385, dlss ? 720 : 217);
        frame.Build(world, (float)target.Width / target.Height);
        var coast = frame.Coast!;
        Check(coast != null && coast.Ocean != null && coast.Effects != null && coast.Lens != null);
        var film = coast!.Film;
        var camera = coast.Lens!.Node.Transform;
        var position = camera.Position;
        Console.WriteLine($"[Coast] {device.DeviceName}");
        if (dlss)
        {
            film.Reconstruction = Reconstruction.TAAU;
            Draw(3);
            Check(!device.DlssActive);
            ReportMemory("TAAU");
            film.Reconstruction = Reconstruction.DLSS;
            var output = Draw(5);
            Check(device.DlssActive);
            ReportMemory("DLSS");
            Check(output.Max(v => v.X) > 0.85f && output.Min(v => v.Z) < 0.2f);
            film.FrameGeneration = true;
            camera.Position += Vector3.UnitX * 0.07f;
            var midpoint = Draw();
            Check(device.IsGeneratedFrame && device.GeneratedFrames == 1);
            var full = Draw();
            Check(!device.IsGeneratedFrame && Difference(midpoint, full) > 0.00001);
            Check(device.DlssActive);
            return;
        }

        void ReportMemory(string mode)
        {
            var usage = device.GetAllocatorUsage();
            Check(usage.AllocationCount > 0 && usage.BlockCount > 0 &&
                usage.AllocationBytes > 0 && usage.BlockBytes >= usage.AllocationBytes);
            Console.WriteLine($"[VMA] {mode} {target.Width}x{target.Height}, {usage.AllocationCount} allocations, " +
                $"{usage.AllocationBytes} B across {usage.BlockCount} blocks, {usage.BlockBytes} B reserved");
        }

        var reference = Draw(6);
        ReportMemory("Headland");
        Console.WriteLine($"[Coast] occluded={device.OccludedInstances}, grass={device.GrassClusters}, " +
            $"impostors={device.Impostors}, rejected cells={device.HiddenCells}");
        Check(device.ResidentPages == CoastTerrain.Capacity && device.Statistics.Instances > 0);
        Check(device.Statistics.Culled > 0 && device.Statistics.Triangles > 10000);
        Check(device.GrassClusters > 0 && device.Impostors > 0);
        Check(device.OccludedInstances > 0 && device.OccludedInstances <= device.Statistics.Culled);
        Console.WriteLine($"[Coast] {device.Statistics}, mesh={device.MeshShading}, VRS={device.VariableRateShading}");
        Check(reference.Max(v => v.X) > 0.85f && reference.Min(v => v.Z) < 0.2f);
        foreach (var view in Enum.GetValues<CoastView>().Skip(1))
        {
            coast.World.View = view;
            if (view == CoastView.Motion) camera.Position += Vector3.UnitX * 0.16f;
            var pixels = Draw();
            Console.WriteLine($"[Coast] {view} · max={pixels.Max(v => v.X + v.Y + v.Z):F4}");
            Check(pixels.Max(v => v.X + v.Y + v.Z) > 0.001f, view.ToString());
            Check(Difference(pixels, reference) > 0.01);
        }
        camera.Position = position;
        coast.World.View = CoastView.Beauty;
        film.Reconstruction = Reconstruction.Native;
        var light = coast.Lighting;
        Check(light.Shadows == ShadowFilter.RayTraced && (device.RayTriangles > 0) == device.SupportsPathTracing);
        light.Shadows = ShadowFilter.PCSS;
        var native = Draw();
        var sky = coast.Sky;
        var ocean = coast.Ocean!;
        var fx = coast.Effects!;
        film.AutoExposure = false;
        coast.World.OcclusionCulling = false;
        film.FilmGrain = 0;
        var baseline = Draw();
        Check(device.OccludedInstances == 0);
        Check(Difference(baseline, Draw()) < 0.0001);

        void Compare<T>(string name, T current, T other, Action<T> set, double threshold = 0.000001)
        {
            set(other);
            var changed = Draw();
            set(current);
            double difference = Difference(baseline, changed);
            Console.WriteLine($"[Toggle] {name,-24} {difference:F8}");
            Check(difference > threshold, name);
        }

        foreach (var mode in new[] { ShadowFilter.PCF, ShadowFilter.Variance })
            Compare(mode.ToString(), light.Shadows, mode, value => light.Shadows = value);
        foreach (var mode in new[] { AmbientOcclusion.Off, AmbientOcclusion.SSAO, AmbientOcclusion.HBAO })
            Compare(mode.ToString(), light.Occlusion, mode, value => light.Occlusion = value);
        if (device.SupportsPathTracing)
        {
            Compare("Ray traced shadow", light.Shadows, ShadowFilter.RayTraced, value => light.Shadows = value);
            Check(device.RayTriangles > 100000);
            Console.WriteLine($"[Coast] hardware RT · {device.RayTriangles:N0} triangles");
            Compare("RTAO", light.Occlusion, AmbientOcclusion.RayTraced, value => light.Occlusion = value);
            Compare("Ray GI", light.RayGI, true, value => light.RayGI = value);
            light.RayGI = true;
            camera.Position = position + new Vector3(-34, 10, -16);
            _ = Draw();
            Check(device.RayTriangles > 0 && device.PageUpdates > 0);
            light.RayGI = false;
            camera.Position = position;
            _ = Draw();
            Check(device.RayTriangles == 0);
        }
        Compare("IBL", light.EnvironmentLight, false, value => light.EnvironmentLight = value);
        Compare("SSGI", light.ScreenGI, false, value => light.ScreenGI = value);
        Compare("SSR", light.Reflections, false, value => light.Reflections = value);
        Compare("Height and volume fog", sky.HeightFog, 0, value => sky.HeightFog = value);
        Compare("Clouds", sky.CloudCover, 0, value => sky.CloudCover = value);
        Compare("Mie", sky.Haze, 2, value => sky.Haze = value);
        Compare("Night", sky.Hour, 0, value => sky.Hour = value, 0.04);
        Compare("FFT", ocean.FourierWaves, false, value => ocean.FourierWaves = value);
        Compare("Gerstner", ocean.GerstnerWaves, false, value => ocean.GerstnerWaves = value);
        Compare("Foam", ocean.Foam, 0, value => ocean.Foam = value);
        Compare("Bloom", film.Bloom, 1, value => film.Bloom = value);
        Compare("Lens flare", film.LensFlare, 1, value => film.LensFlare = value);
        Compare("Focus", coast.Lens.ApertureRadius, 1, value => coast.Lens.ApertureRadius = value);
        Compare("Vignette", film.Vignette, 1, value => film.Vignette = value);
        Compare("Dispersion", film.ChromaticAberration, 1, value => film.ChromaticAberration = value);
        Compare("Grain", film.FilmGrain, 0.25f, value => film.FilmGrain = value);
        Compare("Sharpen", film.Sharpen, 1, value => film.Sharpen = value);
        Compare("Dither", film.Dither, false, value => film.Dither = value);
        Compare("Outline", film.Outline, 1, value => film.Outline = value);
        Compare("Color LUT", film.Grade, false, value => film.Grade = value);
        Compare("LUT gain", film.Gain, new(1.2f, 0.75f, 1), value => film.Gain = value);
        Compare("Auto exposure", film.AutoExposure, true, value => film.AutoExposure = value);
        _ = Draw();
        Compare("Particle ribbons", fx.Trails, false, value => fx.Trails = value);
        Compare("CPU embers", fx.Embers, false, value => fx.Embers = value);
        Compare("Fluid smoke", fx.Smoke, false, value => fx.Smoke = value);
        Compare("GPU spray", fx.Spray, false, value => fx.Spray = value);
        Compare("Distortion", fx.Distortion, 1, value => fx.Distortion = value);
        Compare("Dissolve", fx.Dissolve, 0.56f, value => fx.Dissolve = value);
        Compare("Grass", coast.World.Grass, false, value => coast.World.Grass = value);
        Compare("Trees", coast.World.Foliage, false, value => coast.World.Foliage = value);
        Compare("Rain", sky.Weather, Weather.Rain, value => sky.Weather = value, 0.01);
        Compare("Snow", sky.Weather, Weather.Snow, value => sky.Weather = value, 0.01);
        camera.Position = new(8, -1.2f, -4);
        var underwater = Draw();
        Check(Difference(baseline, underwater) > 0.08);
        camera.Position = new(153.4f, 35, -9);
        _ = Draw();
        Check(device.PageUpdates is > 0 and <= CoastTerrain.Capacity);
        camera.Position = position;
        _ = Draw();
        Check(device.PageUpdates > 0);
        _ = Draw();
        Check(device.PageUpdates == 0);
        // A user-authored opaque mesh must join the same depth, lighting and cascades as the landscape.
        var cube = world.CreateMesh(Primitive.Cube, world.CreateMaterial("Coast test"));
        cube.Transform.Position = position - Vector3.UnitZ * 5;
        cube.Transform.Scale = new(1.6f);
        cube.Get<MeshRenderer>()!.TintOverride = new(0.96f, 0.15f, 0.13f, 1);
        Check(Difference(baseline, Draw()) > 0.01);
        world.Delete(cube);
        _ = Draw();
        film.MotionBlur = 0;
        camera.Position += Vector3.UnitX * 0.4f;
        var still = Draw();
        camera.Position = position;
        _ = Draw();
        film.MotionBlur = 1;
        camera.Position += Vector3.UnitX * 0.4f;
        Check(Difference(still, Draw()) > 0.0001);
        camera.Position = position;
        film.MotionBlur = 0.12f;
        film.AutoExposure = true;
        film.FilmGrain = 0.035f;
        coast.World.OcclusionCulling = true;
        sky.Weather = Weather.Rain;
        _ = Draw();
        sky.Weather = Weather.Clear;
        coast.World.MeshShading = coast.World.VariableRate = false;
        var fallback = Draw();
        Check(!device.MeshShading && !device.VariableRateShading);
        Check(Difference(native, fallback) < 0.04);
        film.Reconstruction = Reconstruction.TAAU;
        var scaled = Draw(6);
        Check(Difference(reference, scaled) < 0.12);
        film.FrameGeneration = true;
        camera.Position += Vector3.UnitX * 0.093f;
        var middle = Draw();
        Check(device.IsGeneratedFrame);
        Check(Difference(middle, Draw()) > 0.0001 && !device.IsGeneratedFrame);
        film.FrameGeneration = false;
        sky.DayLengthSeconds = 4;
        var initial = Draw();
        for (int i = 1; i <= 12; i++)
        {
            coast.World.Update(new(i, 1.0 / 12, i / 12.0, i, 1.0 / 12));
            _ = Draw();
        }
        Check(Difference(initial, Draw()) > 0.05);

        Vector4[] Draw(int frames = 1)
        {
            frame.Build(world, (float)target.Width / target.Height);
            var result = TerrainCases.Settled(device, target, frame, frames);
            Check(result.All(v => float.IsFinite(v.LengthSquared()) && v.W == 1));
            return result;
        }
    }

    private static double Difference(Vector4[] a, Vector4[] b) =>
        a.Zip(b, (x, y) => (Math.Abs(x.X - y.X) + Math.Abs(x.Y - y.Y) + Math.Abs(x.Z - y.Z)) / 3.0).Average();
}
