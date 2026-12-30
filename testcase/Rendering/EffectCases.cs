using System.Numerics;
using Toy3D.Rendering;
using Toy3D.Scenes;
using static Tests;
using static CoastFixture;
using F = Toy3D.Scenes.RenderFeature;

internal static class EffectCases
{
    public static void Run(string? directory)
    {
        using var f = new CoastFixture(directory);
        var fx = f.Coast.Effects!;
        fx.Smoke = fx.Spray = false;
        fx.Emitter = new(0, 45, 0);
        fx.EmberCount = 1;
        fx.Wind = Vector2.Zero;
        fx.TrailLifetime = 0.36f;
        f.Camera.Position = new(0, 46, 4);
        f.Camera.Rotation = Quaternion.Identity;
        f.World.StartSeconds = 4;
        Ribbon(f);
        fx.Embers = false;
        Fields(f);
        Dissolve(f);
    }

    private static void Ribbon(CoastFixture f)
    {
        var fx = f.Coast.Effects!;
        fx.Trails = true;
        using var capture = new RenderReadback(f.Device, 8 * 3 * 16);
        Vector4[] Corners(float width)
        {
            fx.RibbonWidth = width;
            var image = f.Draw(F.Ribbon, capture: cmd => capture.Copy(cmd, f.Device.Landscape!.ParticleBuffer, 116736 * 16));
            if (width > 0.1f) f.Save("RibbonSingle", image);
            var uv = image.Where(p => p.Z > 0).ToArray();
            Check(uv.Length > 20 && uv.All(p => p.X is >= 0 and <= 1 && p.Y is >= 0 and <= 1));
            Check(uv.Min(p => p.X) < 0.18f && uv.Max(p => p.X) > 0.8 && uv.Max(p => p.Y) > 0.7);
            var points = capture.Read<Vector4>();
            for (int i = 0; i < 8; i++)
            {
                int j = i * 3;
                Check(points[j + 2].X > 0 && points[j + 2].W > 0);
                if (i == 7) break;
                Check(Vector4.Distance(points[j+1],points[j+3]) < 0.001f, $"Join {i} [{points[j+1]}] vs [{points[j+3]}]");
                Check(points[j+2].Z == points[j+5].X && points[j+2].W == points[j+5].Y);
            }
            return points;
        }

        var small = Corners(0.08f);
        var wide = Corners(0.16f);
        static float Width(Vector4 pair, Vector4 q)
        {
            // Unproject the endpoints before comparing world-space width at different depths.
            var a = new Vector3((pair.X - 256.5f) / q.X, (pair.Y - 144.5f) / q.X, 0);
            var b = new Vector3((pair.Z - 256.5f) / q.Y, (pair.W - 144.5f) / q.Y, 0);
            return Vector3.Distance(a, b);
        }
        for (int i = 0; i < 24; i += 3)
            Check(Math.Abs(Width(wide[i], wide[i+2]) / Width(small[i], small[i+2]) - 2) < 0.002);

        var lens = f.Coast.Lens!;
        lens.Orthographic = true;
        lens.Height = 4;
        var parallel = Corners(0.09f);
        var head = parallel[0];
        float width = Vector2.Distance(new(head.X, head.Y), new(head.Z, head.W)) * lens.Height / f.H;
        Check(Math.Abs(width - 0.09f) < 0.0001f);
        f.Camera.Position += Vector3.UnitZ * 10;
        var further = Corners(0.09f);
        for (int i = 0; i < 24; i += 3)
        {
            Check(Vector4.Distance(parallel[i], further[i]) < 0.001f);
            Check(Math.Abs(1/further[i+2].X - 1/parallel[i+2].X - 10) < 0.0001f);
        }
        lens.Orthographic = false;

        // Isolate the head sprite. Center the camera on the analytic emitter position.
        var first = new CoastParticles().Animate(f.World.Seconds, fx.Wind, default, fx.Emitter, 1, fx.TrailLifetime)[0];
        var center = new Vector3(first.X, first.Y, first.Z);
        f.Camera.Position = center + Vector3.UnitZ*4;
        f.World.SetFeature(F.Ribbon, false);
        fx.Trails = false;
        fx.SoftDistance = 0.5f;
        var plane = f.Scene.CreateMesh(Primitive.Cube, f.Scene.CreateMaterial("Depth stop"));
        plane.Transform.Scale = new(3, 3, 1);
        double maximum = 0;
        for (int i = -1; i <= 22; i++)
        {
            float t = i / 20f;
            plane.Transform.Position = center - Vector3.UnitZ * (0.5f + fx.SoftDistance*t);
            var pixel = f.Draw(F.SoftParticle)[f.Center];
            if (i < 0)
            {
                Check(pixel == Vector4.UnitW, $"Occluded sprite {pixel}");
                continue;
            }
            t = Math.Clamp(t, 0, 1);
            maximum = Math.Max(maximum, Math.Abs(pixel.Y - t*t*(3-2*t)));
            if (i > 0) Check(pixel.Z > 0.99f && Math.Abs(pixel.X + pixel.Y - 1) < 0.001);
        }
        Console.WriteLine($"[Check] Soft sprite max fade error {maximum:F6}");
        Check(maximum < 0.005);
        f.Scene.Delete(plane);
        f.World.SetFeature(F.Ribbon, true);
    }

