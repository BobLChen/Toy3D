using System.Diagnostics;
using System.Numerics;
using Toy3D.Rendering;
using Toy3D.Scenes;
using static Tests;
using F = Toy3D.Scenes.RenderFeature;

internal static class FeatureProfileCases
{
    private readonly record struct Sample(double Gpu, double Wall, long Bytes, RenderStatistics Stats, bool Generated,
        int Writes, int Rays, int Occluded, int Grass, int Hidden);

    public static void Run(string directory, bool steady)
    {
        int warm = steady ? 48 : 8, count = steady ? 64 : 16, probesPerBlock = steady ? 8 : 4;
        Directory.CreateDirectory(directory);
        using var frames = Output("frames", "id,feature,enabled,block,frame,gpu_ms,wall_ms,caller_bytes,buffer_bytes,image_bytes,triangles,draws,generated,pages,rays,occluded,grass,hidden");
        using var probes = Output("passes", "id,feature,enabled,block,frame,pass,cpu_ms,gpu_ms,caller_bytes,related");
        using var summary = Output("features", "id,feature,enabled,active,shadow,ao,mesh,vrs,hardware_rays,gpu_p50,gpu_p95,wall_p50,wall_p95,caller_bytes,buffer_bytes,image_bytes,pages,generated,frames,pair_p50");
        using var f = new CoastFixture(null, 1280, 720);
        var device = f.Device;
        var home = f.Camera.Position;
        var rotation = f.Camera.Rotation;
        var sky = f.Coast.Sky;
        var (hour, azimuth, clouds) = (sky.Hour, sky.Azimuth, sky.CloudCover);
        var film = f.Coast.Film;
        var lighting = f.Coast.Lighting;
        Check(f.World.DisabledMask == 0 && f.Coast.Effects != null && f.Coast.Ocean != null);
        var samples = new Sample[count];
        var ids = Enum.GetValues<F>().Where(x => x != F.None).ToArray();
        Check(ids.Length == 84);
        foreach (var id in ids)
        {
            lighting.Shadows = id switch
            {
                F.PCF => ShadowFilter.PCF, F.VSM => ShadowFilter.Variance,
                F.RayTracing or F.RayTracedShadow => ShadowFilter.RayTraced, _ => ShadowFilter.PCSS,
            };
            lighting.Occlusion = id switch
            {
                F.SSAO => AmbientOcclusion.SSAO, F.HBAO => AmbientOcclusion.HBAO,
                F.RayTracing or F.RTAO => AmbientOcclusion.RayTraced, _ => AmbientOcclusion.GTAO,
            };
            lighting.RayGI = id is F.GI or F.RayTracing;
            film.Reconstruction = id switch
            {
                F.TAAU => Reconstruction.TAAU, F.DLSS => Reconstruction.DLSS, _ => Reconstruction.TAA,
            };
            film.FrameGeneration = id == F.FrameGeneration;
            film.AutoExposure = true;
            film.FilmGrain = 0.05f;
            film.Outline = id == F.Outline ? 0.6f : 0;
            f.Coast.Lens!.ApertureRadius = id == F.DepthOfField ? 0.15f : 0.007f;
            f.Coast.Effects!.Dissolve = id == F.Dissolve ? 0.47f : 0;
            sky.DayLengthSeconds = id == F.DayNight ? 120 : 0;
            sky.Weather = id is F.Weather or F.OIT ? Weather.Rain : Weather.Clear;
            (sky.Hour, sky.Azimuth, sky.CloudCover) = id == F.LensFlare ? (17.2f, 0f, 0f) : (hour, azimuth, clouds);
            f.Camera.Rotation = id == F.LensFlare ? Quaternion.Identity : rotation;
            var start = id switch
            {
                // Keep both warmup and measurement inside one terrain cell for the optical tests.
                F.LensFlare => new Vector3(4, 100, 4),
                F.Underwater => new Vector3(36, -2, 32),
                F.FloatingOrigin => home + new Vector3(131, 8, 0),
                _ => home,
            };
            List<Sample> on = [], off = [];
            CoastStatus active = default, control = default;
            // ABBA pairs cancel first-order thermal drift. Profile a separate set of frames after each block.
            for (int block = 0; block < 4; block++)
            {
                bool enabled = block is 0 or 3;
                f.World.Start();
                f.Camera.Position = start;
                // Freeze the same resident region in both streaming controls, even after a long traversal.
                if (steady && id == F.WorldStreaming && !enabled)
                {
                    f.World.SetFeature(id, true);
                    Settle();
                }
                f.World.SetFeature(id, enabled);
                Settle();

                void Settle()
                {
                    int settle = 0;
                    do
                    {
                        f.Render();
                        Check(++settle <= 1024, $"Streaming stalled for {id}");
                    } while (device.Streaming);
                }
                for (int i = -warm; i < count; i++)
                {
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    long clock = Stopwatch.GetTimestamp();
                    Step(i);
                    double wall = Stopwatch.GetElapsedTime(clock).TotalMilliseconds;
                    long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                    if (i < 0) continue;
                    var stats = device.Statistics;
                    samples[i] = new(stats.GpuMilliseconds ?? double.NaN, wall, bytes, stats, device.IsGeneratedFrame,
                        device.PageUpdates, device.RayTriangles, device.OccludedInstances, device.GrassClusters, device.HiddenCells);
                }
                Check(device.LastPassTimings.IsEmpty);
                var status = device.ActiveCoast!.Value;
                Check(status.Disabled == (enabled ? 0 : UInt128.One << ((int)id - 1)) && status.Debug == F.None);
#if !DEBUG
                if (id == F.Deferred && steady)
                    Check(samples.All(s => s.Bytes == 0), "Unexpected managed allocation in the steady deferred/forward comparison");
#endif
                if (enabled)
                {
                    active = status;
                    Check(status.Active == (id == F.DLSS && !device.DlssActive ? Reconstruction.TAAU : film.Reconstruction));
                    Check(status.Shadows == f.Coast.SelectShadow(status.HardwareRays));
                    Check(status.Occlusion == f.Coast.SelectOcclusion(status.HardwareRays));
                    if (id is F.RayTracing or F.RTAO or F.GI or F.RayTracedShadow && device.SupportsPathTracing)
                        Check(status.HardwareRays && device.RayTriangles > 0);
                    if (id == F.PVS) Check(samples.Any(x => x.Hidden > 0));
                    if (id == F.OcclusionCulling) Check(samples.Any(x => x.Occluded > 0));
                    if (id == F.Grass) Check(samples.Any(x => x.Grass > 0));
                }
                else control = status;
                (enabled ? on : off).AddRange(samples);
                for (int i = 0; i < samples.Length; i++)
                {
                    var s = samples[i];
                    Check(s.Gpu > 0 && double.IsFinite(s.Gpu) && s.Wall > 0, "Graphics timestamp queries required.");
                    frames.WriteLine(FormattableString.Invariant(
                        $"{(int)id},{id},{enabled},{block},{i},{s.Gpu:F6},{s.Wall:F6},{s.Bytes},{s.Stats.BufferCapacity},{s.Stats.ImageBytes},{s.Stats.Triangles},{s.Stats.DrawCalls},{s.Generated},{s.Writes},{s.Rays},{s.Occluded},{s.Grass},{s.Hidden}"));
                }
                device.ProfilePasses = true;
                for (int i = 0; i < probesPerBlock; i++)
                {
                    Step(i);
                    var times = device.LastPassTimings;
                    bool replay = id == F.FrameGeneration && enabled && !device.IsGeneratedFrame;
                    Check(times.Length >= 2 && times[0].Name == (replay ? "Composite" : "Upload") && times[^1].Name == "Output");
                    bool found = false;
                    Check(times.Length == device.LastGraph.Count);
                    for (int j = 0; j < times.Length; j++)
                    {
                        var pass = times[j];
                        var plan = device.LastGraph[j];
                        bool related = id == F.RenderGraph || plan.Techniques.Contains(id);
                        found |= related;
                        Check(plan.Name == pass.Name && pass.ThreadAllocatedBytes >= 0);
                        Check(pass.GpuMilliseconds is >= 0 && pass.CpuMilliseconds >= 0);
                        probes.WriteLine(FormattableString.Invariant(
                            $"{(int)id},{id},{enabled},{block},{i},{pass.Name},{pass.CpuMilliseconds:F6},{pass.GpuMilliseconds:F6},{pass.ThreadAllocatedBytes},{related}"));
                    }
                    if (enabled) Check(found, $"No recorded pass for {id}");
                }
                device.ProfilePasses = false;

                void Step(int index)
                {
                    f.Tick(1.0 / 60);
                    float x = index * 0.035f;
                    if (id is F.WorldStreaming or F.WorldPartition && index >= 0) x += 32 * (1 + index / (steady ? 32 : 8));
                    f.Camera.Position = start + new Vector3(x, 0, 0);
                    f.Render();
                }
            }
            f.World.SetFeature(id, true);
            if (id == F.FrameGeneration) Check(on.Count(s => s.Generated) == count && off.All(s => !s.Generated));
            if (id is F.WorldStreaming or F.WorldPartition) Check(on.Sum(s => s.Writes) > 0);
            double a = Summarize(on, active, true), b = Summarize(off, control, false);
            Console.WriteLine($"[Profile] {(int)id,2} {id,-24} on {a:F3} off {b:F3} delta {a-b:+0.000;-0.000;0.000} ms");

            double Summarize(List<Sample> set, CoastStatus status, bool enabled)
            {
                var gpu = set.Select(s => s.Gpu).Order().ToArray();
                var wall = set.Select(s => s.Wall).Order().ToArray();
                static double Median(double[] data) => (data[data.Length / 2 - 1] + data[data.Length / 2]) * 0.5;
                int tail = (int)Math.Ceiling(gpu.Length * 0.95) - 1;
                var pairs = Enumerable.Range(0, set.Count / 2).Select(i => set[2*i].Gpu + set[2*i+1].Gpu).Order().ToArray();
                summary.WriteLine(FormattableString.Invariant(
                    $"{(int)id},{id},{enabled},{status.Active},{status.Shadows},{status.Occlusion},{status.MeshShader},{status.VariableRate},{status.HardwareRays},{Median(gpu):F6},{gpu[tail]:F6},{Median(wall):F6},{wall[tail]:F6},{set.Average(s => s.Bytes):F2},{set.Max(s => s.Stats.BufferCapacity)},{set.Max(s => s.Stats.ImageBytes)},{set.Sum(s => s.Writes)},{set.Count(s => s.Generated)},{set.Count},{Median(pairs):F6}"));
                summary.Flush();
                return Median(gpu);
            }
        }

        StreamWriter Output(string name, string header)
        {
            var writer = new StreamWriter(new FileStream(Path.Combine(directory, name + ".csv"), FileMode.CreateNew, FileAccess.Write));
            writer.WriteLine(header);
            return writer;
        }
    }
}
