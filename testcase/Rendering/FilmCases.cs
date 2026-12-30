using System.Numerics;
using System.Text;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Rendering;
using Toy3D.Scenes;
using static CoastFixture;
using static Tests;
using F = Toy3D.Scenes.RenderFeature;

internal static class FilmCases
{
    public static void Tables()
    {
        static byte[] Cube(int size)
        {
            var data = new StringBuilder($"\uFEFFTITLE \"Identity\"\nLUT_3D_SIZE {size} # red fastest\n");
            for (int b = 0; b < size; b++)
            for (int g = 0; g < size; g++)
            for (int r = 0; r < size; r++)
                data.AppendLine(FormattableString.Invariant($"{r / (size - 1f)} {g / (size - 1f)} {b / (size - 1f)}"));
            return Encoding.UTF8.GetBytes(data.ToString());
        }

        using var temp = new TestDirectory();
        var project = ProjectPaths.Create(temp.Root, "Grades");
        File.WriteAllBytes(Path.Combine(project.Sources, "identity.cube"), Cube(3));
        _ = new ProjectBuilder(project).Build();
        using var assets = new AssetManager(project, 0);
        var catalog = ColorLut.Load(assets, "identity.cube");
        Reject<InvalidDataException>(() => ColorLut.Load(assets, "../identity.cube"));
        Reject<InvalidDataException>(() => ColorLut.Load(assets, "unlisted.cube"));
        var random = new Random(725);
        foreach (var lut in new[] { catalog, ColorLut.Parse(Cube(2)), ColorLut.Parse(Cube(17)), ColorLut.Parse(Cube(65)) })
        {
            for (int i = 0; i < 1024; i++)
            {
                var p = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) * 1.5f - new Vector3(0.25f);
                Check(Vector3.Distance(lut.Sample(p), Vector3.Clamp(p, Vector3.Zero, Vector3.One)) < 0.000002f);
            }
        }
        var unit = Encoding.UTF8.GetString(Cube(2));
        var domain = ColorLut.Parse(Encoding.UTF8.GetBytes(unit.Replace("TITLE", "DOMAIN_MIN -1 -2 -3\nDOMAIN_MAX 1 2 3\nTITLE")));
        Check(Vector3.Distance(domain.Sample(Vector3.Zero), new(0.5f)) < 1e-6);
        foreach (string bad in new[] { "", unit + "0 1 0", "LUT_3D_SIZE 66", "LUT_3D_SIZE 2\nNaN 1 0", unit[..^10],
            unit.Replace("TITLE", "DOMAIN_MAX 1 0 1\nTITLE"), unit.Replace("0 0 0", "0 1e10 0"), new string('#', 1025) })
            Reject<InvalidDataException>(() => ColorLut.Parse(Encoding.UTF8.GetBytes(bad)));
        Reject<InvalidDataException>(() => ColorLut.Parse(new byte[16 * 1024 * 1024 + 1]));
        Reject<DecoderFallbackException>(() => ColorLut.Parse([0xc0, 0x80]));
    }

    public static void Gpu(string? directory)
    {
        using var f = new CoastFixture(directory);
        var film = f.Coast.Film;
        var lens = f.Coast.Lens!;
        film.FilmGrain = 0.18f;
        film.AutoExposure = true;
        film.Outline = 0.7f;
        film.LensFlare = 0.5f;
        film.MotionBlur = 0.6f;
        film.Saturation = 1.25f;
        lens.ApertureRadius = 0.2f;
        lens.FocusDistance = 10;
        f.Save("Beauty", f.Draw());
        var home = f.Camera.Position;
        foreach (var feature in Enum.GetValues<F>().Where(t => t is >= F.TAA and <= F.FrameGeneration or >= F.HDR and <= F.Outline))
        {
            if (feature is F.MotionBlur or F.TAA or F.TAAU or F.FrameGeneration)
            {
                f.Draw(feature);
                f.Camera.Position += Vector3.UnitX * 0.12f;
            }
            var on = f.Draw(feature);
            f.Save(feature.ToString(), on);
            Check(on.Any(p => p.X + p.Y + p.Z > 0.0001f), $"Empty {feature}");
            if (feature == F.DLSS) Check((on[0].Y > 0.95f) == f.Device.DlssActive);
            f.Camera.Position = home;
            f.World.SetFeature(feature, false);
            Check(f.Draw(feature).All(p => p == Vector4.UnitW), $"{feature} not disabled");
            f.World.SetFeature(feature, true);
        }
        EncodingAndNoise(f);
        Meter(f);
        Temporal(f);
        Optics(f);
    }

    private static void EncodingAndNoise(CoastFixture f)
    {
        var film = f.Coast.Film;
        film.Lift = default;
        film.Gain = Vector3.One;
        var lut = f.Draw(F.LUT);
        var curve = f.Draw(F.ToneMapping);
        float previous = 0;
        for (int i = 0; i < f.W; i++)
        {
            int y = f.H - 8;
            float u = (i + 0.5f) / f.W, v = (y + 0.5f) / f.H;
            var sample = lut[y * f.W + i];
            Check(Vector4.Distance(sample, new(u, (v - 0.88f) / 0.12f, 0.5f, 1)) < 0.0015);
            float x = 4 * u;
            float expected = Math.Min(1, x * (2.51f * x + 0.03f) / (x * (2.43f * x + 0.59f) + 0.14f));
            var actual = curve[y * f.W + i];
            Check(actual.X >= previous && Vector4.Distance(actual, new(expected, expected, expected, 1)) < 0.0012);
            previous = actual.X;
        }
        film.Contrast = film.Saturation = 1;
        Check(f.Draw(F.ColorGrading).Max(c => c.X + c.Y + c.Z) < 0.0001f);
        var ca = f.Draw(F.ChromaticAberration);
        var vignette = f.Draw(F.Vignette);
        Check(ca[f.Center] == Vector4.UnitW && vignette[f.Center] == Vector4.UnitW);
        for (int i = 1; i < f.W / 2; i++)
        {
            Check(ca[f.Center + i].X >= ca[f.Center + i - 1].X && ca[f.Center + i].Z < 0.0001);
            Check(vignette[f.Center + i].X >= vignette[f.Center + i - 1].X);
            Check(Math.Abs(vignette[f.Center + i].X - vignette[f.Center - i].X) < 0.001);
        }
        var noise = f.Draw(F.Dithering);
        var grain = f.Draw(F.FilmGrain);
        Check(Difference(grain, f.Draw(F.FilmGrain)) == 0);
        f.Tick(1.0 / 30);
        var next = f.Draw(F.FilmGrain);
        static double Covariance(Vector4[] a, Vector4[] b) =>
            a.Zip(b, (p, q) => (p.X - 0.5) * (q.X - 0.5)).Average();
        double variance = Covariance(grain, grain);
        var correlation = Covariance(grain, next) / variance;
        Console.WriteLine($"[Check] Grain variance {variance:F6}, correlation {correlation:F4}, dither variance {Covariance(noise, noise):F6}");
        Check(Math.Abs(grain.Average(p => p.X) - 0.5) < 0.002 && Math.Abs(variance - 0.18 * 0.18 / 12) < 0.0001);
        Check(Math.Abs(correlation) < 0.03);
        Check(Math.Abs(noise.Average(p => p.X) - 0.5) < 0.002 && Math.Abs(Covariance(noise, noise) - 1.0 / 24) < 0.001);
        film.FilmGrain = 0;
        film.Outline = 0;
        f.Coast.Lens!.ApertureRadius = 0;
        film.MotionBlur = 0;
    }

    private static void Meter(CoastFixture f)
    {
        using var meter = new RenderReadback(f.Device, 4096);
        using var hdr = new RenderReadback(f.Device, (ulong)f.W * (ulong)f.H * 8);
        float[] Exposure()
        {
            f.Draw(F.AutoExposure, capture: cmd =>
            {
                meter.Copy(cmd, f.Device.Landscape!.ExposureBuffer);
                hdr.Copy(cmd, f.Device.Landscape.Resolved);
            });
            var data = meter.Read<float>();
            Check(data[4..260].Sum() == 1);
            int cursor = 0;
            double sum = 0;
            for (int i = 0; i < 256; i++)
            {
                int count = (int)(data[i + 4] * 4096);
                for (int j = 0; j < count; j++, cursor++)
                    if (cursor is >= 82 and < 4014) sum += (i + 0.5) * (24.0 / 256) - 12;
            }
            Check(cursor == 4096 && Math.Abs(data[2] / Math.Pow(2, sum / 3932) - 1) < 0.0001);
            Check(Math.Abs(data[1] - Math.Clamp(0.27 / data[2], 0.18, 7)) < 0.0001);
            return data;
        }
        float Peak()
        {
            var raw = hdr.Read<Half>();
            Check(raw.All(Half.IsFinite));
            float peak = 0;
            for (int i = 0; i < raw.Length; i++) if (i % 4 != 3) peak = Math.Max(peak, (float)raw[i]);
            return peak;
        }

        var sky = f.Coast.Sky;
        float hour = sky.Hour;
        float[] start = Exposure();
        float peak = Peak();
        Check(peak > 1 && start[0] == start[1]);
        sky.Hour = 1;
        var paused = Exposure();
        Check(paused[0] == start[0] && paused[3] == 0 && Math.Abs(paused[1] - start[1]) > 0.1);
        f.Tick(0.05);
        var step = Exposure();
        double speed = 1 - Math.Exp(-0.05 * f.Coast.Film.ExposureSpeed);
        Check(Math.Abs(step[3] - speed) < 0.0001 && Math.Abs(step[0] - (start[0] + speed * (step[1] - start[0]))) < 0.0002);
        f.Coast.Film.AutoExposure = false;
        Check(Exposure()[0] == 1);
        sky.Hour = hour;
        f.Coast.Film.AutoExposure = true;
        var restarted = Exposure();
        Check(restarted[0] == restarted[1]);
        f.World.SetFeature(F.HDR, false);
        Exposure();
        Check(Peak() <= 1);
        f.World.SetFeature(F.HDR, true);
        f.Coast.Film.AutoExposure = false;
        Console.WriteLine($"[Check] HDR peak {peak:F3}, exposure {start[0]:F3} -> {step[0]:F3}, target {step[1]:F3}");
    }

    private static void Temporal(CoastFixture f)
    {
        var film = f.Coast.Film;
        film.Reconstruction = Reconstruction.DLSS;
        Check(f.Coast.ActiveReconstruction(false) == Reconstruction.TAAU);
        f.World.SetFeature(F.TAAU, false);
        Check(f.Coast.ActiveReconstruction(false) == Reconstruction.Spatial);
        f.World.SetFeature(F.DLSS, false);
        Check(f.Coast.Reconstruction == Reconstruction.Native);
        f.World.SetFeature(F.TAAU, true);
        f.World.SetFeature(F.DLSS, true);
        var home = f.Camera.Position;
        var lens = f.Coast.Lens!;
        foreach (var mode in new[] { Reconstruction.Spatial, Reconstruction.TAA, Reconstruction.TAAU })
        {
            film.Reconstruction = mode;
            film.Scale = 0.63f;
            var first = f.Draw();
            Check(f.Device.Landscape!.HistoryReset);
            var second = f.Draw();
            Check(!f.Device.Landscape!.HistoryReset && f.Device.ActiveCoast!.Value.Active == mode);
            if (mode == Reconstruction.Spatial)
            {
                Check(Difference(first, second) < 0.0001);
                continue;
            }
            var settled = f.Draw(samples: 16);
            var repeated = f.Draw(samples: 16);
            double before = Difference(first, settled), after = Difference(settled, repeated);
            Console.WriteLine($"[Check] {mode} phase-matched delta {before:F6} -> {after:F6}");
            Check(before > 0.0001 && after < before);
            f.Camera.Position += Vector3.UnitX * 0.2f;
            f.Draw();
            Check(!f.Device.Landscape!.HistoryReset);
            f.Camera.Position += Vector3.UnitX * 8;
            f.Draw();
            Check(f.Device.Landscape!.HistoryReset);
            f.Camera.Position = home;
            f.Draw();
        }
        film.Reconstruction = Reconstruction.Native;
        var left = f.Draw(F.FrameGeneration);
        Check(!f.Device.IsGeneratedFrame && left[0].Y > 0.7f);
        f.Camera.Position += Vector3.UnitX * 0.1f;
        var middle = f.Draw(F.FrameGeneration);
        Check(f.Device.IsGeneratedFrame && middle[0].X > 0.9f);
        var right = f.Draw(F.FrameGeneration);
        Check(!f.Device.IsGeneratedFrame && right[0].Y > 0.7f && Difference(left, right) > 0.0001);
        f.Draw(F.FrameGeneration);
        Check(f.Device.IsGeneratedFrame);
        lens.FieldOfViewDegrees += 5;
        f.Draw(F.FrameGeneration);
        Check(!f.Device.IsGeneratedFrame && f.Device.Landscape!.HistoryReset);
        lens.FieldOfViewDegrees -= 5;
        f.Camera.Position = home;
        f.Draw(F.FrameGeneration, 2);
        Check(f.Device.IsGeneratedFrame);
        f.Camera.Position -= Vector3.UnitZ * 9;
        f.Draw(F.FrameGeneration);
        Check(!f.Device.IsGeneratedFrame && f.Device.Landscape!.HistoryReset);
    }

    private static void Optics(CoastFixture f)
    {
        var film = f.Coast.Film;
        var lens = f.Coast.Lens!;
        var sky = f.Coast.Sky;
        f.Camera.Position = new(0, 100, 4);
        f.Camera.Rotation = Quaternion.Identity;
        sky.Hour = 17.2f;
        sky.Azimuth = 0;
        sky.CloudCover = 0;
        float flare = f.Draw(F.LensFlare).Max(p => p.X);
        Check(flare > 0.01);
        film.LensFlare *= 0.5f;
        Check(Math.Abs(f.Draw(F.LensFlare).Max(p => p.X) * 2 - flare) < 0.002);
        sky.Azimuth = 180;
        Check(f.Draw(F.LensFlare).All(p => p == Vector4.UnitW));
        sky.Azimuth = 0;
        var material = f.Scene.CreateMaterial("Test card");
        var cube = f.Scene.CreateMesh(Primitive.Cube, material);
        cube.Transform.Position = new(0, 100, 0);
        cube.Transform.Scale = new(3, 3, 1);
        Check(f.Draw(F.LensFlare).All(p => p == Vector4.UnitW));
        lens.ApertureRadius = 0.2f;
        lens.FocusDistance = 3.5f;
        var plane = f.Draw(F.DepthOfField);
        var focus = plane[f.Center];
        Check(plane[f.Center + 70].X + plane[f.Center + 70].Z < 0.003, "Off-axis CoC on the same focus plane");
        Check(focus.X + focus.Z < 0.001, $"CoC at focus {focus}");
        lens.FocusDistance = 7;
        var near = f.Draw(F.DepthOfField)[f.Center];
        Check(near.X > 0.5f && near.Z == 0);
        lens.FocusDistance = 2;
        var far = f.Draw(F.DepthOfField)[f.Center];
        Check(far.Z > 0.7f && far.X == 0);
        lens.ApertureRadius = 0;
        film.Outline = 1;
        film.OutlineWidth = 1;
        var narrow = f.Draw(F.Outline);
        film.OutlineWidth = 4;
        var wide = f.Draw(F.Outline);
        Check(narrow[f.Center].X == 0 && wide[f.Center].X == 0);
        Check(narrow.Count(p => p.X > 0.5) < wide.Count(p => p.X > 0.5));
        film.Outline = 0;
        film.MotionBlur = 0.4f;
        Check(f.Draw(F.MotionBlur)[f.Center].Z == 0);
        Check(f.Draw(F.MotionBlur)[f.Center].Z < 0.001);
        cube.Transform.Position += Vector3.UnitX * 0.05f;
        var motion = f.Draw(F.MotionBlur)[f.Center];
        Check(motion.X > 0.02f && motion.Y < 0.001f);
        film.MotionBlur = 0.8f;
        cube.Transform.Position -= Vector3.UnitX * 0.05f;
        Check(Math.Abs(f.Draw(F.MotionBlur)[f.Center].X - motion.X * 2) < 0.002);
        film.MotionBlur = 0;
        sky.Azimuth = 180;
        material.Tint = Vector4.One;
        material.Emission = new(3);
        cube.Transform.Scale = new(0.1f, 0.1f, 1);
        film.BloomThreshold = 1;
        var glow = f.Draw(F.Bloom);
        film.BloomThreshold = 16;
        var cut = f.Draw(F.Bloom);
        Check(glow[f.Center].X > glow[f.Center + 10].X && glow[f.Center + 10].X > glow[f.Center + 42].X &&
            glow[f.Center + 42].X > 0 && cut[f.Center].X < glow[f.Center].X * 0.01f);
        Console.WriteLine($"[Check] Bloom center {glow[f.Center].X:F6}, +10 {glow[f.Center + 10].X:F6}, +42 {glow[f.Center + 42].X:F6}");

        film.LensFlare = film.Bloom = film.ChromaticAberration = film.Sharpen = film.Vignette = 0;
        film.Dither = false;
        film.Reconstruction = Reconstruction.Native;
        cube.Transform.Scale = new(0.65f, 0.65f, 1);
        material.Tint = new(1, 0.02f, 0.02f, 1);
        material.Emission = new(2, 0, 0);
        var reference = f.Draw();
        film.Sharpen = 1;
        var sharp = f.Draw();
        Check(Vector4.Distance(reference[f.Center], sharp[f.Center]) < 0.005);
        int edges = 0;
        for (int i = f.Center - 52; i < f.Center + 52; i++)
        {
            var low = Vector4.Min(Vector4.Min(reference[i - 1], reference[i + 1]), Vector4.Min(reference[i - f.W], reference[i + f.W]));
            var high = Vector4.Max(Vector4.Max(reference[i - 1], reference[i + 1]), Vector4.Max(reference[i - f.W], reference[i + f.W]));
            low = Vector4.Min(low, reference[i]);
            high = Vector4.Max(high, reference[i]);
            Check(Vector4.Distance(sharp[i], Vector4.Clamp(sharp[i], low, high)) < 0.004);
            if (Vector4.Distance(high, low) > 0.1) edges++;
        }
        Check(edges >= 4);
        film.Sharpen = 0;
        film.Dither = true;
        // Compare against this exact frame to keep raster ordering at coincident edges out of the quantization error.
        using var raw = new RenderReadback(f.Device, (ulong)f.W * (ulong)f.H * 8);
        var dithered = f.Draw(capture: cmd => raw.Copy(cmd, f.Device.Landscape!.Resolved));
        var values = raw.Read<Half>();
        float Map(int index)
        {
            float x = (float)values[index * 4 + 1] * MathF.Pow(2, film.ExposureEV);
            return Math.Clamp(x * (2.51f * x + 0.03f) / (x * (2.43f * x + 0.59f) + 0.14f), 0, 1);
        }
        static double Encode(float value) => 255 * (value < 0.0031308 ? 12.92 * value : 1.055 * Math.Pow(value, 1.0 / 2.4) - 0.055);
        var delta = dithered.Select((a, i) => Encode(a.Y) - Encode(Map(i))).ToArray();
        Console.WriteLine($"[Check] Dither max {delta.Max(Math.Abs):F5}, signed {delta.Average():F5}, abs {delta.Average(Math.Abs):F5}");
        Check(delta.Max(Math.Abs) < 1.12 && Math.Abs(delta.Average()) < 0.015 && delta.Average(Math.Abs) > 0.1);
        film.Dither = false;
        film.FrameGeneration = true;
        cube.Transform.Position -= Vector3.UnitX * 0.1f;
        // Force a new first endpoint. Changing the feature mask must drop any pending pair.
        f.World.SetFeature(F.Outline, false);
        var a = f.Draw();
        Check(!f.Device.IsGeneratedFrame);
        cube.Transform.Position += Vector3.UnitX * 0.2f;
        var midpoint = f.Draw();
        Check(f.Device.IsGeneratedFrame);
        var b = f.Draw();
        Check(!f.Device.IsGeneratedFrame);
        double Error(Vector4[] image)
        {
            double sum = 0;
            for (int y = -40; y <= 40; y++)
            for (int x = -55; x <= 55; x++)
            {
                int p = f.Center + y * f.W + x;
                sum += Vector4.Distance(image[p], reference[p]);
            }
            return sum / (81 * 111);
        }
        double nearest = Math.Min(Error(a), Error(b)), error = Error(midpoint);
        Console.WriteLine($"[Check] Moving card midpoint error {error:F6}, nearest endpoint {nearest:F6}");
        f.Save("CardReference", reference);
        f.Save("CardGenerated", midpoint);
        Check(nearest > 0.01 && error < nearest * 0.25);
        film.FrameGeneration = false;
        film.Reconstruction = Reconstruction.TAA;
        f.Draw(F.TAA, 8);
        cube.Transform.Position += Vector3.UnitX * 1.5f;
        var uncovered = f.Draw(F.TAA);
        Check(uncovered[f.Center].X > 0.95f && uncovered[f.Center].Z < 0.1f);
        Check(f.Draw(F.TAA)[f.Center].X < 0.01f);
    }
}
