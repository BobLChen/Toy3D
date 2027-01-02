using System.Diagnostics;
using System.Numerics;
using SkiaSharp;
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

    public static void Compare(string expected, string actual)
    {
        var names = Enum.GetValues<F>().Where(id => id != F.None).Select(id => $"Debug-{(int)id:00}-{id}")
            .Concat(["Motion-720-TAA", "Motion-1080-TAAU", "Motion-1080-TAA"]);
        int identical = 0;
        List<string> failures = [];
        foreach (var name in names)
        {
            using var a = SKBitmap.Decode(Path.Combine(expected, name + ".png"));
            using var b = SKBitmap.Decode(Path.Combine(actual, name + ".png"));
            Check(a != null && b != null && a.Width == b.Width && a.Height == b.Height, name);
            var left = a!.Pixels;
            var right = b!.Pixels;
            int changed = 0, max = 0, outliers = 0;
            long sum = 0;
            for (int i = 0; i < left.Length; i++)
            {
                int r = Math.Abs(left[i].Red - right[i].Red), g = Math.Abs(left[i].Green - right[i].Green);
                int blue = Math.Abs(left[i].Blue - right[i].Blue);
                int error = Math.Max(r, Math.Max(g, blue));
                if (error != 0) changed++;
                if (error > 8) outliers++;
                sum += r + g + blue;
                max = Math.Max(max, error);
            }
            if (changed == 0) { identical++; continue; }
            double mae = sum / (3.0 * left.Length);
            Console.WriteLine($"[Compare] {name} MAE {mae:F5}/255 max {max} changed {changed} outliers {outliers}/{left.Length}");
            // Changes in graph topology change the dependency chart by construction.
            if (name != "Debug-05-RenderGraph" && (mae > 0.5 || outliers > left.Length * 0.005)) failures.Add(name);
        }
        Console.WriteLine($"[Check] {identical}/87 pixel-identical");
        Check(failures.Count == 0, string.Join(", ", failures));
    }

    private readonly record struct TravelFrame(int Index, double Wall, double Update, double Gpu, double GcPause,
        long Allocated, int Pages, bool Building, bool Streaming, long BufferDelta);

    public static void Travel()
    {
        using var f = new CoastFixture(null, 640, 360);
        var device = f.Device;
        f.Coast.Lighting.Shadows = ShadowFilter.RayTraced;
        f.Coast.Lighting.Occlusion = AmbientOcclusion.RayTraced;
        f.Coast.Lighting.RayGI = true;
        f.Coast.Film.Reconstruction = Reconstruction.TAA;
        f.Coast.Film.AutoExposure = true;
        f.Coast.Sky.DayLengthSeconds = 120;
        f.Coast.Sky.Weather = Weather.Rain;
        var origin = new Vector3(-255, 36, 17);
        f.Camera.Position = origin;
        for (int i = 0; i < 16; i++) f.Render();
        var baseline = device.Statistics;
        var renderer = device.Landscape!;
        var homeTriangles = device.RayTriangles;
        var startBuilds = renderer.AccelerationBuilds;
        const int frames = 2048;
        var gpu = new double[frames];
        var wall = new double[frames];
        int changes = 0, pending = 0, pages = 0;
        ulong maxCapacity = 0, firstReturn = 0;
        TravelFrame slowest = default;
        int overBudget = 0;
        for (int i = 0; i < frames; i++)
        {
            int builds = renderer.AccelerationBuilds;
            ulong before = device.Statistics.BufferCapacity;
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            var pause = GC.GetTotalPauseDuration();
            long start = Stopwatch.GetTimestamp();
            f.Tick(1.0/60);
            int offset = 512 - Math.Abs((i+1)%1024 - 512);
            f.Camera.Position = origin + new Vector3(offset, 0, 0);
            if (i%512 == 0) f.Coast.Sky.ChangeWeather(i%1024 == 0 ? Weather.Snow : Weather.Rain, 0.8f, 3, f.World.Elapsed);
            long render = Stopwatch.GetTimestamp();
            f.Render();
            wall[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var current = device.Statistics;
            gpu[i] = current.GpuMilliseconds ?? double.NaN;
            if (wall[i] > 1000.0 / 60) overBudget++;
            if (wall[i] > slowest.Wall)
                slowest = new(i + 1, wall[i], Stopwatch.GetElapsedTime(start, render).TotalMilliseconds,
                    gpu[i], (GC.GetTotalPauseDuration() - pause).TotalMilliseconds, GC.GetAllocatedBytesForCurrentThread() - allocated,
                    device.PageUpdates, renderer.AccelerationBuilds != builds, device.Streaming, (long)current.BufferCapacity - (long)before);
            if (device.Streaming) pending++;
            if (device.PageUpdates > 0) changes++;
            pages += device.PageUpdates;
            maxCapacity = Math.Max(maxCapacity, current.BufferCapacity);
            Check(device.Landscape == renderer && current.InFlight == 0 && current.Triangles > 0);
            Check(device.ResidentPages == Toy3D.Rendering.CoastTerrain.Capacity && device.PageUpdates <= device.ResidentPages);
            Check(current.ImageBytes == baseline.ImageBytes && current.Pipelines == baseline.Pipelines);
            if ((i+1)%1024 != 0) continue;
            var home = f.Draw();
            Check(!device.Streaming && device.RayTriangles == homeTriangles && home.Any(p => p.Y > 0.005f));
            f.Render();
            ulong capacity = device.Statistics.BufferCapacity;
            if (firstReturn == 0) firstReturn = capacity;
            Check(capacity == firstReturn, $"Buffer capacity on return {capacity} vs {firstReturn}");
        }
        Array.Sort(gpu);
        Array.Sort(wall);
        Console.WriteLine($"[Check] Travel {frames} frames, {changes} terrain commits, {pages} page writes, " +
            $"{pending} loading frames, {renderer.AccelerationBuilds - startBuilds} AS builds, " +
            $"buffer peak {maxCapacity} B, return {firstReturn} B");
        Console.WriteLine($"[Check] GPU p50 {gpu[1023]:F3}, p95 {gpu[1945]:F3}, p99 {gpu[2027]:F3} ms, " +
            $"serial p50 {wall[1023]:F3}, p95 {wall[1945]:F3}, p99 {wall[2027]:F3}, max {wall[^1]:F3} ms");
        Console.WriteLine($"[Check] Travel over 16.67 ms {overBudget}/{frames}, slowest frame {slowest.Index}, " +
            $"update {slowest.Update:F3} ms, render {slowest.Wall - slowest.Update:F3} ms, GPU {slowest.Gpu:F3} ms, " +
            $"GC pause {slowest.GcPause:F3} ms, caller {slowest.Allocated} B, pages {slowest.Pages}, " +
            $"AS rebuild {slowest.Building}, streaming {slowest.Streaming}, buffer delta {slowest.BufferDelta} B");
        Check(slowest.Index is > 0 and <= frames && slowest.Wall == wall[^1] && slowest.Update <= slowest.Wall);
        Check(changes >= 32 && pending > 0 && pages > changes);
        // At most one additional rebuild per 128 m origin shift and up to two batches per return-to-start settlement.
        Check(renderer.AccelerationBuilds - startBuilds <= changes + frames / 128 + 4);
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
#if !DEBUG
        Check(allocated == 0, $"Steady state allocated {allocated} B over {frames} frames on the submission thread.");
#endif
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

        if (height != 1080 || mode != Reconstruction.TAA) return;
        // At native 1080p the tile masks alone exceed a normal pool page.
        ulong commands = renderer.DrawCommands.Size, buffers = renderer.BufferBytes;
        f.World.SetFeature(F.GPUParticle, false);
        f.World.SetFeature(F.CPUParticle, false);
        for (int i = 0; i < 120; i++) f.Render();
        Check(f.Device.Landscape == renderer && renderer.ActiveSprites == 0 && renderer.BusiestTile == 0);
        Console.WriteLine($"[Check] 1080p idle sprite bins, commands {commands} -> {renderer.DrawCommands.Size} B, " +
            $"renderer buffers {buffers} -> {renderer.BufferBytes} B");
        Check(renderer.DrawCommands.Size < commands && renderer.BufferBytes < buffers);
        f.World.SetFeature(F.GPUParticle, true);
        f.World.SetFeature(F.CPUParticle, true);
        f.Render();
        Check(renderer.DrawCommands.Size == commands && renderer.ActiveSprites > 0 && renderer.BusiestTile > 0);
    }
}
