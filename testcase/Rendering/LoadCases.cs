using System.Diagnostics;
using System.Numerics;
using Toy3D.Scenes;
using static Tests;
using F = Toy3D.Scenes.RenderFeature;

internal static class LoadCases
{
    public static void Switches(string? directory)
    {
        using var f = new CoastFixture(directory, 385, 217);
        var ids = Enum.GetValues<F>().Where(id => id != F.None).ToArray();
        Check(ids.Length == 84 && f.World.DisabledMask == 0);
        f.Coast.Lighting.RayGI = true;
        f.Coast.Sky.Weather = Weather.Rain;
        f.Coast.Sky.DayLengthSeconds = 240;
        f.Coast.Film.Outline = 0.65f;
        f.Coast.Film.FilmGrain = 0.1f;
        var home = f.Camera.Position;
        foreach (var id in ids)
        {
            f.Tick(1.0/60);
            if (id is F.MotionBlur or F.TAA or F.TAAU or F.FrameGeneration)
            {
                f.Draw(id);
                f.Camera.Position += Vector3.UnitX * 0.17f;
                f.Tick(1.0/60);
            }
            var pixels = f.Draw(id);
            f.Camera.Position = home;
            bool hardwareOnly = id is F.RayTracing or F.GI && !f.Device.SupportsPathTracing;
            if (!hardwareOnly)
                Check(pixels.Any(p => p.X+p.Y+p.Z > 0.0001f), $"Empty diagnostic for {id}");
            Check(f.Device.ActiveCoast is { } state && state.Disabled == 0 && state.Debug == id, $"Failed to inspect {id}");
            if (directory != null) f.Save($"Debug-{(int)id:00}-{id}",pixels);
            f.World.SetFeature(id,false);
            f.Draw(id);
            var disabled = f.Device.ActiveCoast!.Value;
            Check(disabled.Disabled == UInt128.One << ((int)id-1) && disabled.Debug == id);
            f.World.SetFeature(id,true);
        }
        f.World.DisabledFeatures = ids;
        f.Draw();
        Check(f.Device.ActiveCoast is { HardwareRays: false, GpuDriven: false, Deferred: false, FrameGeneration: false });
        Check(f.Device.RayTriangles == 0 && f.Device.Impostors == 0 && f.Device.GrassClusters == 0);
        f.World.DisabledFeatures = [];
        var recovered = f.Draw();
        Check(f.Device.ActiveCoast is { GpuDriven: true, Deferred: true } && f.Device.ResidentPages == Toy3D.Rendering.CoastTerrain.Capacity);
        Check(recovered.Any(p => p.X>0.5f) && recovered.Any(p => p.Z<0.3f));
    }

    public static void Sequence(string? directory, int width, int height, Reconstruction mode)
    {
        using var f = new CoastFixture(directory, width, height);
        var light = f.Coast.Lighting;
        light.Shadows = ShadowFilter.RayTraced;
        light.Occlusion = AmbientOcclusion.RayTraced;
        light.RayGI = true;
        f.Coast.Film.Reconstruction = mode;
        f.Coast.Film.Scale = 0.67f;
        f.Coast.Film.AutoExposure = true;
        f.Coast.Sky.DayLengthSeconds = 720;
        f.Coast.Sky.Weather = Weather.Rain;
        f.Coast.Sky.Intensity = 0.8f;
        var origin = f.Camera.Position;
        void Step(int index)
        {
            f.Tick(1.0/60);
            f.Camera.Position = origin + new Vector3(0.65f*MathF.Sin(index*0.054f), 0,0.2f*MathF.Cos(index*0.07f));
            f.Render();
        }
        for (int i=0; i<24; i++) Step(i);
        var renderer = f.Device.Landscape!;
        int builds = renderer.AccelerationBuilds;
        var baseline = f.Device.Statistics;
        Check(baseline.Triangles > 10000 && f.Device.ActiveCoast?.Active == mode);
        Check(!f.Device.SupportsPathTracing || f.Device.RayTriangles > 0);
        const int frames = 120;
        double[] gpu = new double[frames];
        var start = Stopwatch.GetTimestamp();
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int i=0; i<frames; i++)
        {
            Step(i+24);
            var current = f.Device.Statistics;
            gpu[i] = current.GpuMilliseconds ?? double.NaN;
            Check(current.InFlight == 0 && !renderer.HistoryReset && !f.Device.Streaming);
            Check(current.ImageBytes == baseline.ImageBytes && current.BufferCapacity == baseline.BufferCapacity &&
                  current.Pipelines == baseline.Pipelines && current.Textures == baseline.Textures, "Resource growth during camera motion");
            Check(renderer.AccelerationBuilds == builds && f.Device.Landscape == renderer);
        }
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Array.Sort(gpu);
        Console.WriteLine($"[Check] {width}x{height} {mode} {frames} frames, rays {f.Device.RayTriangles}, " +
            $"GPU p50 {gpu[59]:F3} p95 {gpu[113]:F3} ms, serial wall {elapsed/frames:F3} ms/frame, " +
            $"caller {allocated/frames} B/frame, buffers {baseline.BufferCapacity} B, images {baseline.ImageBytes} B");
        var pixels = f.Draw();
        Check(pixels.Any(p => p.X>0.5f) && pixels.Any(p => p.Z<0.3f));
        f.Save($"Motion-{height}-{mode}",pixels);
        f.World.SetFeature(F.RayTracing,false);
        f.Render();
        Check(f.Device.RayTriangles == 0 && (!f.Device.SupportsPathTracing ||
              f.Device.Statistics.BufferCapacity < baseline.BufferCapacity));
        f.World.SetFeature(F.RayTracing,true);
        Step(144);
        Step(145);
        Check(f.Device.Statistics.ImageBytes == baseline.ImageBytes && f.Device.Statistics.BufferCapacity == baseline.BufferCapacity);
    }
}
