using System.Numerics;
using Toy3D.Rendering;
using Toy3D.Scenes;
using static Tests;
using static CoastFixture;
using F = Toy3D.Scenes.RenderFeature;

internal static class ParticleCases
{
    public static void Cpu()
    {
        var history = new ParticleTrail();
        for (int i = 0; i < 720; i++)
        {
            float t = i / 120f;
            history.Push(new(t, MathF.Sin(t), 0), t, 0.36f);
            Check(history.Count is >= 1 and <= 9 && history.Time(0) == t);
            for (int k = 1; k < history.Count; k++)
                Check(history.Time(k - 1) > history.Time(k) && t - history.Time(k) <= 0.36f);
        }
        history.Push(new(30, 0, 0), 6, 0.36f);
        Check(history.Count == 1);
        history.Push(new(30, 0, 0), 7, 0.36f);
        Check(history.Count == 1);
        history.Push(new(30, 0, 0), 1, 0.36f);
        Check(history.Count == 1);
        Reject<ArgumentException>(() => history.Push(new(float.NaN), 1, 1));
        Reject<ArgumentException>(() => history.Push(Vector3.Zero, 2, 0));
        var fast = new CoastParticles();
        var slow = new CoastParticles();
        for (int k = 0; k <= 200; k++)
        {
            float t = k / 60f;
            var a = fast.Animate(t, Vector2.UnitX, Vector3.Zero);
            if (k % 4 != 0) continue;
            var b = slow.Animate(t, Vector2.UnitX, Vector3.Zero);
            for (int j = 0; j < a.Length; j += 16) Check(a[j] == b[j], "emitter time step");
        }
        Check(fast.Animate(4, Vector2.Zero, Vector3.Zero, Vector3.Zero, 500, 0.1f).Length == 128 * 2 * 8);
        Check(fast.Animate(4, Vector2.Zero, Vector3.Zero, Vector3.Zero, 0, 0.1f).Length == 0);
        var atlas = CoastParticles.BakeAtlas(73);
        Check(atlas.SequenceEqual(CoastParticles.BakeAtlas(73)) && !atlas.SequenceEqual(CoastParticles.BakeAtlas(1)));
        Check(atlas.Take(16 * 1024).All(p => p.W is >= 0 and <= 1));
        Check(atlas.Skip(15 * 1024).Take(1024).All(p => p.W == 0));
        var field = CoastParticles.BakeField();
        Check(field.Length == 4096 && field.All(v => float.IsFinite(v.Length()) && v.Length() <= 1.733f));
        for (int i = 0; i < 4096; i++)
        {
            var x = field[(i & ~15) + ((i + 1) & 15)];
            var y = field[(i & ~240) + ((i + 16) & 240)];
            var z = field[(i + 256) & 4095];
            Check(field[i].X == x.X && field[i].Y == y.Y && field[i].Z == z.Z);
        }
    }

    public static void Gpu(string? directory)
    {
        using var f = new CoastFixture(directory);
        var fx = f.Coast.Effects!;
        var sky = f.Coast.Sky;
        sky.Weather = Weather.Rain;
        sky.Intensity = 1;
        fx.Dissolve = 0.45f;
        fx.EmberCount = 128;
        fx.RibbonWidth = 0.09f;
        var world = f.World;
        f.Save("Beauty", f.Draw());
        foreach (var feature in new[] { F.GPUParticle, F.ComputeParticles, F.SoftParticle, F.Flipbook, F.Distortion,
            F.Dissolve, F.FlowMap, F.Noise, F.FluidSimulation, F.VectorField, F.OIT, F.CPUParticle, F.Ribbon, F.Trail })
        {
            if (feature == F.CPUParticle)
            {
                fx.Emitter = new(0, 45, 0);
                fx.Wind = Vector2.Zero;
                f.Camera.Position = new(0, 46, 4);
                f.Camera.Rotation = Quaternion.Identity;
                f.Tick(1);
            }
            var view = f.Draw(feature);
            f.Save(feature.ToString(), view);
            Check(view.Any(p => p.X + p.Y + p.Z > 0.00001f), $"{feature} empty");
            world.SetFeature(feature, false);
            var disabled = f.Draw(feature);
            Check(disabled.All(p => p.X + p.Y + p.Z == 0), $"{feature} residual");
            world.SetFeature(feature, true);
        }
        Fluid(f);
        fx.Smoke = false;
        fx.Dissolve = 0;
        sky.Weather = Weather.Clear;
        fx.Spray = false;
        f.Camera.Position = new(0, 46, 26);
        var first = f.Draw(F.OIT);
        var renderer = f.Device.Landscape!;
        Console.WriteLine($"[Check] {renderer.ActiveSprites} projected · {renderer.BusiestTile} in the busiest tile");
        Check(renderer.ActiveSprites is > 96 and <= 1024 && renderer.BusiestTile > 96);
        Check(Difference(first, f.Draw(F.OIT)) == 0, "unstable tile order");
        Check(first.Any(p => p.Z >= 0.999f));
        fx.EmberCount = 0;
        Check(f.Draw(F.OIT).All(p => p.X + p.Y + p.Z == 0));
        Check(renderer.ActiveSprites == 0 && renderer.BusiestTile == 0);
        sky.Weather = Weather.Rain;
        using var particles = new RenderReadback(f.Device, 8192 * 32);
        Vector4[] Simulation()
        {
            f.Draw(F.ComputeParticles, capture: cmd => particles.Copy(cmd, renderer.ParticleBuffer, 65536 * 16));
            return particles.Read<Vector4>();
        }
        var initial = Simulation();
        Check(initial.SequenceEqual(Simulation()));
        f.Draw(F.GPUParticle);
        Check(initial.SequenceEqual(Simulation()), "inspection must not restart GPU simulation");
        f.Tick(1.0 / 60);
        var evolved = Simulation();
        Check(!evolved.SequenceEqual(initial));
        for (int i = 2048; i < evolved.Length; i += 2)
        {
            Check(evolved[i].W is >= 0 and <= 1 && evolved[i + 1].W > 0 && float.IsFinite(evolved[i].Length()));
            if (initial[i].Y > 35 && initial[i].W < 0.95f) Check(evolved[i].Y < initial[i].Y);
        }
        sky.Weather = Weather.Clear;
        Transparency(f);
    }

