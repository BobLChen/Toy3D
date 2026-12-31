using System.Numerics;
using RuntimeProfiling;
using SkiaSharp;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;
using WestLake;
using static Tests;

internal static class QualityCases
{
    internal static void Run(Lake lake, string? output, bool highResolution)
    {
        int w = highResolution ? 3832 : 1536, h = highResolution ? 2050 : 822;
        var game = new Explorer(lake);
        using var renderer = new LakeRenderer(game);
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var device = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(device, w, h);
        float time = .5f;
        Vector4[] Draw(string name, int samples = 16)
        {
            renderer.Build(frame, (float)w / h, false, time);
            var pixels = target.DrawScene(frame, samples).ToArray();
            Check(pixels.All(p => float.IsFinite(p.LengthSquared()) && p.W == 1));
            if (!string.IsNullOrEmpty(output)) Save(output, name, pixels, w, h);
            return pixels;
        }
        // Reproduce the view looking northeast along the bridge at an eye height of 1.62 m.
        var eye = new Vector3(411.73f, 21.621f, 289.755f);
        var bridge = new Lookout("石桥", eye, eye + new Vector3(.5689f, -.1253f, -.8224f) * 8);
        game.Travel(bridge);
        var stone = Draw("arch");
        time += 1f / 60;
        var consecutive = Draw("stable", 1);
        Analyse(stone, consecutive, w, h);
        for (int i = 0; i < 12; i++)
        {
            game.Turn(.0035f, .001f);
            time += 1f / 60;
            renderer.Build(frame, (float)w / h, false, time);
            target.RenderScene(frame);
        }
        game.Turn(.0035f, .001f);
        time += 1f / 60;
        var moving = Draw("moving", 1);
        Check(!device.Landscape!.HistoryReset);
        time += 1f / 60;
        Analyse(moving, Draw("after", 1), w, h);
        // Compare the rotating frame with a converged view at the same pose, excluding the moving sky.
        var settled = Draw("settled");
        int different = 0;
        for (int i = w * h / 3; i < moving.Length; i++)
            if (Vector4.DistanceSquared(moving[i], settled[i]) > .15f * .15f) ++different;
        Console.WriteLine($"[Motion] large residuals {different} of {moving.Length - w * h / 3}");
        Check(different < w * h / 200, "Persistent ghosting along parapets after rotation");
        if (highResolution) return;
        time = .5f;
        game.Travel(bridge);
        game.Conditions = Weather.Rain;
        Draw("wet-stone");
        game.Conditions = Weather.Clear;
        game.Travel(0);
        foreach (var period in Enum.GetValues<LakeTime>())
        {
            game.Period = period;
            Draw(period.ToString());
        }
        game.Period = LakeTime.Sunset;
        game.Conditions = Weather.Rain;
        Draw("rain");
        game.Travel(2);
        Draw("pavilion");
        game.Conditions = Weather.Snow;
        game.Period = LakeTime.Afternoon;
        game.Travel(1);
        Draw("snow");
    }

    private static void Analyse(Vector4[] image, Vector4[] next, int w, int h)
    {
        int dark = 0, count = 0;
        double noise = 0, delta = 0;
        for (int y = (int)(.35f * h); y < .535f * h; y++)
        for (int x = (int)(.085f * w); x < .38f * w; x++)
        {
            Vector4 p = image[y * w + x];
            if (p.X + p.Y + p.Z < .03f) ++dark;
        }
        for (int y = (int)(.80f * h); y < .966f * h; y++)
        for (int x = (int)(.088f * w); x < .24f * w; x++)
        {
            int i = y * w + x;
            Vector4 p = image[i], q = image[i + 5];
            float residual = (p.X - p.Z) - (q.X - q.Z);
            noise += residual * residual;
            delta += Vector4.DistanceSquared(p, next[i]);
            count++;
        }
        double spatial = Math.Sqrt(noise / count), temporal = Math.Sqrt(delta / count);
        Console.WriteLine($"[Stone] black pixels {dark}, chroma RMS {spatial:F5}, temporal RMS {temporal:F5}");
        // The original grazing-angle reflection lost 14% of the first region to black.
        // The second patch is flat grey stone with a pre-filter chroma RMS of 0.020.
        Check(dark < w * h * .0001, "Black reflection patches returned on the left parapet");
        Check(spatial < .012, "High-frequency colour noise returned on the near granite");
        Check(temporal < .016, "Unstable shading on the near granite");
    }

    private static void Save(string directory, string name, Vector4[] pixels, int w, int h)
    {
        Directory.CreateDirectory(directory);
        using var bitmap = new SKBitmap(w, h);
        bitmap.Pixels = Array.ConvertAll(pixels, p => new SKColor(Channel(p.X), Channel(p.Y), Channel(p.Z)));
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = new FileStream(Path.Combine(directory, name + ".png"), FileMode.CreateNew, FileAccess.Write);
        png.SaveTo(stream);
        static byte Channel(float x) => (byte)Math.Round(Math.Clamp(x <= 0.0031308f ? 12.92f * x :
            1.055f * MathF.Pow(x, 1 / 2.4f) - 0.055f, 0, 1) * 255);
    }
}
