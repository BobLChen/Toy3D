using System.Numerics;
using RuntimeProfiling;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;
using static Tests;
using F = Toy3D.Scenes.RenderFeature;

internal static class SceneRenderingCases
{
    public static void RoundTrip()
    {
        using var scene = new SceneWorld();
        var node = scene.Create("Rendering");
        var settings = scene.Add<Coast>(node);
        var effects = scene.Add<CoastEffects>(node);
        Check(!settings.Terrain && !settings.Beacon && effects.Emitter == Vector3.Zero &&
            effects.DistortionSource == Vector3.Zero && effects.SprayCenter == Vector2.Zero);
        effects.SprayCenter = new(0.5f, -3.75f);
        effects.SprayRadius = 0.25f;
        var ids = Enum.GetValues<F>().Where(f => f != F.None).ToArray();
        foreach (var feature in ids)
        {
            settings.DebugFeature = feature;
            settings.SetFeature(feature, false);
            var bytes = scene.Serialize();
            using var copy = SceneWorld.Deserialize(bytes);
            var stored = copy.Nodes.Single().Get<Coast>()!;
            var spray = copy.Nodes.Single().Get<CoastEffects>()!;
            Check(stored.DebugFeature == feature && stored.DisabledFeatures.SequenceEqual([feature]));
            Check(ids.All(f => stored.IsEnabled(f) == (f != feature)));
            Check(spray.SprayRadius == effects.SprayRadius && spray.SprayCenter == effects.SprayCenter);
            Check(copy.Serialize().SequenceEqual(bytes));
            settings.SetFeature(feature, true);
        }
        using var legacy = SceneWorld.Load("Examples/Headland/Assets/Headland.toy3d");
        var old = legacy.Nodes.Select(n => n.Get<Coast>()).Single(c => c != null)!;
        var fx = legacy.Nodes.Select(n => n.Get<CoastEffects>()).Single(c => c != null)!;
        Check(old.Terrain && old.Beacon && fx.SprayCenter == new Vector2(-10, -18) && fx.SprayRadius == 9.1f);
        Check(fx.Emitter == new Vector3(-15.55f,9.72f,-17.3f) && fx.DistortionSource == new Vector3(-10,18.87f,-18));
        old.Terrain = old.Beacon = false;
        fx.SprayCenter = Vector2.Zero;
        using var reopened = SceneWorld.Deserialize(legacy.Serialize());
        Check(reopened.Nodes.Any(n => n.Get<Coast>() is { Terrain: false, Beacon: false }));
        Check(reopened.Nodes.Any(n => n.Get<CoastEffects>()?.SprayCenter == Vector2.Zero));
    }

    public static void OrdinaryScene(string? directory)
    {
        using var scene = new SceneWorld();
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var device = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        const int w = 513, h = 289, center = w*h/2;
        using var target = new FloatRenderTarget(device, w, h);
        var camera = scene.Add<Camera>(scene.Create("Camera"));
        camera.Node.Transform.Position = new(0,0,4);
        scene.Settings.MainCamera = camera;
        var node = scene.Create("Rendering");
        var settings = scene.Add<Coast>(node);
        var film = scene.Add<CoastFilm>(node);
        var lighting = scene.Add<CoastLighting>(node);
        var sky = scene.Add<SunAndSky>(node);
        sky.Hour = 11;
        film.Reconstruction = Reconstruction.Native;
        film.AutoExposure = false;
        film.FilmGrain = 0;
        lighting.Shadows = ShadowFilter.RayTraced;
        lighting.RayGI = true;
        lighting.Occlusion = AmbientOcclusion.RayTraced;
        Vector4[] Draw()
        {
            frame.Build(scene, (float)w/h);
            var image = target.DrawScene(frame).ToArray();
            Check(image.All(p => float.IsFinite(p.LengthSquared()) && p.W == 1));
            return image;
        }
        var background = Draw();
        Check(device.ResidentPages == 0 && device.RayTriangles == 0 && device.Statistics.Instances == 0);
        Check(!device.MeshShading && !device.VariableRateShading && device.ActiveCoast is { HardwareRays: false });
        Check(!device.Streaming && device.GrassClusters == 0 && device.Impostors == 0 && device.VisiblePages == 0);
        Check(device.Landscape!.TerrainBuffer.Size == 16);
        settings.View = CoastView.Depth;
        Check(Draw().All(p => p == Vector4.UnitW));
        var material = scene.CreateMaterial("Tile");
        material.Tint = new(0.93f,0.12f,0.05f,1);
        var cube = scene.CreateMesh(Primitive.Cube, material);
        settings.View = CoastView.Albedo;
        var color = Draw();
        Check(color[center].X > 0.9 && color[center].Y < 0.13 && color[0] == Vector4.UnitW);
        Check(device.Statistics is { Instances: 1, Triangles: 12 });
        Check(device.RayTriangles == (device.SupportsPathTracing ? 12 : 0));
        var capacity = device.Statistics.BufferCapacity;
        var rendererBytes = device.Landscape!.BufferBytes;
        settings.View = CoastView.Beauty;
        var beauty = Draw();
        Check(Vector4.Distance(beauty[center],background[center]) > 0.05);
        if (directory != null) VisibilityCases.Save(directory,"UserScene",beauty,w,h);
        material.Transparent = true;
        material.Tint = material.Tint with { W = 0.5f };
        var transparent = Draw();
        Check(device.RayTriangles == 0 && !device.ActiveCoast!.Value.HardwareRays);
        Check(Vector4.Distance(transparent[center],background[center]) > 0.01);
        Check(Vector4.Distance(transparent[center],beauty[center]) > 0.01);
        material.Transparent = false;
        material.Tint = material.Tint with { W = 1 };
        settings.SetFeature(F.Deferred,false);
        Draw();
        Check(device.ActiveCoast is { Deferred: false, Shadows: ShadowFilter.PCSS });
        settings.SetFeature(F.Deferred,true);
        settings.Terrain = true;
        Draw();
        Check(device.ResidentPages == CoastTerrain.Capacity && device.Statistics.BufferCapacity > capacity);
        Console.WriteLine($"[Check] {device.DeviceName} · scene pools {capacity} B, with terrain {device.Statistics.BufferCapacity} B");
        settings.Beacon = true;
        settings.Terrain = false;
        Draw();
        Check(device.ResidentPages == 0 && (!device.SupportsPathTracing || device.RayTriangles > 12));
        settings.Beacon = false;
        var restored = Draw();
        Console.WriteLine($"[Check] Restored scene {device.Statistics}, renderer {rendererBytes} -> {device.Landscape!.BufferBytes} B");
        Check(device.Landscape!.BufferBytes == rendererBytes && device.Statistics.Instances == 1);
        // Shared upload storage retains at most one empty 1 MB page after a large upload.
        Check(device.Statistics.BufferCapacity <= capacity + 1024 * 1024);
        Check(CoastFixture.Difference(restored, beauty) < 0.0001);
        scene.Delete(cube);
        Check(CoastFixture.Difference(Draw(), background) < 0.0001 && device.RayTriangles == 0);
        settings.Enabled = false;
        Draw();
        Check(device.ActiveCoast == null && device.Landscape == null);
        settings.Enabled = true;
        Check(CoastFixture.Difference(Draw(), background) < 0.0001);
    }
}
