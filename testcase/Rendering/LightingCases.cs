using System.Numerics;
using RuntimeProfiling;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;
using static Tests;
using F = Toy3D.Scenes.RenderFeature;

internal static class LightingCases
{
    private const int W = 513, H = 289, Center = W * H / 2;

    public static void Run(string? directory)
    {
        var project = new ProjectPaths("Examples/Headland");
        _ = new ProjectBuilder(project).Build();
        using var assets = new AssetManager(project);
        using var world = SceneLoading.Startup(project, assets);
        using var frame = new SceneFrame(assets);
        using var device = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(device, W, H);
        frame.Build(world, (float)W / H);
        var coast = frame.Coast!;
        var c = coast.World;
        var light = coast.Lighting;
        var sky = coast.Sky;
        coast.Film.Reconstruction = Reconstruction.Native;
        coast.Film.FilmGrain = 0;
        coast.Film.AutoExposure = false;
        light.Shadows = ShadowFilter.PCSS;
        light.RayGI = false;
        light.Occlusion = AmbientOcclusion.GTAO;
        c.Animate = false;
        var reference = Draw(F.None);
        Save("Beauty", reference);
        VerifyEnvironment(device, target, frame);
        Console.WriteLine($"[Light] {device.DeviceName} · {device.Statistics.ImageBytes:N0} image bytes");
        foreach (var f in new[] { F.PBR, F.IBL, F.CSM, F.PCF, F.PCSS, F.VSM, F.SSAO, F.HBAO, F.GTAO, F.SSGI,
            F.SSR, F.RayTracing, F.RayTracedShadow, F.RTAO, F.GI })
        {
            var view = Draw(f);
            Save(f.ToString(), view);
            bool rays = f is F.RayTracing or F.RayTracedShadow or F.RTAO or F.GI;
            if (rays)
            {
                Check(coast.SelectShadow(false) != ShadowFilter.RayTraced && coast.SelectOcclusion(false) != AmbientOcclusion.RayTraced);
                Check(device.ActiveCoast!.Value.HardwareRays == device.SupportsPathTracing);
                if (!device.SupportsPathTracing) continue;
                Check(device.RayTriangles > 100000);
            }
            Check(view.Any(p => p.X + p.Y + p.Z > 0.001f), $"{f} empty");
            if (f == F.CSM)
            {
                Check(view.Count(p => p.X > 0.01f && p.Y > 0.01f && p.Z == 0) > 100, "cascade 0/1");
                Check(view.Count(p => p.Y > 0.01f && p.Z > 0.01f && p.X == 0) > 100, "cascade 1/2");
            }
            if (f is F.PCF or F.PCSS or F.VSM or F.RayTracedShadow or F.SSAO or F.HBAO or F.GTAO or F.RTAO)
            {
                Check(view.All(p => p.X is >= 0 and <= 1 && p.X == p.Y && p.X == p.Z));
                Check(Soft(view) > 16, $"{f} must have fractional coverage");
            }
            c.SetFeature(f, false);
            var disabled = Draw(f);
            Check(Difference(view, disabled) > 1e-7, $"Switch {f}");
            if (f is F.IBL or F.SSGI or F.SSR or F.RayTracing or F.GI)
                Check(disabled.All(p => p.X + p.Y + p.Z == 0), $"{f} read stale radiance");
            if (f is F.SSAO or F.HBAO or F.GTAO) Check(Soft(disabled) == 0, $"{f} off still covered {Soft(disabled)} pixels · {disabled.FirstOrDefault(p => p.X is > 0 and < 1)}");
            c.SetFeature(f, true);
        }
        var radii = new[] { 0.05f, 1.7f, 6f };
        foreach (var f in new[] { F.SSAO, F.HBAO, F.GTAO, F.RTAO })
        {
            if (f == F.RTAO && !device.SupportsPathTracing) continue;
            double[] average = radii.Select(r => { light.OcclusionRadius = r; return Draw(f).Average(p => (double)p.X); }).ToArray();
            Console.WriteLine($"[Light] {f} mean visibility for 5 cm, 1.7 m, 6 m · {string.Join(", ", average.Select(a => a.ToString("F6")))}");
            Check(average[0] > average[1] && average[0] > average[2], f.ToString());
        }
        light.OcclusionRadius = 1.7f;
        light.FilterRadius = 0.25f;
        int sharp = Soft(Draw(F.PCF));
        light.FilterRadius = 4;
        int blurred = Soft(Draw(F.PCF));
        light.FilterRadius = 1.4f;
        Check(blurred > sharp);
        light.SunRadius = 0.001f;
        int narrow = Soft(Draw(F.PCSS));
        light.SunRadius = 0.08f;
        int wide = Soft(Draw(F.PCSS));
        light.SunRadius = 0.032f;
        Check(wide > narrow);
        Console.WriteLine($"[Light] PCF edge pixels {sharp} -> {blurred}, PCSS {narrow} -> {wide}");
        if (device.SupportsPathTracing)
        {
            double energy = 0;
            for (int bounce = 1; bounce <= 4; bounce++)
            {
                light.DiffuseBounces = bounce;
                var gi = Draw(F.GI);
                double next = gi.Sum(p => (double)(p.X + p.Y + p.Z));
                Console.WriteLine($"[Light] {bounce} bounces · {next:F3} total energy");
                Check(next > energy && (bounce == 1 || next < 2 * energy));
                energy = next;
            }
            c.SetFeature(F.RayTracing, false);
            Check(Draw(F.GI).All(p => p.X + p.Y + p.Z == 0) && device.RayTriangles == 0);
            c.SetFeature(F.RayTracing, true);
            light.DiffuseBounces = 2;
        }
        Check(Difference(reference, Draw(F.None)) < 0.0001);
        var camera = coast.Lens!.Node.Transform;
        camera.Position = new(0, 100, 4);
        camera.Rotation = Quaternion.Identity;
        sky.Azimuth = 180;
        sky.Hour = 17.2f;
        var empty = Draw(F.PBR);
        var material = world.CreateMaterial("Ordinary surface");
        material.Tint = new(0.75f, 0.5f, 0.25f, 1);
        var cube = world.CreateMesh(Primitive.Cube, material);
        cube.Transform.Position = new(0, 100, 0);
        cube.Transform.Scale = new(3, 3, 1);
        var chart = Draw(F.Deferred);
        Save("Deferred", chart);
        const int color = H / 4 * W + W / 4;
        const int normal = H / 4 * W + 3 * W / 4;
        const int surface = 3 * H / 4 * W + W / 4;
        const int motion = 3 * H / 4 * W + 3 * W / 4;
        Check(Vector4.Distance(chart[color], material.Tint) < 0.001f, $"color {chart[color]}");
        Check(Vector4.Distance(chart[normal], new(0.5f, 0.5f, 1, 1)) < 0.001f, $"normal {chart[normal]}");
        Check(Math.Abs(chart[motion].X - 0.5f) < 0.001f && chart[motion].Z > 0);
        cube.Transform.Position += Vector3.UnitX * 0.05f;
        Check(Draw(F.Deferred)[motion].X < 0.49f, "mesh motion");
        Check(Math.Abs(Draw(F.Deferred)[motion].X - 0.5f) < 0.001f, "stationary mesh");
        cube.Transform.Position -= Vector3.UnitX * 0.05f;
        foreach (var type in new[] { SurfaceModel.Diffuse, SurfaceModel.Metal })
        for (int i = 0; i <= 20; i++)
        {
            material.Surface = type;
            material.Roughness = i / 20f;
            var decoded = Draw(F.Deferred)[surface];
            Check(Math.Abs(decoded.X - material.Roughness) <= 0.0006f && decoded.Y == (type == SurfaceModel.Metal ? 1 : 0),
                $"G-buffer {type}/{i} decoded {decoded}");
            float value = Draw(F.PBR)[Center].X;
            double expected = Response(decoded.X, type == SurfaceModel.Metal, material.Tint.X);
            Check(Math.Abs(value - expected) < 0.002 + 0.007 * expected, $"GGX {type} at {i}, expected {expected} got {value}");
        }
        material.Emission = new(2, 4, 16);
        Check(Vector4.Distance(Draw(F.Deferred)[color], new(1.5f, 2, 4, 1)) < 0.002);
        material.Emission = default;
        material.Surface = SurfaceModel.Diffuse;
        foreach (var f in new[] { F.SSAO, F.HBAO, F.GTAO, F.RTAO }) Check(Draw(f)[Center].X > 0.995f, "flat surface " + f);
        Check(Draw(F.SSGI)[Center].X == 0 && Draw(F.SSR)[Center].X == 0, "flat surface self hit");
        // Put a blocker behind the camera on the line to the sun. Only the shadow queue can see it.
        var blocker = world.CreateMesh(Primitive.Cube, material);
        float elevation = 1.12f * MathF.Sin((sky.Hour - 6) * MathF.PI / 12);
        blocker.Transform.Position = new(0, 100 + MathF.Tan(elevation) * 6, 6.5f);
        blocker.Transform.Scale = new(2);
        foreach (var f in new[] { F.PCF, F.PCSS, F.VSM, F.RayTracedShadow })
        {
            var blocked = Draw(f)[Center];
            Check(frame.UploadInstances.Length > frame.Instances.Length && blocked.X < 0.1f, $"offscreen {f} · {blocked}");
            blocker.Transform.Position += Vector3.UnitX * 4;
            Check(Draw(f)[Center].X > 0.95f, "moved blocker " + f);
            blocker.Transform.Position -= Vector3.UnitX * 4;
        }
        int Edge(float distance)
        {
            blocker.Transform.Position = new(0, 100 + MathF.Tan(elevation) * distance, 0.5f + distance);
            var pixels = Draw(F.PCSS);
            return Soft(pixels.AsSpan(Center - 105, 211).ToArray());
        }
        int near = Edge(5.5f), far = Edge(11);
        Console.WriteLine($"[Light] PCSS edge width for blockers at 5.5 m and 11 m · {near}, {far}");
        Check(far > near && near > 0);
        world.Delete(blocker);
        Check(Draw(F.RayTracedShadow)[Center].X > 0.95f);
        world.Delete(cube);
        Check(Difference(empty, Draw(F.PBR)) < 0.00001 && device.RayTriangles == 0, "removed meshes");

        var sphere = world.CreateMesh(Primitive.Sphere, material);
        sphere.Transform.Position = new(0, 100, 0);
        sphere.Transform.Scale = new(2);
        material.Tint = Vector4.One;
        foreach (var type in new[] { SurfaceModel.Diffuse, SurfaceModel.Metal })
        {
            material.Surface = type;
            double peak = 0;
            for (int i = 1; i <= 10; i++)
            {
                material.Roughness = i * 0.1f;
                var pbr = Draw(F.PBR);
                // Only the central square lies completely on the sphere. Terrain can produce a brighter glint.
                double maximum = 0;
                for (int y = -42; y <= 42; y++)
                for (int x = -42; x <= 42; x++) maximum = Math.Max(maximum, pbr[Center + y * W + x].X);
                if (i == 3) peak = maximum;
                if (i == 10) Check(peak > maximum);
                if (i == 4) Save("Sphere" + type, pbr);
            }
        }

        Vector4[] Draw(F feature)
        {
            c.DebugFeature = feature;
            frame.Build(world, (float)W / H);
            var pixels = TerrainCases.Settled(device, target, frame);
            Check(pixels.All(p => float.IsFinite(p.LengthSquared()) && p.W == 1), feature.ToString());
            return pixels;
        }
        void Save(string name, Vector4[] values)
        {
            if (directory != null) VisibilityCases.Save(directory, name, values, W, H);
        }
    }

