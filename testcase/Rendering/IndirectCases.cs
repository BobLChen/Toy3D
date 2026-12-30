using System.Numerics;
using Toy3D.Scenes;
using static CoastFixture;
using static Tests;
using F = Toy3D.Scenes.RenderFeature;

internal static class IndirectCases
{
    public static void Baseline()
    {
        // Select the actual minimum feature set at VkDevice creation. No ray or mesh shader extensions are enabled.
        using var f = new CoastFixture(null, 321, 181, "triangle");
        var light = f.Coast.Lighting;
        light.Shadows = ShadowFilter.RayTraced;
        light.Occlusion = AmbientOcclusion.RayTraced;
        light.RayGI = true;
        var image = f.Draw();
        Check(!f.Device.SupportsPathTracing && !f.Device.MeshShading && !f.Device.VariableRateShading);
        Check(f.Device.ActiveCoast is { HardwareRays: false, Shadows: ShadowFilter.PCSS, Occlusion: AmbientOcclusion.GTAO });
        Check(f.Device.RayTriangles == 0);
        light.Shadows = ShadowFilter.PCSS;
        light.Occlusion = AmbientOcclusion.GTAO;
        light.RayGI = false;
        Check(Difference(image, f.Draw()) < 0.0001);
        Check(f.Draw(F.RayTracing).All(p => p == Vector4.UnitW));
        Check(Difference(f.Draw(F.RTAO), f.Draw(F.GTAO)) < 0.0001);
        Check(Difference(f.Draw(F.RayTracedShadow), f.Draw(F.PCSS)) < 0.0001);
        f.Coast.Film.Reconstruction = Reconstruction.DLSS;
        f.Draw();
        Check(!f.Device.DlssActive && f.Device.ActiveCoast is { Active: Reconstruction.TAAU });
        f.World.SetFeature(F.TAAU, false);
        f.Draw();
        Check(f.Device.ActiveCoast is { Active: Reconstruction.Spatial });
    }

    public static void Run(string? directory)
    {
        using var f = new CoastFixture(directory);
        f.World.SetFeature(F.PCG, false);
        f.World.SetFeature(F.WorldStreaming, false);
        f.Coast.Sky.Azimuth = 0;
        f.Coast.Sky.Hour = 17.2f;
        f.Camera.Position = new(0, 150, 4);
        f.Camera.Rotation = Quaternion.Identity;
        var lighting = f.Coast.Lighting;
        lighting.EnvironmentLight = false;
        lighting.OcclusionRadius = 2;
        lighting.DiffuseBounces = 1;
        var receiver = f.Scene.CreateMaterial("Diffuse receiver");
        var ground = f.Scene.CreateMesh(Primitive.Cube, receiver);
        ground.Transform.Position = new(0, 150, -0.5f);
        ground.Transform.Scale = new(16, 16, 1);
        var material = f.Scene.CreateMaterial("Wall");
        var wall = f.Scene.CreateMesh(Primitive.Cube, material);
        wall.Transform.Scale = new(0.2f, 12, 0.85f);
        wall.Transform.Position = new(0.45f, 150, 0.425f);
        Occlusion(f);
        material.Emission = new(4, 0, 0);
        var field = f.Draw(F.SSGI);
        f.Save("ScreenBounce", field);
        double Red(Vector4[] image) => Enumerable.Range(-24,49).Average(y => (double)image[f.Center+y*f.W].X);
        double visible = Red(field);
        Check(visible > 0.05 && field[f.Center].Y < 0.001 && field[f.Center].Z < 0.001);
        var stop = f.Scene.CreateMesh(Primitive.Cube, f.Scene.CreateMaterial("Unlit blocker"));
        stop.Transform.Position = new(0.17f, 150, 0.65f);
        stop.Transform.Scale = new(0.11f, 8, 1.3f);
        double screened = Red(f.Draw(F.SSGI));
        Console.WriteLine($"[Check] SSGI emitter visibility {visible:F5} -> {screened:F5}");
        Check(screened < visible * 0.15);
        f.Scene.Delete(stop);
        wall.Transform.Position += Vector3.UnitX * 6;
        Check(Red(f.Draw(F.SSGI)) < 0.001);
        wall.Transform.Position -= Vector3.UnitX * 6;
        if (f.Device.SupportsPathTracing)
        {
            var red = f.Draw(F.GI);
            f.Save("RayBounce", red);
            var renderer = f.Device.Landscape!;
            int count = renderer.AccelerationBuilds;
            int refits = renderer.AccelerationRefits;
            ulong handle = renderer.RayStructure;
            Check(Red(red) > 0.2);
            Check(Difference(red, f.Draw(F.GI)) < 0.0001 && !renderer.HistoryReset);
            double Deviation(Vector4[] image)
            {
                double mean = Red(image);
                return Math.Sqrt(Enumerable.Range(-24,49).Average(y => Math.Pow(image[f.Center+y*f.W].X-mean, 2)));
            }
            lighting.DenoiseIndirect = false;
            var raw = f.Draw(F.GI);
            Console.WriteLine($"[Check] GI standard deviation {Deviation(raw):F5} -> {Deviation(red):F5}");
            Check(renderer.HistoryReset && Deviation(red) < 0.75 * Deviation(raw));
            Check(Math.Abs(Red(raw)-Red(red)) < 0.25 * Red(raw));
            lighting.DenoiseIndirect = true;
            material.Emission = new(0, 0, 3);
            var blue = f.Draw(F.GI);
            Check(renderer.HistoryReset && Red(blue) < 0.0001 && blue[f.Center].Z > 0.05);
            material.Dissolve = 1;
            Check(f.Draw(F.GI)[f.Center].Z < 0.001);
            Check(renderer.AccelerationBuilds == count && renderer.AccelerationRefits == refits &&
                renderer.RayVertexUploadBytes == 0, "Material edits rebuilt geometry");
            material.Dissolve = 0;
            var start = wall.Transform.Position;
            ulong bytes = renderer.BufferBytes;
            for (int i = 0; i < 66; i++)
            {
                bool away = i % 2 == 0;
                wall.Transform.Position = away ? start + Vector3.UnitX * 50 : start;
                float intensity = f.Draw(F.GI)[f.Center].Z;
                Check(away ? intensity < 0.001 : intensity > 0.05);
                Check(renderer.RayStructure == handle && renderer.BufferBytes == bytes);
                Check(renderer.RayVertexUploadBytes == 36 * 16, "Unchanged vertex data uploaded");
            }
            Check(renderer.AccelerationBuilds == count+1 && renderer.AccelerationRefits == refits+65);
            Console.WriteLine($"[Check] 66 moves, {renderer.AccelerationRefits-refits} refits, one in-place rebuild, {renderer.RayVertexUploadBytes} bytes/move");
            var stable = f.Draw(F.GI);
            Check(renderer.RayVertexUploadBytes == 0 && Difference(blue,stable) < 0.0001);
            for (int i = 0; i < 4; i++)
            {
                f.World.SetFeature(F.RayTracing, false);
                Check(f.Draw(F.GI)[f.Center] == Vector4.UnitW && f.Device.RayTriangles == 0);
                f.World.SetFeature(F.RayTracing, true);
                Check(f.Draw(F.GI)[f.Center].Z > 0.05 && f.Device.RayTriangles > 0);
            }
            Check(renderer.AccelerationBuilds == count+5);
        }
        f.Scene.Delete(wall);
        f.Scene.Delete(ground);
        Reflections(f);
        Cascades(f);
    }

