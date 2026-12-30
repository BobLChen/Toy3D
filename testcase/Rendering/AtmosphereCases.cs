using System.Numerics;
using Toy3D.Scenes;
using static Tests;
using static CoastFixture;
using F = Toy3D.Scenes.RenderFeature;

internal static class AtmosphereCases
{
    public static void Clock()
    {
        var sky = new SunAndSky { DayLengthSeconds = 24, Hour = 0, Weather = Weather.Rain, Intensity = 0.8f };
        var initial = sky.SunAt(0, true);
        for (int i = 0; i <= 24 * 120; i++)
        {
            double t = i / 120.0;
            var sample = sky.SunAt(t, true);
            var dir = new Vector3(sample.X, sample.Y, sample.Z);
            Check(sample.W is >= 0 and < 24 && Math.Abs(dir.LengthSquared() - 1) < 1e-6);
            Check(Vector4.Distance(sample, sky.SunAt(t + 24 * 1000, true)) < 0.00001f);
            Check(sky.SunAt(t, false) == initial);
            var next = sky.SunAt(t + 1e-5, true);
            Check(Vector3.Distance(dir, new(next.X, next.Y, next.Z)) < 0.00001f, "midnight wrap");
        }
        Check(initial.Y < -0.89f && sky.SunAt(12, true).Y > 0.89f);
        sky.ChangeWeather(Weather.Snow, 1, 4, 0);
        Check(sky.PrecipitationAt(0) == new Vector2(0.8f, 0));
        Check(sky.PrecipitationAt(2) == new Vector2(0.4f, 0.5f));
        Check(sky.PrecipitationAt(4) == Vector2.UnitY);
        sky.ChangeWeather(Weather.Clear, 1, 2, 2);
        Check(sky.PrecipitationAt(2) == new Vector2(0.4f, 0.5f));
        Check(sky.PrecipitationAt(4) == Vector2.Zero);
        sky.ChangeWeather(Weather.Snow, 0.73f, 0, 6);
        Check(sky.PrecipitationAt(6).Y == 0.73f);
        sky.Weather = Weather.Clear;
        Check(sky.PrecipitationAt(6) == default);
        Reject<ArgumentOutOfRangeException>(() => sky.SunAt(double.NaN, true));
        Reject<ArgumentOutOfRangeException>(() => sky.ChangeWeather(Weather.Clear, 2, 0, 0));
        Reject<ArgumentOutOfRangeException>(() => sky.ChangeWeather(Weather.Clear, 1, -1, 0));
        Reject<ArgumentOutOfRangeException>(() => sky.ChangeWeather(Weather.Clear, 1, 0, double.PositiveInfinity));
    }