    private static void VerifyEnvironment(SceneRenderer device, FloatRenderTarget target, SceneFrame frame)
    {
        using var read = new RenderReadback(device, 256 * 320 * 8);
        TerrainCases.Settled(device, target, frame, capture: cmd => read.Copy(cmd, device.Landscape!.Environment));
        var atlas = read.Read<Half>();
        Vector3 Texel(int x, int y)
        {
            int offset = 4 * (256 * y + x);
            return new((float)atlas[offset], (float)atlas[offset + 1], (float)atlas[offset + 2]);
        }
        Vector3 Direction(int x, int y, int width)
        {
            float a = ((x + 0.5f) / width - 0.5f) * 2 * MathF.PI;
            float b = (y + 0.5f) / width * 2 * MathF.PI;
            return new(MathF.Sin(a) * MathF.Sin(b), MathF.Cos(b), -MathF.Cos(a) * MathF.Sin(b));
        }

        // Integrate the complete sky with solid-angle weights independently of the GPU's sampling sequence.
        float maxError = 0;
        foreach (int y in new[] { 0, 5, 13, 18, 25, 31 })
        foreach (int x in new[] { 0, 23, 39, 63 })
        {
            var n = Direction(x, y, 64);
            var sum = Vector3.Zero;
            float total = 0;
            for (int j = 0; j < 128; j++)
            for (int i = 0; i < 256; i++)
            {
                float weight = Math.Max(0, Vector3.Dot(n, Direction(i, j, 256))) * MathF.Sin((j + 0.5f) * MathF.PI / 128);
                sum += weight * Texel(i, j);
                total += weight;
            }
            var expected = sum / total;
            float error = Vector3.Distance(expected, Texel(x, 128 + y)) / Math.Max(0.1f, expected.Length());
            maxError = Math.Max(maxError, error);
            Check(error < 0.05f, $"Irradiance [{x},{y}] {expected}, got {Texel(x, 128 + y)}");
        }
        float[] peaks = new float[5];
        for (int i = 0; i < 5; i++)
        for (int y = 160 + 32 * i; y < 192 + 32 * i; y++)
        for (int x = 0; x < 64; x++)
        {
            var specular = Texel(x, y);
            Check(float.IsFinite(specular.Length()) && Vector3.Min(specular, Vector3.Zero) == Vector3.Zero);
            peaks[i] = Math.Max(peaks[i], specular.Length());
        }
        Check(peaks[0] > peaks[4] && peaks[4] > 0);
        for (int y = 128; y < 192; y++)
        for (int x = 64; x < 128; x++)
        {
            var dfg = Texel(x, y);
            Check(dfg.X >= 0 && dfg.Y >= 0 && dfg.X + dfg.Y <= 1.04f, $"DFG {x},{y} {dfg}");
        }
        Console.WriteLine($"[Light] 24 diffuse directions · maximum normalized error {maxError:P2}, specular peaks {peaks[0]:F3} -> {peaks[4]:F3}");
    }

    private static int Soft(Vector4[] pixels) => pixels.Count(p => p.X is > 0 and < 1);
    private static double Difference(Vector4[] a, Vector4[] b) => a.Zip(b, (x, y) => (double)Vector4.Distance(x, y)).Average();

    // Analytic result for a normal-incidence viewer looking at the front of a flat reference surface.
    private static double Response(double roughness, bool metal, double color)
    {
        double nl = Math.Cos(1.12 * Math.Sin((17.2 - 6) * Math.PI / 12));
        double half = Math.Sqrt((nl + 1) / 2);
        double alpha2 = Math.Pow(Math.Max(0.002, roughness * roughness), 2);
        double fresnel = (metal ? color : 0.04) + (1 - (metal ? color : 0.04)) * Math.Pow(1 - half, 5);
        double distribution = alpha2 / (Math.PI * Math.Pow(1 + half * half * (alpha2 - 1), 2));
        double masking = 2 * nl / (nl + Math.Sqrt(nl * nl + alpha2 * (1 - nl * nl)));
        return (metal ? 0 : nl * (1 - fresnel) * color / Math.PI) + masking * distribution * fresnel / 4;
    }
}