    private static void Occlusion(CoastFixture f)
    {
        // A perpendicular wall at x = 0.35. Cosine-weighted visibility is the unoccluded area on the unit disk.
        double Reference(double distance, double height, double radius)
        {
            const int n = 8192;
            double area = 0;
            for (int i = 0; i < n; i++)
            {
                double x = (i + 0.5)/n;
                if (x * radius < distance) continue;
                double y = Math.Sqrt(1-x*x);
                double arc = Math.Sqrt(Math.Max(0,1-x*x*(1 + height*height/(distance*distance))));
                area += 2*(y-arc);
            }
            return 1-area/(n*Math.PI);
        }
        double Mean(Vector4[] image) => Enumerable.Range(-32,65).Average(y => image[f.Center + y*f.W].X);
        var gtao = f.Draw(F.GTAO);
        double reference = Reference(0.35, 0.85, 2);
        f.Save("GtaoCorner", gtao);
        Console.WriteLine($"[Check] GTAO corner {Mean(gtao):F5}, reference {reference:F5}");
        Check(Math.Abs(Mean(gtao)-reference) < 0.06 && gtao[f.Center-90].X > gtao[f.Center].X);
        if (!f.Device.SupportsPathTracing) return;
        double error = 0;
        foreach (int samples in new[] {1,4,16,32})
        {
            f.Coast.Lighting.OcclusionSamples = samples;
            var ao = f.Draw(F.RTAO);
            double referenceRay = Reference(0.35, 0.85-0.021, 2);
            double rms = Math.Sqrt(Enumerable.Range(-32,65).Average(y => Math.Pow(ao[f.Center+y*f.W].X-referenceRay, 2)));
            Console.WriteLine($"[Check] RTAO {samples} samples, mean {Mean(ao):F5}, reference {referenceRay:F5}, RMS {rms:F5}");
            if (samples == 1) error = rms;
            if (samples == 32) Check(rms < 0.035 && rms < error*0.5);
        }
        f.Coast.Lighting.OcclusionRadius = 0.25f;
        Check(Mean(f.Draw(F.RTAO)) > 0.999);
        f.Coast.Lighting.OcclusionRadius = 2;
        f.Coast.Lighting.OcclusionSamples = 4;
    }

