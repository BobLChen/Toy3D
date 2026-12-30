using System.Numerics;
using Toy3D.Scenes;
using static Tests;
using static CoastFixture;
using F = Toy3D.Scenes.RenderFeature;

internal static class OceanCases
{
    private const int Side = 128, Count = Side * Side;

    public static void Run(string? directory)
    {
        using var f = new CoastFixture(directory);
        using var waves = new RenderReadback(f.Device, Count * 16);
        var sea = f.Coast.Ocean!;
        var fx = f.Coast.Effects!;
        sea.Swell = 1;
        var reference = f.Draw();
        f.Save("Beauty", reference);
        foreach (var feature in new[] { F.FFTOcean, F.GerstnerWave, F.Foam, F.Underwater })
        {
            var view = f.Draw(feature);
            f.Save(feature.ToString(), view);
            Check(view.Any(p => p.X + p.Y + p.Z > 0.001f));
            f.World.SetFeature(feature, false);
            var disabled = f.Draw(feature);
            Check(disabled.All(p => p.X + p.Y + p.Z == 0), $"disable {feature}");
            f.World.SetFeature(feature, true);
        }
        var spectrum = Read(false);
        Fourier(spectrum);
        Check(spectrum.SequenceEqual(Read(false)));
        f.Tick(0.075);
        var later = Read(false);
        Check(!later.SequenceEqual(spectrum));
        Fourier(later);
        Check(later.Max(v => v.X) > 0.01f);
        foreach (var steepness in new[] { 0f, 1f, 2f })
        {
            sea.WaveSteepness = steepness;
            var values = f.Draw(F.GerstnerWave);
            float maximum = 0;
            for (int i = 0; i < 49; i++)
            {
                int x = (i * 101 + 17) % f.W;
                int y = (i * 73 + 11) % f.H;
                var point = new Vector2(((x + 0.5f) / f.W - 0.5f) * 48, ((y + 0.5f) / f.H - 0.5f) * 48);
                float Height(Vector2 p) => Gerstner(p, f.World.Seconds, steepness);
                const float epsilon = 0.0025f;
                float Gradient(Vector2 axis) => (Height(point + epsilon * axis) - Height(point - epsilon * axis)) / (2 * epsilon);
                Vector3 expected = new(Height(point), Gradient(Vector2.UnitX), Gradient(Vector2.UnitY));
                var encoded = values[x + f.W * y];
                Vector3 actual = (new Vector3(encoded.X, encoded.Y, encoded.Z) - new Vector3(0.5f));
                maximum = Math.Max(maximum, (expected - actual).Length());
            }
            Console.WriteLine($"[Ocean] Gerstner steepness {steepness} · maximum displacement and slope error {maximum:F6}");
            Check(maximum < 0.004);
        }
        sea.Swell = 3;
        Check(f.Draw(F.GerstnerWave).All(p => p.LengthSquared() < 25));
        sea.Swell = sea.WaveSteepness = 1;
        f.Tick(0.05);
        var foam = Read(true);
        Check(foam.Any(v => v.X > 0.1f && v.Y > 0 && v.Z != 0));
        Check(foam.All(v => v.X is >= 0 and <= 1 && v.Y is >= 0 and <= 1));
        Check(foam.SequenceEqual(Read(true)), "zero time foam change");
        f.Tick(0.1);
        var moved = Read(true);
        Check(!foam.SequenceEqual(moved));
        Check(moved.Any(p => p.Y == 0 && p.X > 0.01f), "foam failed to survive once the wave passed");
        VerifyAdvection(foam, moved, 0.1f, sea.FoamHalfLife);
        sea.Swell = 0;
        fx.Wind = Vector2.Zero;
        sea.FoamHalfLife = 0.5f;
        for (int i = 1; i <= 5; i++)
        {
            f.Tick(0.1);
            var decayed = Read(true);
            double expected = Math.Pow(0.5, i / 5.0);
            double error = decayed.Zip(moved, (a, b) => Math.Abs(a.X - b.X * expected)).Max();
            Check(error < 0.00005, $"decay {i} · {error}");
        }
        Check(Read(false).All(p => p == Vector4.Zero), "still water spectrum");
        f.World.SetFeature(F.Foam, false);
        f.Draw();
        f.World.SetFeature(F.Foam, true);
        Check(Read(true).All(v => v.X == 0), "old foam after re-enable");

        sea.Level = 6;
        f.World.SetFeature(F.Heightmap, false);
        f.World.SetFeature(F.ProceduralGeneration, false);
        f.World.SetFeature(F.PCG, false);
        f.Camera.Position = new(32, 4, 32);
        f.Camera.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
        var normal = f.Draw(F.Underwater)[f.Center];
        double f0 = Math.Pow(0.333 / 2.333, 2);
        Check(Math.Abs(normal.X - f0) < 0.0001 && Math.Abs(normal.X + normal.Z - 1) < 0.001, $"normal incidence {normal}");
        Check(Math.Abs(normal.Y - Math.Exp(-sea.Absorption.Y * 2)) < 0.001, $"absorption {normal}");
        f.Camera.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, float.DegreesToRadians(25));
        var grazing = f.Draw(F.Underwater);
        Check(grazing[f.Center].X == 1 && grazing[f.Center].Z == 0, $"total internal reflection {grazing[f.Center]}");
        f.Save("CriticalAngle", grazing);
        f.Save("Submerged", f.Draw());
        foreach (float y in new[] { 5.99f, 6, 6.01f })
        {
            f.Camera.Position = new(32, y, 32);
            Check(f.Draw().All(p => p.X is >= 0 and <= 1));
        }