    private static void Fluid(CoastFixture f)
    {
        using var capture = new RenderReadback(f.Device, 4 * 128 * 128 * 16);
        Vector4[] Read()
        {
            f.Draw(F.FluidSimulation, capture: cmd => capture.Copy(cmd, f.Device.Landscape!.ParticleBuffer));
            return capture.Read<Vector4>();
        }
        var values = Read();
        Check(values.SequenceEqual(Read()), "paused smoke");
        f.Draw(F.VectorField);
        Check(values.SequenceEqual(Read()), "inspection must not restart smoke");
        for (int step = 0; step < 12; step++)
        {
            f.Tick(1.0 / 60);
            values = Read();
            double before = 0, after = 0;
            for (int i = 0; i < 128 * 128; i++)
            {
                var v = values[i];
                Check(float.IsFinite(v.Length()) && v.Z is >= 0 and <= 1);
                if (i % 128 is 0 or 127 || i / 128 is 0 or 127) { Check(v == Vector4.Zero); continue; }
                float divergence = v.X - values[i - 1].X + v.Y - values[i - 128].Y;
                float original = values[32768 + i].Y;
                before += original * original;
                after += divergence * divergence;
            }
            if (step == 11) Console.WriteLine($"[Check] Fluid divergence L2 · {Math.Sqrt(before):F3} -> {Math.Sqrt(after):F3}");
            Check(after < before, $"divergence at {step} · {after} vs {before}");
        }
    }

    private static void Transparency(CoastFixture f)
    {
        var scene = f.Scene;
        f.Camera.Position = new(0, 100, 4);
        var red = scene.CreateMaterial("Red layer");
        var blue = scene.CreateMaterial("Blue layer");
        red.Transparent = blue.Transparent = true;
        red.Emission = blue.Emission = new(0.85f);
        red.Tint = new(1, 0, 0, 0.25f);
        blue.Tint = new(0, 0, 1, 0.5f);
        var a = scene.CreateMesh(Primitive.Triangle, red);
        var b = scene.CreateMesh(Primitive.Triangle, blue);
        a.Transform.Scale = b.Transform.Scale = new(3);
        a.Transform.Position = b.Transform.Position = new(0, 100, 0);
        var first = f.Draw(F.OIT);
        f.Save("Layers", first);
        Check(Math.Abs(first[f.Center].X - 0.625f) < 0.001, $"coverage {first[f.Center]}");
        Check(f.Frame.TransparentBatches.Sum(batch => batch.Count) == 2);
        var frame = f.Draw();
        a.Get<MeshRenderer>()!.Material = blue;
        b.Get<MeshRenderer>()!.Material = red;
        Check(Difference(frame, f.Draw()) < 0.00001, "weighted order");
        f.World.SetFeature(F.OIT, false);
        var sorted = f.Draw();
        a.Get<MeshRenderer>()!.Material = red;
        b.Get<MeshRenderer>()!.Material = blue;
        Check(Difference(sorted, f.Draw()) > 0.0001, "ordinary alpha order");
        f.World.SetFeature(F.OIT, true);
        var blocker = scene.CreateMesh(Primitive.Cube, scene.CreateMaterial("Opaque blocker"));
        blocker.Transform.Position = new(0, 100, 1.5f);
        Check(f.Draw(F.OIT)[f.Center].X == 0, "transparent behind solid");
        scene.Delete(blocker);
        scene.Delete(b);
        Check(Math.Abs(f.Draw(F.OIT)[f.Center].X - 0.25f) < 0.001);
        scene.Delete(a);
        Check(f.Draw(F.OIT)[f.Center].X == 0);
    }
}