    private static void Reflections(CoastFixture f)
    {
        var material = f.Scene.CreateMaterial("Reflection plane");
        material.Surface = SurfaceModel.Metal;
        material.Roughness = 0.1f;
        var mirror = f.Scene.CreateMesh(Primitive.Cube, material);
        mirror.Transform.Position = new(0, 150, 0);
        mirror.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI/4);
        mirror.Transform.Scale = new(1.1f, 3, 0.04f);
        var red = f.Scene.CreateMaterial("Red emitter");
        red.Emission = new(3, 0, 0);
        var objectNode = f.Scene.CreateMesh(Primitive.Cube, red);
        objectNode.Transform.Position = new(1.6f, 150, 0);
        objectNode.Transform.Scale = new(0.8f, 2, 1);
        var frame = f.Draw(F.SSR);
        f.Save("ReflectedCard", frame);
        var hit = frame[f.Center];
        Check(hit.X > 2.9 && hit.Y+hit.Z < 0.001, $"Screen ray missed {hit}");
        f.World.SetFeature(F.HiZ, false);
        Check(Vector4.Distance(hit, f.Draw(F.SSR)[f.Center]) < 0.002);
        f.World.SetFeature(F.HiZ, true);
        material.Roughness = 0.46f;
        float rough = f.Draw(F.SSR)[f.Center].X;
        Check(rough > 0 && rough < hit.X);
        material.Roughness = 0.7f;
        Check(f.Draw(F.SSR)[f.Center].X == 0);
        material.Roughness = 0.1f;
        objectNode.Transform.Position += Vector3.UnitZ * 0.85f;
        f.Coast.Lighting.ReflectionThickness = 0.01f;
        Check(f.Draw(F.SSR)[f.Center].X == 0, "Reflection leaked through the depth discontinuity");
        f.Coast.Lighting.ReflectionThickness = 0.21f;
        objectNode.Transform.Position = new(7, 150, 0);
        Check(f.Draw(F.SSR)[f.Center].X == 0);
        f.Coast.Lighting.EnvironmentLight = true;
        Check(f.Draw(F.IBL)[f.Center].X > 0);
        f.Scene.Delete(objectNode);
        f.Scene.Delete(mirror);
    }

    private static void Cascades(CoastFixture f)
    {
        var sky = f.Coast.Sky;
        sky.Azimuth = 168;
        sky.Hour = 18;
        var mat = f.Scene.CreateMaterial("Cascade receiver");
        var ground = f.Scene.CreateMesh(Primitive.Cube, mat);
        ground.Transform.Scale = new(500, 250, 1);
        ground.Transform.Position = new(0, 150, 4-189.5f);
        var chart = f.Draw(F.CSM);
        f.Save("CascadeChart", chart);
        static float Fade(float x)
        {
            float u = Math.Clamp((x-0.8f)/0.17f,0,1);
            return u*u*(3-2*u);
        }
        float error = 0;
        for (int i = 0; i <= 200; i++)
        {
            float x = 189 * (2f*i/f.W) / f.Frame.Camera.Projection.M11;
            float a = Fade(x/24), b = Fade(x/90);
            var expected = new Vector3(1-a,a-b,b);
            var p = chart[f.Center+i];
            var actual = new Vector3(p.X,p.Y,p.Z) / (p.X+p.Y+p.Z);
            error = Math.Max(error,Vector3.Distance(actual,expected));
        }
        Console.WriteLine($"[Check] Cascade transition maximum error {error:F5}");
        Check(error < 0.018);
        f.Camera.Position += Vector3.UnitX*0.003f;
        Check(Difference(chart,f.Draw(F.CSM)) < 0.0001);
        f.Camera.Position -= Vector3.UnitX*0.003f;
        f.World.SetFeature(F.CSM, false);
        var noSplit = f.Draw(F.CSM)[f.Center];
        Check(noSplit.X + noSplit.Y == 0 && noSplit.Z > 0);
        f.World.SetFeature(F.CSM, true);
        if (!f.Device.SupportsPathTracing) return;
        sky.Azimuth = 180;
        sky.Hour = 17.2f;
        f.Coast.Lighting.SunRadius = 0.001f;
        f.Coast.Lighting.FilterRadius = 0.5f;
        var caster = f.Scene.CreateMesh(Primitive.Cube, mat);
        caster.Transform.Scale = new(3, 1.5f, 1);
        float height = 6*MathF.Tan(1.12f*MathF.Sin(11.2f*MathF.PI/12));
        foreach (var distance in new[] { 6, 67, 71, 77, 81, 86, 105 })
        {
            ground.Transform.Position = new(0,150,3.5f-distance);
            caster.Transform.Position = new(0,150+height,10-distance);
            var blocked = f.Draw(F.RayTracedShadow)[f.Center].X;
            caster.Transform.Position += Vector3.UnitX*5;
            var clear = f.Draw(F.RayTracedShadow)[f.Center].X;
            Check(blocked < 0.12f && clear > 0.98f, $"Shadow at {distance} m {blocked}, clear {clear}");
        }
    }
}
