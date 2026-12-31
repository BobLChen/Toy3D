using System.Numerics;
using RuntimeProfiling;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Core.Geometry;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;
using WestLake;
using F = Toy3D.Scenes.RenderFeature;
using static Tests;

internal static class RenderingCases
{
    public static void Geometry(Lake original, string directory)
    {
        var lake = new Lake();
        int boundary = LakeMesh.Side;
        // Three stones straddle the boundary. The two chunks each
        // expose five merged rectangles with no internal seam.
        for (int x = boundary - 2; x <= boundary; ++x)
            lake.Blocks[Lake.Index(x, 4, 8)] = (byte)Tile.Gold;
        var left = new LakeMesh(lake, 0);
        var right = new LakeMesh(lake, 1);
        Check(left.Triangles == 10 && right.Triangles == 10);
        Check(left.Parts.Length == 1);
        var part = left.Parts[0].Dry;
        Check(part.Instance.Surface.Y == 1 && part.Instance.Surface.X < .25f);
        Check(part.Instance.Model.Translation == -LakeRenderer.Origin);
        Check(ReferenceEquals(part.Albedo, right.Parts[0].Dry.Albedo));
        Check(part.Mesh.Bounds[0].Max == new Vector3(boundary, 5, 9));
        lake.Blocks[Lake.Index(boundary, 4, 8)] = (byte)Tile.Air;
        Check(new LakeMesh(lake, 0).Triangles == 12);
        lake.Blocks[Lake.Index(boundary, 4, 8)] = (byte)Tile.Lantern;
        right = new LakeMesh(lake, 1);
        Check(right.Lamps.Single() == new Cell(boundary, 4, 8));
        Check(right.Parts[0].Dry.Instance.Emission.X > 1);
        for (int y = 0; y < 12; ++y)
        for (int z = 0; z < 20; ++z)
            lake.Blocks[Lake.Index(32, y, z)] = (byte)Tile.Slate;
        var pvs = new LakeVisibility(lake);
        var eye = new Vector3(8, 5, 8);
        var source = new Bounds(eye, eye + Vector3.One);
        var target = part.Mesh.Bounds[0];
        Check(pvs.Occluded(source, target) && pvs.Occluded(target, source));
        var set = pvs.Hidden(eye, [part]);
        Check(set[0] && ReferenceEquals(set, pvs.Hidden(eye + Vector3.One, [part])));
        Check(!pvs.Hidden(eye + Vector3.UnitY * 32, [part])[0]);
        lake.Blocks[Lake.Index(32, 4, 8)] = (byte)Tile.Air;
        pvs.Refresh(lake, 32, 8);
        Check(!pvs.Hidden(eye, [part])[0]);
        lake.Blocks[Lake.Index(32, 4, 8)] = (byte)Tile.Water;
        pvs.Refresh(lake, 32, 8);
        Check(!pvs.Occluded(source, target));

        var game = new Explorer(original);
        using var renderer = new LakeRenderer(game);
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        void Build() => renderer.Build(frame, 16f / 9, false, 0);
        Build();
        Check(frame.Coast is { Rays: true, GpuDriven: true, HiZ: true, Cull: true });
        Check(frame.LocalLightCount > 3 && frame.LocalShadowCount > 0);
        Check(frame.OpaqueCount == renderer.Parts && renderer.Hidden > 0);
        Check(frame.TraceObjects.Count == renderer.Parts && frame.Instances.Length < renderer.Parts);
        Check(frame.TraceObjects.Sum(o => o.Mesh.Parts[o.Part].IndexCount / 3) == renderer.Triangles);
        Check(Enumerable.Range(0, renderer.Parts).Count(frame.HiddenByPvs) == renderer.Hidden);
        long history = frame.StreamRevision;
        Build();
        Check(frame.StreamRevision == history);
        Check(LakeRenderer.Features.Length == LakeRenderer.Pages.Length * LakeRenderer.PerPage);
        Check(LakeRenderer.Features.DistinctBy(f => f.Option).Count() == LakeRenderer.Features.Length);
        Check(LakeRenderer.Features.DistinctBy(f => f.Feature).Count() == LakeRenderer.Features.Length);
        Check(!renderer.PreferencesChanged && renderer.Preset == 2 && !renderer.Custom);
        string settings = Path.Combine(directory, "graphics.json");
        for (int preset = 0; preset < LakeRenderer.Presets.Length; ++preset)
        {
            renderer.ApplyPreset(preset);
            Check(!renderer.Custom);
            Check(LakeRenderer.Features.All(f => renderer.Enabled(f.Feature) == (preset >= f.Minimum)));
            renderer.Toggle(RenderFeature.GI);
            renderer.Toggle(RenderFeature.None);
            Check(renderer.PreferencesChanged && renderer.Custom);
            renderer.StorePreferences(settings);
            Check(!renderer.PreferencesChanged);
            renderer.ApplyPreset(2);
            renderer.RestorePreferences(settings);
            Check(!renderer.PreferencesChanged && renderer.Custom && renderer.Preset == preset);
            Check(!renderer.Enabled(RenderFeature.None) && renderer.Enabled(RenderFeature.GI) == (preset == 0));
            Check(renderer.Enabled(RenderFeature.SSGI) == renderer.Enabled(RenderFeature.GI));
        }
        File.WriteAllText(settings, """{"Version":1,"Preset":0,"Disabled":["unknown"]}""");
        Reject<InvalidDataException>(() => renderer.RestorePreferences(settings));
        Check(renderer.Preset == 2 && renderer.Custom);
        File.WriteAllText(settings, """{"Version":1,"Preset":3,"Disabled":[]}""");
        Reject<InvalidDataException>(() => renderer.RestorePreferences(settings));
        Reject<ArgumentOutOfRangeException>(() => renderer.ApplyPreset(-1));
        renderer.ApplyPreset(2);
        if (OperatingSystem.IsWindows())
        {
            using var hud = new Hud(game);
            var size = new Vector2(1180, 676);
            foreach (int scale in new[] { 1, 2 })
            {
                void Draw(bool panel) => hud.Draw(frame, 1180 * scale, 676 * scale, false, !panel, null, renderer, panel: panel);
                Draw(false);
                Check(hud.Click(new(757, 150), size) == 2);
                Draw(true);
                for (int page = 0; page < LakeRenderer.Pages.Length; ++page)
                {
                    int tab = hud.Click(new(224, 196 + 56 * page), size);
                    Check(tab == Hud.TabStart + page);
                    hud.Activate(tab, renderer);
                    Draw(true);
                    Check(hud.Page == page);
                    for (int i = 0; i < LakeRenderer.PerPage; ++i)
                    {
                        int row = hud.Click(new(974, 205 + i * 60), size);
                        Check(row == page * LakeRenderer.PerPage + i);
                        var feature = LakeRenderer.Features[row].Feature;
                        bool enabled = renderer.Enabled(feature);
                        hud.Activate(row, renderer);
                        Check(renderer.Enabled(feature) != enabled && renderer.Custom);
                        hud.Activate(row, renderer);
                        Check(renderer.Enabled(feature) == enabled && !renderer.Custom);
                    }
                }
                Check(hud.Click(new(498, 567), size) == Hud.NextView && hud.Click(new(940, 588), size) == Hud.Done);
                hud.Activate(Hud.NextView, renderer);
                Draw(true);
                Check(renderer.View == 1 && hud.Click(new(660, 567), size) == Hud.FinalView);
                hud.Activate(Hud.FinalView, renderer);
                Check(renderer.View == 0);
                for (int i = 0; i < 3; i++)
                {
                    int preset = hud.Click(new(714 + 110 * i, 78), size);
                    Check(preset == Hud.PresetStart + i);
                    hud.Activate(preset, renderer);
                    Check(renderer.Preset == i);
                }
                for (int i = 0; i < 4; i++)
                {
                    hud.Activate(hud.Click(new(535, 140), size), renderer);
                    Check((int)game.Period == (i + 1) % 4);
                }
                for (int i = 0; i < 3; i++)
                {
                    hud.Activate(hud.Click(new(805, 140), size), renderer);
                    Check((int)game.Conditions == (i + 1) % 3);
                }
            }
        }
        game.LandOnBridge();
        game.Aim(game.Eye + new Vector3(0, -2, -3));
        game.Selected = 8;
        Build();
        int lamps = frame.LocalLightCount;
        int triangles = renderer.Triangles;
        Check(game.Use(1));
        Build();
        Check(renderer.Triangles != triangles && frame.StreamRevision != history);
        Check(frame.LocalLightCount == lamps + 1);
        game.Undo();
        Build();
        Check(renderer.Triangles == triangles && frame.LocalLightCount == lamps);
        game.Snow = true;
        var meshes = frame.TraceObjects.Select(o => o.Mesh).ToArray();
        Build();
        Check(frame.TraceObjects.Select(o => o.Mesh).SequenceEqual(meshes));
        Check(frame.Coast?.Sky.Weather == Weather.Snow);
    }