    public static void Gpu(string? directory)
    {
        using var f = new CoastFixture(directory);
        var sky = f.Coast.Sky;
        var c = f.World;
        sky.CloudCover = 0.57f;
        f.Save("Beauty", f.Draw());
        var fields = new Dictionary<F, Vector4[]>();
        foreach (var feature in new[] { F.AtmosphericScattering, F.Rayleigh, F.Mie, F.VolumetricCloud, F.VolumetricFog,
            F.HeightFog, F.RayMarching, F.DayNight, F.Weather })
        {
            if (feature == F.Weather) sky.Weather = Weather.Rain;
            var view = f.Draw(feature);
            f.Save(feature.ToString(), view);
            fields.Add(feature, view);
            Check(view.Any(p => p.X + p.Y + p.Z > 0.001f), $"{feature} empty");
            c.SetFeature(feature, false);
            var off = f.Draw(feature);
            Check(Difference(view, off) > 0.0001, $"switch {feature}");
            if (feature != F.DayNight) Check(off.All(p => p.X + p.Y + p.Z == 0), $"residual {feature}");
            c.SetFeature(feature, true);
        }
        sky.Weather = Weather.Clear;
        double maxError = 0;
        for (int i = 0; i < f.W * f.H; i++)
        {
            var total = fields[F.AtmosphericScattering][i];
            var parts = fields[F.Rayleigh][i] + fields[F.Mie][i] - Vector4.UnitW;
            maxError = Math.Max(maxError, Vector4.Distance(total, parts) / Math.Max(0.1, (total - Vector4.UnitW).Length()));
        }
        Console.WriteLine($"[Check] Scattering maximum relative error {maxError:P3}");
        Check(maxError < 0.003);
        Check(fields[F.VolumetricFog].All(p => Math.Abs(p.X - p.Y - p.Z) < 0.0015 && p.X is >= 0 and <= 1));
        c.SetFeature(F.RayMarching, false);
        Check(Difference(f.Draw(F.HeightFog), fields[F.HeightFog]) == 0);
        Check(f.Draw(F.VolumetricCloud).All(p => p.X == 0) && f.Draw(F.VolumetricFog).All(p => p.X == 0));
        c.SetFeature(F.RayMarching, true);
        sky.CloudSteps = sky.FogSteps = 96;
        var fog = f.Draw(F.VolumetricFog);
        var cloud = f.Draw(F.VolumetricCloud);
        sky.CloudSteps = sky.FogSteps = 4;
        double coarse = Difference(fog, f.Draw(F.VolumetricFog)), low = Difference(cloud, f.Draw(F.VolumetricCloud));
        sky.CloudSteps = sky.FogSteps = 48;
        double fine = Difference(fog, f.Draw(F.VolumetricFog)), high = Difference(cloud, f.Draw(F.VolumetricCloud));
        Console.WriteLine($"[Check] Mean error at 4 and 48 steps vs 96 · fog {coarse:F6} -> {fine:F6}, clouds {low:F6} -> {high:F6}");
        Check(fine < coarse && high < low);
        c.Animate = false;
        f.Tick(1);
        Check(c.Elapsed == 0);
        c.Animate = true;
        sky.ChangeWeather(Weather.Rain, 1, 1, c.Elapsed);
        f.Tick(0.5);
        Check(f.Draw(F.Weather)[f.Center].Z == 0.5f);
        f.Tick(0.5);
        Check(f.Draw(F.Weather)[f.Center].Z == 1);
        f.Save("Rain", f.Draw());
        sky.ChangeWeather(Weather.Snow, 1, 1, c.Elapsed);
        f.Tick(0.5);
        var mixed = f.Draw(F.Weather)[f.Center];
        Check(mixed.X == 0.5f && mixed.Z == 0.5f);
        f.Tick(0.5);
        Check(f.Draw(F.Weather)[f.Center].X == 1);
        f.Save("Snow", f.Draw());
        sky.Weather = Weather.Clear;
        sky.Hour = 0;
        var night = f.Draw(F.AtmosphericScattering);
        Check(night.Average(p => p.Y) < fields[F.AtmosphericScattering].Average(p => p.Y) * 0.01);
        sky.Hour = 12;
        var noon = f.Draw(F.Rayleigh);
        Check(noon.Take(f.W).Average(p => p.Z) > noon.Take(f.W).Average(p => p.X));
        f.Save("Noon", f.Draw());
        sky.CloudCover = 0;
        Check(f.Draw(F.VolumetricCloud).All(p => p.X == 0));
        sky.Haze = 0;
        Check(f.Draw(F.Mie).All(p => p.X + p.Y + p.Z == 0));
        f.Camera.Rotation = Quaternion.Identity;
        var blocker = f.Scene.CreateMesh(Primitive.Cube, f.Scene.CreateMaterial("Fog reference"));
        blocker.Transform.Scale = new(10, 10, 1);
        sky.HeightFog = 2;
        foreach (float height in new[] { 35, 67, 115 })
        foreach (float length in new[] { 2, 10, 25 })
        {
            f.Camera.Position = new(0, height, 0);
            blocker.Transform.Position = new(0, height, -length - 0.5f);
            var pixel = f.Draw(F.HeightFog)[f.Center];
            double expected = 1 - Math.Exp(-0.00185 * sky.HeightFog * length * Math.Exp(-height * 0.028));
            Check(Math.Abs(pixel.X - expected) < 0.00015, $"horizontal fog {pixel.X} vs {expected}");
        }
        sky.HeightFog = sky.VolumeDensity = 0;
        Check(f.Draw(F.HeightFog).All(p => p.X == 0) && f.Draw(F.VolumetricFog).All(p => p.X == 0));
    }
}