        // Oblique parallel rays must use their individual start points when crossing a flat sea.
        f.Camera.Position = new(32, 4, 32);
        var lens = f.Coast.Lens!;
        lens.Height = 2;
        lens.Orthographic = true;
        var parallel = f.Draw(F.Underwater);
        double peak = 0;
        for (int y = 1; y < f.H; y += 6)
        {
            var ray = f.Frame.Camera.Ray(new(0.5f, (y+0.5f)/f.H));
            float length = (sea.Level-ray.Origin.Y)/ray.Direction.Y + lens.Near;
            double transmission = Math.Exp(-sea.Absorption.Y * length);
            foreach (int x in new[] { 1, f.W/2, f.W-2 })
            {
                var actual = parallel[y*f.W+x];
                Check(actual.X == 1 && actual.Z == 0);
                peak = Math.Max(peak, Math.Abs(actual.Y-transmission));
            }
        }
        Console.WriteLine($"[Ocean] Orthographic attenuation max error {peak:F6}");
        Check(peak < 0.001);

        Vector4[] Read(bool coverage)
        {
            f.Draw(coverage ? F.Foam : F.FFTOcean, capture: cmd =>
            {
                var renderer = f.Device.Landscape!;
                waves.Copy(cmd, renderer.WaveBuffer, coverage ? (ulong)renderer.FoamIndex * 16 : 0);
            });
            return waves.Read<Vector4>();
        }
    }

    private static void Fourier(Vector4[] waves)
    {
        double error = 0, fieldEnergy = 0, spectrumEnergy = 0;
        for (int j = 0; j < Side; j++)
        for (int i = 0; i < Side; i++)
        {
            var p = waves[i + Side * j];
            var opposite = waves[(-i & 127) + Side * (-j & 127)];
            Check(Math.Abs(p.Y) < 0.00001f && Math.Abs(p.Z - opposite.Z) < 0.0001f && Math.Abs(p.W + opposite.W) < 0.0001f);
            fieldEnergy += p.X * p.X;
            spectrumEnergy += p.Z * p.Z + p.W * p.W;
        }
        Check(Math.Abs(fieldEnergy - spectrumEnergy / Count) < 0.00001 * fieldEnergy);
        Check(Math.Abs(waves.Average(p => p.X)) < 1e-6 && waves[0].Z == 0);
        for (int n = 0; n < 64; n++)
        {
            int x = (n * 29) % Side, y = (n * 73 + 17) % Side;
            double expected = 0;
            for (int j = 0; j < Side; j++)
            for (int i = 0; i < Side; i++)
            {
                var spectrum = waves[i + Side * j];
                double theta = 2 * Math.PI * (i * x + j * y) / Side;
                expected += Math.Cos(theta) * spectrum.Z - Math.Sin(theta) * spectrum.W;
            }
            error = Math.Max(error, Math.Abs(expected / Count - waves[x + Side * y].X));
        }
        Console.WriteLine($"[Ocean] 64 direct DFT samples · maximum error {error:E3}, energy {fieldEnergy:F4}");
        Check(error < 1e-5);
    }

    // Solve by fixed-point iteration. The GPU uses a Newton solve and an analytic differential instead.
    private static float Gerstner(Vector2 target, float time, float steepness)
    {
        Vector2 pos = target;
        float height = 0;
        for (int i = 0; i < 18; i++)
        {
            var delta = Vector2.Zero;
            height = 0;
            Add(new(0.6f, 0.8f), 11.83f, 0.092f);
            Add(new(-0.8f, 0.6f), 6.3f, 0.098f);
            Add(new(0.28f, 0.96f), 2.92f, 0.082f);
            pos = target - delta;

            void Add(Vector2 dir, float wavelength, float q)
            {
                float k = 2 * MathF.PI / wavelength;
                float phase = k * Vector2.Dot(pos, dir) - MathF.Sqrt(9.81f * k) * time;
                height += q / k * MathF.Sin(phase);
                delta += steepness * (q / k) * MathF.Cos(phase) * dir;
            }
        }
        return height;
    }

    private static void VerifyAdvection(Vector4[] before, Vector4[] after, float dt, float halfLife)
    {
        float At(int x, int y) => before[(x & 127) + Side * (y & 127)].X;
        for (int i = 0; i < after.Length; i++)
        {
            var p = after[i];
            float x = i % Side - p.Z * dt * Side / 48;
            float y = i / Side - p.W * dt * Side / 48;
            int a = (int)MathF.Floor(x), b = (int)MathF.Floor(y);
            float old = float.Lerp(float.Lerp(At(a, b), At(a + 1, b), x - a),
                float.Lerp(At(a, b + 1), At(a + 1, b + 1), x - a), y - b);
            double rate = p.Y * 2.8 + Math.Log(2) / halfLife;
            double equilibrium = p.Y * 2.8 / rate;
            double expected = equilibrium + (old - equilibrium) * Math.Exp(-dt * rate);
            Check(Math.Abs(p.X - expected) < 0.000025, $"advection {i} · {p.X} vs {expected}");
        }
    }
}