    public static void Gpu(Lake lake)
    {
        const int width = 640, height = 360;
        var game = new Explorer(lake) { Evening = true };
        using var renderer = new LakeRenderer(game);
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var device = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(device, width, height);
        Vector4[] Draw(int samples = 2)
        {
            renderer.Build(frame, (float)width / height, false, .5f);
            var image = target.DrawScene(frame, samples).ToArray();
            Check(image.All(p => float.IsFinite(p.LengthSquared()) && p.W == 1));
            return image;
        }
        void View(string name) => renderer.SetView(Array.FindIndex(LakeRenderer.Views, v => v.Command == name));
        static int Changed(Vector4[] a, Vector4[] b, float threshold = .03f) =>
            a.Zip(b, (x, y) => Vector4.DistanceSquared(x, y)).Count(v => v > threshold * threshold);

        var beauty = Draw(8);
        Check(device.ActiveCoast is { Deferred: true, GpuDriven: true, Active: Reconstruction.TAA });
        Check(device.ActiveCoast?.HardwareRays == device.SupportsPathTracing);
        if (device.SupportsPathTracing) Check(device.RayTriangles == renderer.Triangles);
        Check(device.IndirectInstances == renderer.Parts && !device.Landscape!.HistoryReset);
        Check(device.Statistics.DrawCalls < 2 * renderer.Parts + 3 * LakeMesh.Count + 100);
        Console.WriteLine($"[WestLake] {device.DeviceName} · RT {device.RayTriangles} · indirect {device.IndirectInstances} · lights {frame.LocalLightCount} · draws {device.Statistics.DrawCalls}");
        renderer.Toggle(RenderFeature.RayTracing);
        var raster = Draw(8);
        Check(device.ActiveCoast is { HardwareRays: false, Shadows: ShadowFilter.PCSS, Occlusion: AmbientOcclusion.GTAO });
        Check(device.RayTriangles == 0);
        if (device.SupportsPathTracing)
        {
            int rays = Changed(beauty, raster);
            Console.WriteLine($"[WestLake] RT changed {rays} pixels");
            Check(rays > 500);
        }
        renderer.Toggle(RenderFeature.TAA);
        var reference = Draw();
        Check(device.ActiveCoast?.Active == Reconstruction.Native);
        int taa = Changed(raster, reference);
        Console.WriteLine($"[WestLake] TAA changed {taa} pixels");
        Check(taa > 500);
        foreach (var feature in new[] { RenderFeature.None, RenderFeature.SSR, RenderFeature.PBR })
        {
            renderer.Toggle(feature);
            var off = Draw();
            if (feature == RenderFeature.None) Check(frame.LocalLightCount == 0);
            int changed = Changed(reference, off);
            Console.WriteLine($"[WestLake] {(feature == RenderFeature.None ? "Lights" : feature)} changed {changed} pixels");
            Check(changed > 500);
            renderer.Toggle(feature);
        }
        // Keep the phase, pose and exposure fixed. Native reconstruction also freezes the ray sequence.
        // Near the camera ray-traced shadows replace the cascades. Test CSM on the PCSS path.
        game.Travel(1);
        game.Period = LakeTime.Afternoon;
        Compare(F.CSM, Draw());
        game.Travel(0);
        game.Period = LakeTime.Sunset;
        renderer.Toggle(F.RayTracing);
        void Compare(F feature, Vector4[] basis, float threshold = .015f)
        {
            renderer.Toggle(feature);
            var variant = Draw();
            int diff = Changed(basis, variant, threshold);
            Console.WriteLine($"[Settings] {feature} changed {diff} pixels");
            Check(diff > 60, $"No visible difference for {feature}");
            renderer.Toggle(feature);
        }
        var sunset = Draw();
        foreach (var feature in new[] { F.AtmosphericScattering, F.Rayleigh, F.Mie, F.VolumetricCloud,
            F.VolumetricFog, F.HeightFog, F.Bloom, F.LensFlare, F.Vignette, F.ColorGrading, F.Sharpen,
            F.FFTOcean, F.GerstnerWave, F.IBL, F.GI, F.RTAO, F.AutoExposure })
            Compare(feature, sunset);
        // Isolate scattering by local lights and the projected cloud shadow from the sky itself.
        sunset = Draw();
        var sky = frame.Coast!.Sky;
        float scatter = sky.LocalLightScattering;
        sky.LocalLightScattering = 0;
        var noLampMist = Draw();
        sky.LocalLightScattering = scatter;
        int haze = Changed(sunset, noLampMist, .002f);
        Console.WriteLine($"[Settings] Local light scattering changed {haze} pixels");
        Check(haze > 100);
        // Use the overcast snow sky so a cloud is above the bridge. Keep flakes out of the comparison.
        game.Period = LakeTime.Afternoon;
        game.Conditions = Weather.Snow;
        renderer.Set(F.GPUParticle, false);
        var day = Draw();
        float shadow = sky.CloudShadowStrength;
        sky.CloudShadowStrength = 0;
        var noShadow = Draw();
        sky.CloudShadowStrength = shadow;
        int shadows = Changed(day, noShadow, .002f);
        Console.WriteLine($"[Settings] Cloud shadows changed {shadows} pixels");
        Check(shadows > 100);
        renderer.Set(F.GPUParticle, true);
        game.Period = LakeTime.Sunset;
        game.Conditions = Weather.Rain;
        var wet = Draw();
        Check(Changed(sunset, wet) > width * height / 4);
        Compare(F.GPUParticle, wet);
        Compare(F.Weather, wet);
        game.Conditions = Weather.Clear;
        var submerged = new Vector3(449.5f, 14.3f, 314.5f);
        game.Travel(new Lookout("水下", submerged, Explorer.Spots[0].Aim));
        Check(game.Eye == submerged);
        Compare(F.Underwater, Draw());
        game.Travel(0);
        renderer.Set(F.MotionBlur, true);
        Draw();
        game.Turn(.035f, 0);
        var blurred = Draw(1);
        renderer.Set(F.MotionBlur, false);
        game.Travel(0);
        Draw();
        game.Turn(.035f, 0);
        Check(Changed(blurred, Draw(1), .01f) > 100);
        game.Travel(0);
        Vector4[]? lastPreset = null;
        for (int preset = 0; preset < LakeRenderer.Presets.Length; ++preset)
        {
            renderer.ApplyPreset(preset);
            var presetImage = Draw(5);
            Check(device.ActiveCoast?.HardwareRays == (preset == 2 && device.SupportsPathTracing));
            if (lastPreset != null) Check(Changed(lastPreset, presetImage) > 500);
            lastPreset = presetImage;
        }
        renderer.Toggle(F.TAA);
        renderer.Toggle(F.RayTracing);
        View("deferred");
        var gbuffer = Draw();
        Check(Changed(reference, gbuffer) > width * height / 2);
        View("hits");
        var hits = Draw();
        Check(hits.Count(p => p.Z > .25f && p.Z > p.X * 1.5f) > 500);
        View("normal");
        // Geometry-only output is independent of time, lighting and reflection sampling.
        for (int i = 0; i <= Explorer.Spots.Length; ++i)
        {
            if (i == Explorer.Spots.Length) game.LandOnBridge(); else game.Travel(i);
            var culled = Draw(4);
            int hidden = renderer.Hidden;
            int occluded = device.OccludedInstances;
            renderer.Toggle(RenderFeature.PVS);
            var withoutPvs = Draw();
            Check(renderer.Hidden == 0);
            renderer.Toggle(RenderFeature.HiZ);
            var withoutDepth = Draw();
            renderer.Toggle(RenderFeature.GPUDriven);
            var cpu = Draw();
            Check(device.IndirectInstances == 0 && device.ActiveCoast?.GpuDriven == false);
            int pvs = Changed(culled, withoutPvs), depth = Changed(withoutPvs, withoutDepth);
            int indirect = Changed(withoutDepth, cpu);
            Console.WriteLine($"[WestLake] spot {i} · PVS {hidden} · Hi-Z {occluded} · mismatched normals {pvs}/{depth}/{indirect}");
            Check(pvs == 0 && depth < 10 && indirect < 10);
            if (i == 0) Check(hidden > 0 && occluded > 0);
            renderer.Toggle(RenderFeature.PVS);
            renderer.Toggle(RenderFeature.HiZ);
            renderer.Toggle(RenderFeature.GPUDriven);
        }
        View("beauty");
        renderer.Toggle(RenderFeature.RayTracing);
        renderer.Toggle(RenderFeature.TAA);
        game.Aim(game.Eye + new Vector3(0, -2, -3));
        game.Selected = 8;
        var initial = Draw(3);
        Check(game.Use(1));
        var edited = Draw(1);
        Check(device.Landscape!.HistoryReset && Changed(initial, edited) > 500);
        if (device.SupportsPathTracing) Check(device.RayTriangles == renderer.Triangles);
        game.Undo();
        Draw(3);
        Check(!device.Landscape.HistoryReset);
        using var classic = assets.BuiltInShader("westLake");
        var volume = new Volume(lake);
        var view = game.Camera((float)width / height, false);
        frame.BuildProcedural(view, classic.Value, volume.Texture,
            new(view.World, new(-1, -1, -1, .5f), new(0, 1)));
        var legacy = target.DrawScene(frame, 2).ToArray();
        Check(device.ActiveCoast == null && Changed(initial, legacy) > 500);
        game.Snow = true;
        var winter = Draw(3);
        Check(device.ActiveCoast is { Deferred: true, Active: Reconstruction.TAA });
        Check(Changed(winter, initial) > 500);
    }
}
