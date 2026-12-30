using System.Numerics;
using Toy3D.Assets;
using Toy3D.Rendering;
using Toy3D.Scenes;
using Toy3D.Vulkan;
using static CoastFixture;
using static Tests;
using F = Toy3D.Scenes.RenderFeature;
using Kind = Toy3D.Rendering.CoastTerrain.Kind;

internal static class VegetationCases
{
    public static void Layout()
    {
        var culler = new CoastVisibility();
        static CoastTerrain.Item Item(Kind kind, float d) => new(new(d, 0, 0, 1), new(1, 0, 0, (float)kind), Vector4.One);
        foreach (var type in new[] { Kind.Pine, Kind.Impostor })
        foreach (bool cards in new[] { true, false })
        for (int i = 0; i <= 720; i++)
        {
            float distance = i / 10f;
            culler.Build([Item(type, distance), Item(Kind.Grass, distance)], Matrix4x4.Identity, default, false, cards, false);
            var g = culler.Groups;
            Check((g[2].Count == 1) == (!cards || distance < 59));
            Check((g[3].Count == 1) == (cards && distance > 47));
            Check((culler.Overlap > 0) == (cards && distance is > 47 and < 59));
            Check(g[8].Count + g[9].Count == 1 && (g[9].Count == 1) == (cards && distance >= 59));
            Check((g[4].Count == 1) == (distance <= 43) && (g[10].Count == 1) == (distance < 22));
        }
        foreach (float y in new[] { 100f, -100f })
        {
            culler.Build([Item(Kind.Impostor, 0)], Matrix4x4.Identity, new(0,y,0), false, true, false);
            Check(culler.Groups[2].Count == 1 && culler.Groups[3].Count == 0, "Vertical view uses volume geometry");
        }
        using var terrain = new CoastTerrain();
        using var assets = new AssetManager();
        var world = new Coast { Terrain = true, Beacon = true, UsePvs = false };
        world.SetFeature(F.PCG, false);
        var before = new Dictionary<Vector2, float>();
        foreach (bool clipmap in new[] { true, false })
        {
            world.SetFeature(F.GeometryClipmap, clipmap);
            terrain.Update(new(31.999f, 30, -0.001f), world, assets, false);
            before.Clear();
            for (int z = -96; z <= 96; z++)
            for (int x = -96; x <= 96; x++)
            {
                var p = new Vector2(x + 32.25f, z + 0.25f);
                if (!terrain.TryHeight(p, out float h)) throw new InvalidDataException("Missing LOD sample.");
                before.Add(p, h);
            }
            terrain.Update(new(32.001f, 30, 0.001f), world, assets, false);
            float maximum = 0, near = 0;
            double squared = 0;
            Vector2 worst = default;
            foreach (var (point, old) in before)
            {
                if (!terrain.TryHeight(point, out float h)) throw new InvalidDataException("Missing LOD sample after shift.");
                float error = Math.Abs(h-old);
                if (error > maximum) (maximum, worst) = (error, point);
                squared += error*error;
                if (Vector2.Distance(point,new(32,0)) < 20) near = Math.Max(near,error);
            }
            double rms = Math.Sqrt(squared / before.Count);
            Console.WriteLine($"[Check] Clipmap {clipmap} LOD crossing, near {near:F6} m, RMS {rms:F4} m, max {maximum:F4} m at {worst}");
            Check(near < 0.0001f && rms < 0.10 && maximum < 1.5);
        }
    }

