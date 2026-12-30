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
        f.Scene.Delete(blocker);
        CloudSlab(f);
        ReferenceSky(f);
    }

    private static void CloudSlab(CoastFixture f)
    {
        var sky = f.Coast.Sky;
        sky.CloudSteps = 64;
        sky.CloudCover = 1;
        f.Camera.Position = new(0, 770, 0);
        f.World.SetFeature(F.Noise, false);
        var slab = f.Scene.CreateMesh(Primitive.Cube, f.Scene.CreateMaterial("Cloud stop"));
        slab.Transform.Scale = new(20, 20, 1);
        double maximum = 0;
        foreach (float length in new[] { 0.25f, 2, 12, 48, 128 })
        {
            slab.Transform.Position = new(0, 770, -length - 0.5f);
            var view = f.Draw(F.VolumetricCloud);
            Check(view.All(p => p.X is >= 0 and <= 1 && p.Y >= 0 && p.Z >= 0 && Math.Abs(p.X - p.Y - p.Z) < 0.0013));
            var center = view[f.Center];
            double expected = 1 - Math.Exp(-length * 0.024);
            maximum = Math.Max(maximum, Math.Abs(center.X - expected));
            Check(center.Y < center.Z);
        }
        Console.WriteLine($"[Check] Constant cloud opacity max absolute error {maximum:F6}");
        Check(maximum < 0.001);
        sky.CloudCover = 0;
        Check(f.Draw(F.RayMarching).All(p => p.X == 0));
        f.World.SetFeature(F.Noise, true);
        f.Scene.Delete(slab);
        f.Camera.Position = new(0, 610, 0);
        sky.CloudCover = 0.51f;
        var a = f.Draw(F.VolumetricCloud);
        Check(Difference(a, f.Draw(F.VolumetricCloud)) == 0);
        f.Tick(0.01);
        var b = f.Draw(F.VolumetricCloud);
        f.Tick(0.99);
        var c = f.Draw(F.VolumetricCloud);
        double shortStep = Difference(a, b), longStep = Difference(a, c);
        Console.WriteLine($"[Check] Cloud motion 10 ms {shortStep:F6}, 1 s {longStep:F6}");
        Check(shortStep > 0 && shortStep < longStep * 0.1);
        f.Camera.Position = new(0, 1200, 0);
        var above = f.Draw(F.VolumetricCloud);
        Check(above.Take(f.W).All(p => p.X == 0) && above.TakeLast(f.W).Max(p => p.X) > 0);
    }

    private static void ReferenceSky(CoastFixture f)
    {
        var sky = f.Coast.Sky;
        sky.MultipleScattering = false;
        sky.Haze = 0.7f;
        sky.Azimuth = 25;
        using var read = new RenderReadback(f.Device, 256 * 320 * 8);
        Half[] Capture(F feature)
        {
            f.Draw(feature, capture: cmd => read.Copy(cmd, f.Device.Landscape!.Environment));
            return read.Read<Half>();
        }
        static Vector4 Pixel(Half[] data, int x, int y)
        {
            int i = (y * 256 + x) * 4;
            return new((float)data[i], (float)data[i+1], (float)data[i+2], (float)data[i+3]);
        }
        double worstR = 0, worstM = 0, worstT = 0;
        foreach (float height in new[] { 100f, 2000, 15000, 60000 })
        {
            f.Camera.Position = new(0, height, 0);
            sky.Hour = 15;
            var solar = sky.SunAt(0, false);
            var r = Capture(F.Rayleigh);
            var m = Capture(F.Mie);
            foreach (int x in new[] { 2, 64, 145, 211 })
            foreach (int y in new[] { 1, 21, 46, 59, 63, 64, 69, 85, 119 })
            {
                var expected = Integrate(x, y, solar, height * 0.001, sky.Haze);
                var rayleigh = Pixel(r, x, y);
                var mie = Pixel(m, x, y);
                for (int channel = 0; channel < 3; channel++)
                {
                    double a = expected.R[channel], b = expected.M[channel];
                    worstR = Math.Max(worstR, Math.Abs(a - rayleigh[channel]) / Math.Max(0.05, a));
                    worstM = Math.Max(worstM, Math.Abs(b - mie[channel]) / Math.Max(0.03, b));
                }
                worstT = Math.Max(worstT, Math.Abs(rayleigh.W - expected.Transmittance));
                Check(rayleigh.W is >= 0 and <= 1 && rayleigh.W == mie.W);
            }
        }
        Console.WriteLine($"[Check] Independent integration error Rayleigh {worstR:P3}, Mie {worstM:P3}, transmittance {worstT:F6}");
        Check(worstR < 0.04 && worstM < 0.05 && worstT < 0.008);
        f.Camera.Position = new(0, 40, 0);
        var first = f.Draw(F.AtmosphericScattering);
        sky.MultipleScattering = true;
        var multiple = f.Draw(F.AtmosphericScattering);
        Check(multiple.Average(p => p.Z) > first.Average(p => p.Z));
        Check(multiple.Zip(first, (a,b) => (a.X >= b.X && a.Y >= b.Y && a.Z >= b.Z)).All(v => v));
        // Subpixel camera pitch across the horizon must produce continuous bilinear sky sampling.
        f.Camera.Rotation = Quaternion.Identity;
        var horizon = f.Draw(F.AtmosphericScattering)[f.Center];
        f.Camera.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.0004f);
        var up = f.Draw(F.AtmosphericScattering)[f.Center];
        f.Camera.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.0004f);
        var down = f.Draw(F.AtmosphericScattering)[f.Center];
        Check(Vector4.Distance(horizon, (up + down) * 0.5f) < 0.01f && Vector4.Distance(up, down) < 0.12f);
        foreach (float haze in new[] { 0f, 1, 5 })
        {
            sky.Haze = haze;
            foreach (float hour in new[] { 5.95f, 6, 6.05f, 12, 17.95f, 18, 18.05f })
            {
                sky.Hour = hour;
                var skyData = Capture(F.AtmosphericScattering);
                for (int y = 0; y < 128; y++)
                for (int x = 0; x < 256; x++)
                {
                    var color = Pixel(skyData, x, y);
                    if (!float.IsFinite(color.LengthSquared()) || Vector4.Min(color, Vector4.Zero) != Vector4.Zero || color.W > 1)
                        throw new InvalidDataException($"Nonphysical sky at {x},{y}, hour {hour}, haze {haze}.");
                }
                for (int j = 128; j < 160; j++)
                for (int i = 128; i < 160; i++)
                {
                    var term = Pixel(skyData, i, j);
                    if (!float.IsFinite(term.LengthSquared()) || term.W is < 0 or >= 1)
                        throw new InvalidDataException("Nonconvergent multiple scattering.");
                }
            }
        }
    }

    // Double-precision midpoint quadrature. Independent, uniform steps along the camera and light rays.
    private static (double[] R, double[] M, double Transmittance) Integrate(int x, int y, Vector4 sun, double height, double haze)
    {
        const double earth = 6360, top = earth + 80, g = 0.76;
        double phi = (x + 0.5) * Math.PI / 128 - Math.PI, theta = (y + 0.5) * Math.PI / 128;
        double radius = earth + height, dy = Math.Cos(theta);
        double mu = (Math.Sin(phi)*sun.X - Math.Cos(phi)*sun.Z)*Math.Sin(theta) + dy*sun.Y;
        double phaseR = 3 * (1 + mu*mu) / (16*Math.PI);
        double phaseM = (1-g*g) / (4*Math.PI * Math.Pow(1+g*g-2*g*mu, 1.5));
        double b = radius*dy, discriminant = b*b + earth*earth - radius*radius;
        double limit = b < 0 && discriminant > 0 ? -b - Math.Sqrt(discriminant) : -b + Math.Sqrt(b*b + top*top - radius*radius);
        double[] beta = [0.0058, 0.0135, 0.0331], r = new double[3], m = new double[3];
        double aerosol = 0.013*haze;
        const int view = 1024, light = 256;
        double ds = limit/view, depthR = 0, depthM = 0;
        for (int j = 0; j < view; j++)
        {
            double t = (j+0.5)*ds;
            double d2 = radius*radius+2*b*t+t*t;
            double altitude = Math.Sqrt(d2)-earth;
            double dr = ds*Math.Exp(-altitude/8), dm = ds*Math.Exp(-altitude/1.2);
            depthR += dr;
            depthM += dm;
            double a = radius*sun.Y + mu*t;
            if (a < 0 && d2-a*a < earth*earth) continue;
            double dt = (Math.Sqrt(a*a+top*top-d2)-a)/light;
            double columnR = depthR-0.5*dr, columnM = depthM-0.5*dm;
            for (int k = 0; k < light; k++)
            {
                double w = (k+0.5)*dt;
                double h = Math.Sqrt(d2+2*a*w+w*w)-earth;
                columnR += dt*Math.Exp(-h/8);
                columnM += dt*Math.Exp(-h/1.2);
            }
            for (int i = 0; i < 3; i++)
            {
                double transmission = Math.Exp(-beta[i]*columnR-1.1*aerosol*columnM);
                r[i] += 19*transmission*phaseR*dr*beta[i];
                m[i] += 19*transmission*phaseM*dm*aerosol;
            }
        }
        return (r, m, Math.Exp(-beta[1]*depthR - 1.1*aerosol*depthM));
    }
}