    private static void Fields(CoastFixture f)
    {
        var fx = f.Coast.Effects!;
        f.Camera.Position = new(0, 100, 4);
        fx.DistortionSource = new(0, 100, 0);
        fx.DistortionRadius = 0.5f;
        fx.Distortion = 0.2f;
        var weak = f.Draw(F.Distortion);
        fx.Distortion = 0.4f;
        var strong = f.Draw(F.Distortion);
        Check(weak.Any(p => p.Z > 0.2f) && weak[0] == Vector4.UnitW);
        Check(weak.Zip(strong, (a,b) => Math.Abs(a.Z*2-b.Z)).Max() < 0.002);
        var stop = f.Scene.CreateMesh(Primitive.Cube, f.Scene.CreateMaterial("Distortion stop"));
        stop.Transform.Position = new(0, 100, 2);
        stop.Transform.Scale = new(3, 3, 1);
        Check(f.Draw(F.Distortion).All(p => p == Vector4.UnitW));
        f.Scene.Delete(stop);
        fx.DistortionSource = new(0, 100, 6);
        Check(f.Draw(F.Distortion).All(p => p == Vector4.UnitW));
        fx.DistortionSource = new(0, 100, 0);
        f.Camera.Position += Vector3.UnitX * (4 * MathF.Tan(float.DegreesToRadians(f.Coast.Lens!.FieldOfViewDegrees) / 2) * f.W / f.H);
        var edge = f.Draw(F.Distortion);
        Check(edge.Where((_,i) => i%f.W == 0).Any(p => p.Z > 0.01f));
        Check(edge.Where((_,i) => i%f.W == f.W-1).All(p => p == Vector4.UnitW));
        f.Draw();
        f.Camera.Position = new(0, 100, 4);

        var noise = f.Draw(F.Noise);
        Check(noise.All(p => p.X is >= 0 and <= 1));
        int original = f.World.Seed;
        f.World.Seed += 37;
        Check(Difference(noise, f.Draw(F.Noise)) > 0.05);
        f.World.Seed = original;
        Check(Difference(noise, f.Draw(F.Noise)) == 0);
        fx.NoiseFrequency = 2;
        var higher = f.Draw(F.Noise);
        double Slope(Vector4[] data) => data.Skip(1).Zip(data, (p,q) => Math.Abs(p.X-q.X))
            .Where((_,i) => (i+1)%f.W != 0).Average();
        Check(Slope(noise) < 0.04 && Slope(higher) > 1.6*Slope(noise));
        fx.NoiseFrequency = 1;
        fx.FlowSpeed = 0.25f;
        var flow = f.Draw(F.FlowMap);
        var atlas = CoastParticles.BakeAtlas(f.World.Seed);
        Vector4 Texel(int x, int y) => atlas[16*1024 + (y&63)*64 + (x&63)];
        for (int i = 0; i < flow.Length; i += 331)
        {
            float u = (i%f.W+0.5f)*64/f.W, v = (i/f.W+0.5f)*64/f.H;
            int x = (int)u, y = (int)v;
            var value = Vector4.Lerp(Vector4.Lerp(Texel(x,y), Texel(x+1,y), u-x),
                Vector4.Lerp(Texel(x,y+1), Texel(x+1,y+1), u-x), v-y);
            Check(Math.Abs(flow[i].X*2-1-value.X) < 0.0012 && Math.Abs(flow[i].Y*2-1-value.Y) < 0.0012);
        }
        f.World.StartSeconds = 3.9999f;
        Check(Difference(f.Draw(F.FlowMap), flow) < 0.001);
        f.World.StartSeconds = 5;
        var moving = f.Draw(F.FlowMap);
        Check(Difference(moving, flow) > 0.01);
        f.World.StartSeconds = 8;
        Check(Difference(f.Draw(F.FlowMap), flow) == 0);
        fx.FlowSpeed = -0.25f;
        f.World.StartSeconds = 3;
        Check(Difference(f.Draw(F.FlowMap), moving) == 0);
        Console.WriteLine($"[Check] Noise mean horizontal difference {Slope(noise):F5} -> {Slope(higher):F5}");
    }

