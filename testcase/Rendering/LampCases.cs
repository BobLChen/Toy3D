using System.Numerics;
using RuntimeProfiling;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Core.Geometry;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;
using static Tests;

internal static class LampCases
{
    public static void Run(string? directory, string? profile = null)
    {
        const int w = 768, h = 432;
        using var scene = new SceneWorld();
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var device = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf, profile);
        using var target = new FloatRenderTarget(device, w, h);
        var camera = scene.Add<Camera>(scene.Create("Camera"));
        scene.Settings.MainCamera = camera;
        static void Look(GameObject obj, Vector3 position, Vector3 center) =>
            obj.Transform.Local = Transform3.FromMatrix(Matrix4x4.CreateWorld(position, center - position, Vector3.UnitY));
        Look(camera.Node, new(0, 6, 8), new(0, 0.6f, 0));
        camera.FieldOfViewDegrees = 43;
        var node = scene.Create("Studio");
        var coast = scene.Add<Coast>(node);
        coast.Animate = coast.VariableRate = false;
        var film = scene.Add<CoastFilm>(node);
        film.Reconstruction = Reconstruction.Native;
        film.AutoExposure = film.Dither = false;
        film.Bloom = film.FilmGrain = film.LensFlare = film.MotionBlur = film.ChromaticAberration = film.Sharpen = 0;
        var sky = scene.Add<SunAndSky>(node);
        sky.Hour = 0;
        sky.CloudCover = sky.Haze = sky.HeightFog = sky.VolumeDensity = 0;
        var light = scene.Add<CoastLighting>(node);
        light.Shadows = ShadowFilter.Hard;
        light.Occlusion = AmbientOcclusion.Off;
        light.EnvironmentLight = light.ScreenGI = light.Reflections = light.RayGI = false;
        var clay = scene.CreateMaterial("Clay");
        clay.Tint = new(0.67f, 0.68f, 0.74f, 1);
        clay.Roughness = 0.75f;
        var tile = scene.CreateMesh(Primitive.Plane, clay);
        tile.Transform.Scale = new(28, 1, 28);
        var post = scene.CreateMesh(Primitive.Cube, clay);
        post.Transform.Position = new(-0.65f, 1, 0);
        post.Transform.Scale = new(1.35f, 2, 1.35f);
        post.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.45f);
        var ball = scene.CreateMesh(Primitive.Sphere, clay);
        ball.Transform.Position = new(1.45f, 0.86f, 1.4f);
        ball.Transform.Scale = new(1.72f);
        var lamp = scene.Add<LocalLight>(scene.Create("Key"));
        Look(lamp.Node, new(-3.8f, 4.4f, 2.7f), Vector3.Zero);
        lamp.Range = 13;
        lamp.Color = new(1, 0.52f, 0.22f);
        lamp.Intensity = 145;
        lamp.InnerDegrees = 50;
        lamp.OuterDegrees = 94;

        Vector4[] Draw(string? name = null)
        {
            frame.Build(scene, (float)w / h);
            var pixels = target.DrawScene(frame, 2).ToArray();
            Check(pixels.All(p => float.IsFinite(p.LengthSquared()) && p.W == 1));
            if (directory != null && name != null) VisibilityCases.Save(directory, name, pixels, w, h);
            return pixels;
        }
        int Occluded(Vector4[] clear, Vector4[] shaded) =>
            clear.Zip(shaded, (a, b) => a.X - b.X).Count(delta => delta > 0.08f);

        var unshadowed = Draw("lit");
        Check(device.RayTriangles == 0 && frame.LocalShadowCount == 0);
        lamp.Shadows = LocalShadow.ScreenSpace;
        var screen = Draw("screen");
        int contacts = Occluded(unshadowed, screen);
        Console.WriteLine($"[Lamp] Depth march darkened {contacts} pixels");
        Check(device.RayTriangles == 0 && frame.LocalShadowCount == 1 && contacts > 5000);
        // The projected floor immediately to the right of the box must receive contact shadow.
        int floor = 228 * w + 410;
        Check(unshadowed[floor].X - screen[floor].X > 0.1f);
        lamp.Shadows = LocalShadow.RayTraced;
        var hard = Draw("ray");
        int traced = Occluded(unshadowed, hard);
        Console.WriteLine($"[Lamp] Requested rays, hardware {device.SupportsPathTracing} · {traced} pixels · {device.RayTriangles} triangles");
        Check(traced > 100 && device.ActiveCoast?.HardwareRays == device.SupportsPathTracing);
        if (device.SupportsPathTracing) Check(device.RayTriangles > 12 && traced > 1000);
        else Check(CoastFixture.Difference(hard, screen) < 0.0001);
        lamp.ShadowRadius = 0.65f;
        var soft = Draw("soft");
        if (device.SupportsPathTracing)
        {
            int penumbra = 0;
            for (int i = 0; i < soft.Length; ++i)
                if (soft[i].X > hard[i].X + 0.025f && soft[i].X < unshadowed[i].X - 0.025f) penumbra++;
            Console.WriteLine($"[Lamp] Partial coverage inside hard edge: {penumbra} pixels");
            Check(penumbra > 200);
        }
        else Check(CoastFixture.Difference(screen, soft) < 0.0001);
        lamp.ShadowRadius = 0;
        Check(CoastFixture.Difference(hard, Draw()) < 0.0001);
        lamp.ShadowStrength = 0.5f;
        var partial = Draw();
        Check(CoastFixture.Difference(unshadowed, partial) > 0 && CoastFixture.Difference(partial, hard) > 0);
        lamp.ShadowStrength = 0;
        Check(CoastFixture.Difference(unshadowed, Draw()) < 0.0001 && device.RayTriangles == 0);
        lamp.ShadowStrength = 1;
        lamp.Type = LocalLightType.Spot;
        var spot = Draw("spot");
        lamp.Shadows = LocalShadow.Off;
        Check(Occluded(Draw(), spot) > 100);
        lamp.Shadows = LocalShadow.RayTraced;
        coast.SetFeature(RenderFeature.RayTracing, false);
        var fallback = Draw();
        Check(device.RayTriangles == 0 && Occluded(unshadowed, fallback) > 100);
        coast.SetFeature(RenderFeature.RayTracing, true);
        coast.SetFeature(RenderFeature.Deferred, false);
        var forward = Draw();
        Check(device.RayTriangles == 0 && frame.LocalShadowCount == 0);
        lamp.Shadows = LocalShadow.Off;
        Check(CoastFixture.Difference(forward, Draw()) < 0.0001);
        coast.SetFeature(RenderFeature.Deferred, true);
        lamp.Shadows = LocalShadow.RayTraced;
        lamp.Type = LocalLightType.Point;
        // Displace the key through the FP16 channel boundaries and finally to bit 31.
        for (int i = 0; i < 15; i++)
        {
            var tiny = scene.Add<LocalLight>(scene.Create("Near"));
            tiny.Node.Transform.Position = new(0, 4, 5);
            tiny.Range = 0.1f;
            tiny.Shadows = LocalShadow.RayTraced;
            if (i is 2 or 6)
            {
                lamp.ShadowRadius = 0.65f;
                Check(CoastFixture.Difference(soft, Draw()) < 0.0001);
                lamp.ShadowRadius = 0;
            }
        }
        Check(CoastFixture.Difference(hard, Draw()) < 0.0001 && frame.LocalShadowCount == 16);
        var rim = scene.Add<LocalLight>(scene.Create("Rim"));
        rim.Node.Transform.Position = new(3, 3, -2.5f);
        rim.Range = 11;
        rim.Color = new(0.09f, 0.42f, 1);
        rim.Intensity = 100;
        rim.Shadows = LocalShadow.RayTraced;
        Draw();
        Check(frame.LocalShadowCount == 16 && frame.LocalLightCount == 17);
        foreach (var n in scene.Nodes.Where(n => n.Name == "Near")) n.Active = false;
        lamp.ShadowRadius = 0.4f;
        rim.ShadowRadius = 0.35f;
        var dual = Draw("dual");
        Check(frame.LocalShadowCount == 2 && CoastFixture.Difference(hard, dual) > 0.01);
        post.Transform.Position += Vector3.UnitX * 1.4f;
        Check(CoastFixture.Difference(dual, Draw("moved")) > 0.005);
        lamp.ShadowRadius = -1;
        Reject<InvalidDataException>(() => scene.Serialize());
        lamp.ShadowRadius = 0;
        lamp.ShadowBias = float.NaN;
        Reject<InvalidDataException>(() => scene.Serialize());
    }
}
