using System.Numerics;
using RuntimeProfiling;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Core;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;
using static Tests;

internal static class SurfaceCases
{
    public static void Run(string? output)
    {
        const int w = 768, h = 432;
        using var temp = new TestDirectory();
        var project = ProjectPaths.Create(temp.Root, "Surface");
        var builder = new ProjectBuilder(project);
        string file = ProjectPaths.Resolve(project.Sources, "Glaze.shadergraph");
        var glaze = new ShaderGraph(1, ShaderGraph.Iridescent());
        File.WriteAllBytes(file, glaze.Save());
        var bands = new ShaderGraph(1, ShaderGraph.Bands());
        File.WriteAllBytes(ProjectPaths.Resolve(project.Sources, "Bands.shadergraph"), bands.Save());
        var catalog = builder.Build().Catalog;
        using var assets = new AssetManager(project, 0);
        using var scene = new SceneWorld();
        var camera = scene.Settings.MainCamera = scene.Add<Camera>(scene.Create("Lens"));
        camera.Node.Transform.Position = new(0, 0, 4);
        camera.Orthographic = true;
        camera.Height = 2.36f;
        var ice = scene.CreateMaterial("Glaze");
        ice.Shader = catalog["Glaze.shadergraph"].Id;
        var gold = scene.CreateMaterial("Bands");
        gold.Shader = catalog["Bands.shadergraph"].Id;
        var a = scene.CreateMesh(Primitive.Sphere, ice);
        a.Transform.Position = new(-1, 0, 0);
        a.Transform.Scale = new(1.9f);
        var b = scene.CreateMesh(Primitive.Sphere, gold);
        b.Transform.Position = new(1, 0, 0);
        b.Transform.Scale = new(1.9f);
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(scene, assets));
        engine.Start();
        using var frame = new SceneFrame(assets);
        using var gpu = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(gpu, w, h);
        Vector4[] Draw(string name)
        {
            frame.Build(scene, (float)w / h);
            gpu.PrewarmAsync(frame, Silk.NET.Vulkan.Format.R32G32B32A32Sfloat).GetAwaiter().GetResult();
            var pixels = target.DrawScene(frame).ToArray();
            Check(pixels.All(c => float.IsFinite(c.LengthSquared())));
            if (output != null) VisibilityCases.Save(output, name, pixels, w, h);
            return pixels;
        }
        static int Changed(Vector4[] x, Vector4[] y) => x.Where((p, i) => Vector4.Distance(p, y[i]) > 0.01f).Count();
        var start = Draw("forward");
        Check(frame.SurfacePrograms.Count == 0 && assets.ResidentCount == 2);
        Check(start.Count(p => p.Z > 1.5f * p.X && p.Z > 0.18f) > 9000);
        Check(start.Count(p => p.X > 1.3f * p.Z && p.X > 0.2f) > 9000);
        for (int i = 0; i < 12; ++i) engine.Tick(0.1);
        var moved = Draw("animated");
        int motion = Changed(start, moved);
        Check(motion > 30000 && Draw("paused").SequenceEqual(moved));
        using (var lease = assets.Shader(ice.Shader))
        using (var preview = new MaterialPreview(224))
        {
            var sphere = preview.Render(lease.Value, 0.65f).ToArray();
            var quad = preview.Render(lease.Value, 0.65f, false).ToArray();
            Check(Changed(sphere, quad) > 12000);
            if (output != null) VisibilityCases.Save(output, "preview", sphere, 224, 224);
        }
        var coast = scene.Add<Coast>(scene.Create("Coast"));
        coast.Animate = false;
        var film = scene.Add<CoastFilm>(coast.Node);
        film.Reconstruction = Reconstruction.Native;
        var surface = Draw("deferred");
        Check(frame.SurfacePrograms.Count == 2 && assets.ResidentCount == 4);
        Check(frame.SurfacePrograms.All(p => p.Key.Interface.Definition.EnabledKeywords is ["DEFERRED"] &&
            p.Value!.Interface.Definition.EnabledKeywords is ["SHADOW"]));
        ice.Shader = Guid.Empty;
        var plain = Draw("plain");
        int changed = Changed(plain, surface);
        Check(changed > 9000 && frame.SurfacePrograms.Count == 1);
        ice.Shader = catalog["Glaze.shadergraph"].Id;
        coast.SetFeature(RenderFeature.Deferred, false);
        var realtime = Draw("realtime");
        Check(frame.SurfacePrograms.Keys.All(p => p.Interface.Definition.EnabledKeywords is ["FORWARD"]));
        gold.Transparent = true;
        gold.Tint = new(1, 1, 1, 0.34f);
        var transparent = Draw("transparent");
        Check(frame.TransparentBatches.Single().Shader.Interface.Definition.EnabledKeywords is ["TRANSPARENT"] &&
            assets.ResidentCount == 3 && Changed(transparent, realtime) > 5000);
        coast.SetFeature(RenderFeature.OIT, false);
        Draw("alpha");
        File.WriteAllBytes(file, new ShaderGraph(1, [
            new(1, SurfaceOp.Constant, 0, 0, Value: new(1, 0.01f, 0.02f, 1)), new(2, SurfaceOp.BaseColor, 0, 0, 1),
            new(3, SurfaceOp.Constant, 0, 0, Value: new(3)), new(4, SurfaceOp.Emission, 0, 0, 3)]).Save());
        builder.Build();
        assets.Reload();
        var hot = Draw("reload");
        Check(Changed(hot, transparent) > 25000 && hot[h / 2 * w + w / 4].X > hot[h / 2 * w + w / 4].Z);
        frame.Dispose();
        Check(assets.ResidentCount == 0);
        Console.WriteLine($"[Shader graph] {gpu.DeviceName} · animated {motion}, deferred {changed}, released all shader leases");
    }
}