    private static void Dissolve(CoastFixture f)
    {
        var sky = f.Coast.Sky;
        sky.Azimuth = 180;
        sky.Hour = 17.2f;
        var surface = f.Scene.CreateMesh(Primitive.Cube, f.Scene.CreateMaterial("Receiver"));
        surface.Transform.Position = new(0, 100, 0);
        surface.Transform.Scale = new(3, 3, 1);
        var material = f.Scene.CreateMaterial("Dissolving card");
        var block = f.Scene.CreateMesh(Primitive.Cube, material);
        block.Transform.Position = new(0, 100 + MathF.Tan(1.12f * MathF.Sin(11.2f * MathF.PI / 12)) * 6, 6.5f);
        block.Transform.Scale = new(2);
        foreach (var method in new[] { F.PCF, F.RayTracedShadow })
        {
            if (method == F.RayTracedShadow && !f.Device.SupportsPathTracing) continue;
            double previous = 0;
            foreach (float threshold in new[] { 0f, 0.38f, 0.56f, 0.72f, 1f })
            {
                material.Dissolve = threshold;
                var image = f.Draw(method);
                double coverage = image.Skip(f.Center-65).Take(131).Average(p => p.X);
                Check(coverage >= previous - 0.001, $"shadow visibility {method} {coverage} < {previous}");
                if (threshold == 0) Check(coverage < 0.05);
                if (threshold == 1) Check(coverage > 0.99);
                if (threshold == 0.56f) Check(coverage is > 0 and < 1);
                previous = coverage;
            }
            f.World.SetFeature(F.Dissolve, false);
            Check(f.Draw(method)[f.Center].X < 0.1);
            f.World.SetFeature(F.Dissolve, true);
        }
        f.Scene.Delete(surface);
        block.Transform.Position = new(0, 100, 0);
        var absent = f.Draw(F.Dissolve);
        Check(absent.All(p => p == Vector4.UnitW));
        material.Dissolve = 0;
        int visible = f.Draw(F.Dissolve).Count(p => p.Y > 0);
        Check(visible > 1000);
        material.Dissolve = 0.5f;
        var half = f.Draw(F.Dissolve);
        int count = half.Count(p => p.Y > 0);
        Check(count > 0 && count < visible && half.All(p => p.Y == 0 || p.Y >= 0.499f));
        f.Save("MaterialDissolve", half);
        material.Transparent = true;
        Check(f.Draw(F.OIT).Any(p => p.X > 0.1f));
        material.Dissolve = 1;
        Check(f.Draw(F.OIT).All(p => p.X == 0));
    }
}