    public static void Gpu(string? directory)
    {
        using var f = new CoastFixture(directory);
        using var atlas = new RenderReadback(f.Device, CoastRenderer.TreeTexels * 16);
        using var counters = new RenderReadback(f.Device, 128 * 4);
        uint[] Counts(F feature)
        {
            f.Draw(feature, capture: cmd => counters.Copy(cmd, f.Device.Landscape!.DrawCommands));
            return counters.Read<uint>();
        }
        var sky = f.Coast.Sky;
        sky.CloudCover = 0;
        var wind = f.Coast.Effects!;
        wind.Wind = new(5, 2);
        var billboard = f.Draw(F.Billboard, capture: cmd =>
            atlas.Copy(cmd, f.Device.Landscape!.TerrainBuffer, CoastRenderer.TreeBase * 16));
        f.Save("Cards", billboard);
        var cells = atlas.Read<Vector4>();
        int occupied = 0;
        for (int j = 0; j < 8; j++)
        {
            var view = cells.AsSpan(j*48*96, 48*96).ToArray();
            Check(view.All(v => float.IsFinite(v.LengthSquared()) && v.W is 0 or 1 && v.X*v.X+v.Y*v.Y <= 1.001f));
            int covered = view.Count(p => p.W == 1);
            Check(covered is > 300 and < 3100 && view.Any(p => p.Z < 0), $"View {j} occupied {covered}");
            occupied += covered;
            var next = cells.AsSpan(((j+1)%8)*48*96,48*96);
            Check(!view.AsSpan().SequenceEqual(next));
        }
        Console.WriteLine($"[Check] Impostor coverage {occupied}/{cells.Length} atlas texels");
        Check(billboard.Any(p => p.X > 0.2f && p.Y > 0.15f && p.Z > 0.14f));
        var foliage = f.Draw(F.Foliage);
        var grass = f.Draw(F.Grass);
        f.Tick(0.09);
        Check(Difference(grass, f.Draw(F.Grass)) > 0.0001);
        Check(Difference(foliage, f.Draw(F.Foliage)) > 0.0001);
        wind.Wind = Vector2.Zero;
        var still = f.Draw(F.Foliage);
        f.Tick(0.09);
        Check(Difference(still, f.Draw(F.Foliage)) < 0.0001);
        f.World.SetFeature(F.OcclusionCulling, false);
        var gpu = Counts(F.Impostor);
        Check(gpu[109] > 0 && gpu[3*8+1] > 0 && gpu[9*8+1] > 0);
        f.World.SetFeature(F.GPUDriven, false);
        var cpu = Counts(F.Impostor);
        for (int i=0; i<13; i++) Check(gpu[8*i+1] == cpu[8*i+1], $"CPU draw group {i}");
        Check(gpu[109] == cpu[109]);
        f.World.SetFeature(F.GPUDriven, true);
        f.World.SetFeature(F.Impostor, false);
        var mesh = Counts(F.Foliage);
        Check(mesh[25] == 0 && mesh[73] == 0 && mesh[17] == gpu[17]+gpu[25]-gpu[109]);
        f.World.SetFeature(F.Impostor, true);
        f.World.GrassDensity = 0.5f;
        var half = Counts(F.Grass);
        f.World.GrassDensity = 0;
        var zero = Counts(F.Grass);
        Check(zero[33] == 0 && zero[81] == 0 && half[33] > 0 && gpu[33] > half[33]);
        f.World.GrassDensity = 1;
        f.World.TreeDensity = 0;
        var barren = Counts(F.Foliage);
        Check(barren[17]+barren[25]+barren[65]+barren[73] == 0);
        Console.WriteLine($"[Check] Grass {gpu[33]} -> {half[33]} -> 0, tree overlap {gpu[109]}");
        f.World.TreeDensity = 1;
        f.World.SetFeature(F.OcclusionCulling, true);
        f.Save("Vegetation", f.Draw());
        Origins(f);
    }

    private static void Origins(CoastFixture f)
    {
        var material = f.Scene.CreateMaterial("Origin reference");
        material.Tint = new(0.82f, 0.12f, 0.47f, 1);
        var card = f.Scene.CreateMesh(Primitive.Cube, material);
        card.Transform.Scale = new(0.67f, 0.72f, 0.12f);
        card.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(0.52f, 0.24f, 0.02f);
        f.Camera.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.245f);
        f.World.View = CoastView.Albedo;
        f.World.SetFeature(F.PCG, false);
        f.World.SetFeature(F.WorldStreaming, false);
        f.World.SetFeature(F.OcclusionCulling, false);
        int[]? reference = null;
        foreach (float x in new[] { 0, -0.25f, 127.75f, 128.25f, -127.75f, -128.25f, 1000000.25f, -1000000.25f,
                     4000000.25f, -4000000.25f })
        {
            f.Camera.Position = new(x, 800, -x);
            card.Transform.Position = f.Camera.Position + new Vector3(-1,0,-4);
            var image = f.Draw();
            var covered = Enumerable.Range(0,image.Length).Where(i => Vector4.Distance(image[i], material.Tint) < 0.002).ToArray();
            Check(covered.Length > 1000, $"Lost distant object at {x}");
            reference ??= covered;
            Check(reference.SequenceEqual(covered), $"Silhouette changed at {x}, {covered.Length} vs {reference.Length}");
        }
        Console.WriteLine($"[Check] Origin-independent silhouette {reference!.Length} pixels up to +/-4000 km");
        f.World.SetFeature(F.WorldStreaming, true);
        f.World.View = CoastView.Beauty;
        f.Camera.Position = new(0, 350, 0);
        f.Camera.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI/2);
        f.Scene.Delete(card);
        foreach (bool rings in new[] { true, false })
        {
            f.World.SetFeature(F.GeometryClipmap, rings);
            var lod = f.Draw(F.TerrainLOD);
            f.Save(rings ? "Rings" : "Quadtree", lod);
            // Downward view, fully within the coverage of the outer pages. A gap would read as sky.
            Check(lod.All(p => p.X+p.Y+p.Z > 0.01f), $"Terrain coverage gap, clipmap {rings}");
        }
    }
}
