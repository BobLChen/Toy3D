using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Security.Cryptography;
using RuntimeProfiling;
using Silk.NET.Vulkan;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;
using static Tests;
using F = Toy3D.Scenes.RenderFeature;

internal static class TerrainCases
{
    public static Vector4[] Settled(SceneRenderer device, FloatRenderTarget target, SceneFrame frame, int samples = 1,
        Action<CommandBuffer>? capture = null)
    {
        var result = target.DrawScene(frame, samples, capture);
        var start = Stopwatch.GetTimestamp();
        while (device.Streaming)
        {
            if (Stopwatch.GetElapsedTime(start).TotalSeconds > 30) throw new TimeoutException("Terrain stream stalled.");
            Thread.Sleep(2);
            result = target.DrawScene(frame, capture: capture);
        }
        return result.ToArray();
    }

    public static void Streaming()
    {
        OctaveParity();
        var random = new Random(4873);
        foreach (var lod in new[] { true, false })
            foreach (var rings in new[] { true, false })
                for (int i = 0; i < 128; i++)
                {
                    var eye = new Vector3(random.Next(-100000, 100000), 0, random.Next(-100000, 100000));
                    var layout = TerrainLayout.At(eye, lod, rings);
                    var keys = layout.Pages();
                    Check(keys.Length <= CoastTerrain.Capacity && keys.Select(p => p.VirtualId).Distinct().Count() == keys.Length);
                    int extent = 8 * (CoastTerrain.TileSize << (lod ? CoastTerrain.Levels - 1 : 0));
                    Check(keys.Sum(p => p.Size * p.Size) == extent * extent);
                    var lookup = keys.ToHashSet();
                    foreach (var key in keys)
                    {
                        for (int level = key.Level + 1; level < CoastTerrain.Levels; level++)
                            if (lookup.Contains(TerrainLayout.Locate(key.Corner, level))) throw new InvalidDataException("Overlapping cells.");
                    }
                    Check(lookup.Contains(TerrainLayout.Locate(new(eye.X, eye.Z), 0)));
                }
        Check(TerrainLayout.Locate(new(-0.01f, -16), 0) == new CoastTerrain.Address(-1, -1, 0));
        Check(TerrainLayout.Locate(new(-16.01f, 16), 0) == new CoastTerrain.Address(-2, 1, 0));
        Reject<ArgumentOutOfRangeException>(() => TerrainLayout.At(new(float.PositiveInfinity), true, true));
        Reject<ArgumentOutOfRangeException>(() => TerrainLayout.Locate(default, 8));

        using (var generated = new CoastTerrain())
        using (var library = new AssetManager())
        {
            var world = new Coast { Terrain = true, Beacon = true };
            var from = new Vector3(4, 8.55f, 20);
            var start = Stopwatch.GetTimestamp();
            generated.Update(from, world, library);
            double cold = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var items = generated.Items.ToArray();
            Seams(generated);
            int full = items.Length;
            world.TreeDensity = world.GrassDensity = 0;
            generated.Update(from, world, library);
            Check(generated.Items.All(p => p.Shape.W is not (2 or 3 or 4)));
            int empty = generated.Items.Count;
            world.TreeDensity = world.GrassDensity = 0.5f;
            generated.Update(from, world, library);
            Check(generated.Items.Count > empty && generated.Items.Count < full && generated.Changes.Count == 0);
            world.TreeDensity = world.GrassDensity = 1;
            generated.Update(from, world, library);
            Check(generated.Items.SequenceEqual(items));
            var to = from + new Vector3(32, 0, 0);
            start = Stopwatch.GetTimestamp();
            generated.Update(to, world, library);
            double enqueue = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Check(generated.Loading && generated.Changes.Count == 0 && generated.Resident == CoastTerrain.Capacity);
            generated.Update(to, world, library, false);
            double total = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Console.WriteLine($"[Terrain] cold {cold:F2} ms, request {enqueue:F2} ms, ready {total:F2} ms, {generated.DirtyCount} dirty.");
            Seams(generated);
            generated.Update(from, world, library, false);
            Check(generated.Items.SequenceEqual(items));
            // A slow worker crossed one boundary while the camera continued forward. Preserve its
            // usable result, then replace it with the actual destination. A reversal still cancels.
            int cancelled = generated.Cancelled, commits = 0;
            generated.Update(to, world, library);
            var ahead = to + Vector3.UnitX * 32;
            start = Stopwatch.GetTimestamp();
            while (generated.Loading)
            {
                generated.Update(ahead, world, library);
                if (generated.Changes.Count > 0) commits++;
                if (Stopwatch.GetElapsedTime(start).TotalSeconds > 10) throw new TimeoutException("Missing terrain updates.");
                Thread.Sleep(1);
            }
            Check(commits == 2 && generated.Cancelled == cancelled);
            Check(generated.Addresses.ToHashSet().SetEquals(TerrainLayout.At(ahead,true,true).Pages()));
            generated.Update(to, world, library);
            generated.Update(ahead, world, library, false);
            Check(!generated.Loading && generated.Cancelled == cancelled+1 && generated.Changes.Count == 0);
            world.SetFeature(F.GeometryClipmap, false);
            generated.Update(from, world, library, false);
            Seams(generated);
            world.SetFeature(F.GeometryClipmap, true);
            world.UsePvs = false;
            world.Seed = 116;
            generated.Update(from, world, library, false);
            Check(!generated.Items.SequenceEqual(items));
            int hidden = 0;
            world.UsePvs = true;
            for (int j = 0; j < 9; j++)
                for (int i = 0; i < 9; i++)
                {
                    generated.Update(new Vector3(i * 8 - 32, 12, j * 8 - 32), world, library, false);
                    hidden += generated.HiddenCells;
                }
            Check(generated.CachedClusters == 64 && hidden > 0);
            Console.WriteLine($"[Terrain] {hidden} PVS exclusions over 81 clusters.");
        }

        Crossings();
        using var temp = new TestDirectory();
        var project = ProjectPaths.Create(temp.Root, "Tiles");
        string directory = Directory.CreateDirectory(Path.Combine(project.Sources, "Terrain", "0")).FullName;
        byte[] bytes = new byte[CoastTerrain.PageSize * sizeof(float)];
        for (int i = 0; i < CoastTerrain.PageSize; i++)
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(4 * i), 10 + (i % 33) * 0.5f + (i / 33) * 0.25f);
        File.WriteAllBytes(Path.Combine(directory, "-1_0.r32"), bytes);
        File.WriteAllBytes(Path.Combine(directory, "0_0.r32"), [1, 2, 3]);
        Reject<InvalidDataException>(() => CoastTerrain.DecodeTile(new byte[11]));
        foreach (float value in new[] { float.NaN, float.PositiveInfinity, -32001f })
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes, value);
            Reject<InvalidDataException>(() => CoastTerrain.DecodeTile(bytes));
        }
        File.WriteAllBytes(Path.Combine(directory, "1_0.r32"), bytes);
        var builder = new ProjectBuilder(project);
        builder.Build();
        using var assets = new AssetManager(project, 0);
        using var terrain = new CoastTerrain();
        var c = new Coast { Terrain = true, Beacon = true };
        c.SetFeature(F.ProceduralGeneration, false);
        c.SetFeature(F.PCG, false);
        var origin = new Vector3(-8, 32, 4);
        Check(terrain.Update(origin, c, assets));
        Check(assets.ResidentCount == 0 && terrain.LoadedTiles == 1 && terrain.InvalidTiles == 2);
        Check(terrain.TryHeight(new(-8.125f, 4.375f), out float h) && Math.Abs(h - 20.0625f) < 1e-4f);
        Check(terrain.TryHeight(new(0, 1), out var shared) && shared == 26.5f);
        Check(terrain.TryHeight(new(0.5f, 1), out var fallback) && fallback == 0);
        Check(terrain.Samples(new(-1, 0, 0))[32 + 2 * 33] == terrain.Samples(new(0, 0, 0))[2 * 33]);
        Check(terrain.Changes.Single(p => p.Slot == (int)terrain.Table[7].X).Values.ToArray().All(v => v.Y == 1 && v.Z == 0.5f));
        Check(terrain.Items.All(t => t.Shape.W is 0 or 5));
        var table = terrain.Table.ToArray();
        var other = new Vector3(1300, 10, -714);
        c.SetFeature(F.WorldStreaming, false);
        terrain.Update(other, c, assets);
        Check(!terrain.Loading && terrain.Table.SequenceEqual(table) && terrain.Changes.Count == 0);
        c.SetFeature(F.WorldStreaming, true);
        terrain.Update(other, c, assets);
        Check(terrain.Loading && terrain.Table.SequenceEqual(table));
        terrain.Update(origin, c, assets);
        Settle(origin);
        Check(terrain.Cancelled > 0 && terrain.Table.SequenceEqual(table) && terrain.LoadedTiles == 1);
        for (int i = 0; i < 81; i++)
        {
            c.Seed = random.Next();
            terrain.Update(new Vector3(i * -113, 5, i * 64), c, assets);
            Check(terrain.Resident <= CoastTerrain.Capacity && terrain.CachedClusters <= 64);
        }
        Settle(other);
        Check(terrain.LoadedTiles == 0 && terrain.InvalidTiles == 0);
        Check(terrain.Origin.X == 1280 && terrain.Origin.Z == -768);
        c.SetFeature(F.FloatingOrigin, false);
        var before = terrain.Items[0].Bounds + new Vector4(terrain.Origin, 0);
        Check(terrain.Update(other, c, assets) && terrain.Origin == Vector3.Zero && terrain.Items[0].Bounds == before);
        c.SetFeature(F.FloatingOrigin, true);
        Settle(origin);
        Check(terrain.LoadedTiles == 1);
        c.SetFeature(F.RuntimeVirtualTexture, false);
        Check(terrain.Update(origin, c, assets) && terrain.BakeCount == 0);
        c.SetFeature(F.RuntimeVirtualTexture, true);
        Check(terrain.Update(origin, c, assets) && terrain.BakeCount == terrain.Resident && terrain.Changes.Count == 0);
        c.SetFeature(F.Heightmap, false);
        Settle(origin);
        Check(terrain.LoadedTiles == 0 && terrain.TryHeight(new(-6, 4), out h) && h == 0);
        c.SetFeature(F.Heightmap, true);
        File.Delete(Path.Combine(directory, "0_0.r32"));
        File.Delete(Path.Combine(directory, "1_0.r32"));
        for (int i = 0; i < CoastTerrain.PageSize; i++) BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(4 * i), 7);
        File.WriteAllBytes(Path.Combine(directory, "-1_0.r32"), bytes);
        builder.Build();
        assets.Reload();
        Settle(origin);
        Check(terrain.InvalidTiles == 0 && terrain.TryHeight(new(-6, 4), out h) && h == 7);
        var next = origin + new Vector3(32, 0, 0);
        Settle(next);
        Check(terrain.Changes.Count is > 0 and < CoastTerrain.Capacity);
        c.SetFeature(F.WorldPartition, false);
        Settle(origin);
        Check(terrain.Changes.Count == terrain.Resident);
        c.SetFeature(F.TerrainLOD, false);
        Settle(other);
        Check(terrain.Resident == 64 && terrain.Addresses.All(p => p.Level == 0));
        terrain.Update(origin, c, assets);
        terrain.Dispose();
        Reject<ObjectDisposedException>(() => terrain.Update(origin, c, assets));
        Console.WriteLine($"[Terrain] {terrain.Cancelled} obsolete batches cancelled. {terrain.Evicted} slots evicted.");

        void Settle(Vector3 position)
        {
            var start = Stopwatch.GetTimestamp();
            while (true)
            {
                terrain.Update(position, c, assets);
                if (!terrain.Loading) break;
                if (Stopwatch.GetElapsedTime(start).TotalSeconds > 10) throw new TimeoutException("Terrain failed to settle.");
                Thread.Sleep(1);
            }
            Check(terrain.Resident <= CoastTerrain.Capacity && terrain.Table.Count(t => t.X >= 0) == terrain.Resident);
        }
    }

    private static void Crossings()
    {
        using var assets = new AssetManager();
        var coast = new Coast { Terrain = true, UsePvs = false };
        coast.SetFeature(F.PCG, false);
        const int moves = 32;
        Span<double> samples = stackalloc double[moves];
        foreach (var (procedural, beacon) in new[] { (true, false), (true, true), (false, false) })
        foreach (bool clipmap in new[] { true, false })
        {
            using var terrain = new CoastTerrain();
            coast.Beacon = beacon;
            coast.SetFeature(F.GeometryClipmap, clipmap);
            coast.SetFeature(F.ProceduralGeneration, procedural);
            var first = new Vector3(-185, 80, 72);
            var second = first + Vector3.UnitX * 32;
            terrain.Update(first, coast, assets, false);
            var digest = Digest(terrain);
            var published = terrain.Changes.Select(change => change.Values).ToArray();
            Check(published.Length == terrain.Resident);
            var snapshot = PublishedHash(published);
            if (procedural && clipmap) MeasureHeights(terrain, beacon);
            if (!procedural)
            {
                var flat = terrain.Changes[0].Values;
                Check(flat.Span.IndexOfAnyExcept(Vector4.Zero) < 0);
                Check(terrain.Changes.All(page => page.Values.Equals(flat)));
            }
            terrain.Update(second, coast, assets, false);
            Check(PublishedHash(published) == snapshot);
            using (var cold = new CoastTerrain())
            {
                cold.Update(second, coast, assets, false);
                foreach (var key in cold.Addresses)
                    Check(terrain.Samples(key).SequenceEqual(cold.Samples(key)));
            }
            for (int i = 1; i < 6; i++) terrain.Update(i % 2 == 0 ? second : first, coast, assets, false);
            long before = GC.GetTotalAllocatedBytes(precise: true);
            int pages = 0;
            for (int i = 0; i < moves; i++)
            {
                long start = Stopwatch.GetTimestamp();
                terrain.Update(i % 2 == 0 ? second : first, coast, assets, false);
                samples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                pages += terrain.DirtyCount;
            }
            samples.Sort();
            long bytes = (GC.GetTotalAllocatedBytes(precise: true) - before) / moves;
            Check(pages > 0 && Digest(terrain) == digest);
            Seams(terrain);
            Console.WriteLine($"[Crossing] generated {procedural}, beacon {beacon}, clipmap {clipmap}, {pages} page writes, median {(samples[15] + samples[16]) * .5:F3} ms, P95 {samples[30]:F3} ms, {bytes} B/move, {digest[..16]}");
        }

        static string PublishedHash(ReadOnlyMemory<Vector4>[] pages)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var page in pages)
                hash.AppendData(MemoryMarshal.AsBytes(page.Span));
            return Convert.ToHexString(hash.GetHashAndReset());
        }

        static string Digest(CoastTerrain terrain)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var key in terrain.Addresses)
                hash.AppendData(MemoryMarshal.AsBytes(terrain.Samples(key)));
            return Convert.ToHexString(hash.GetHashAndReset());
        }
    }

    private static void OctaveParity()
    {
        var random = new Random(8319);
        for (int p = 0; p < 4096; p++)
        {
            float extent = p == 0 ? 0 : p % 2 == 0 ? 300 : 5_000_000;
            float x = (random.NextSingle() * 2 - 1) * extent;
            float z = (random.NextSingle() * 2 - 1) * extent;
            int seed = random.Next(int.MinValue, int.MaxValue);
            var actual = CoastTerrain.SampleOctaves(x, z, seed);
            float frequency = 0.004f;
            for (int i = 0; i < 8; i++)
            {
                float u = i == 7 ? x * 0.0075f : x * frequency + 12.3f;
                float v = i == 7 ? z * 0.0075f : z * frequency - 3.7f;
                Check(actual[i] == CoastTerrain.ScalarNoise(u, v, seed));
                frequency *= 2.07f;
            }
        }
    }

    private static void MeasureHeights(CoastTerrain terrain, bool beacon)
    {
        const int side = 256;
        var values = new float[side * side];
        Span<double> times = stackalloc double[11];
        for (int iteration = -4; iteration < times.Length; iteration++)
        {
            long start = Stopwatch.GetTimestamp();
            for (int z = 0; z < side; z++)
                for (int x = 0; x < side; x++)
                    values[z * side + x] = terrain.Height(x * 1.5f - 192, z * 1.5f - 192);
            if (iteration >= 0) times[iteration] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        times.Sort();
        Check(values.All(float.IsFinite));
        var digest = SHA256.HashData(MemoryMarshal.AsBytes(values.AsSpan()));
        Console.WriteLine($"[Height] SIMD {Vector256.IsHardwareAccelerated}, beacon {beacon}, {values.Length} samples, median {times[5]:F3} ms, {Convert.ToHexString(digest[..8])}");
    }

    private static void Seams(CoastTerrain world)
    {
        int transitions = 0;
        var pages = world.Addresses.ToHashSet();
        foreach (var key in pages)
            foreach (var edge in new[] { Vector2.UnitX, -Vector2.UnitX, Vector2.UnitY, -Vector2.UnitY })
            {
                var mid = key.Corner + (new Vector2(0.5f) + edge * 0.5f) * key.Size;
                var other = mid + edge * 0.125f;
                for (int level = key.Level; level < CoastTerrain.Levels; level++)
                {
                    var neighbor = TerrainLayout.Locate(other, level);
                    if (!pages.Contains(neighbor)) continue;
                    if (level > key.Level) transitions++;
                    var direction = new Vector2(Math.Abs(edge.Y), Math.Abs(edge.X));
                    float maxError = 0;
                    for (int i = 0; i <= CoastTerrain.Cells; i++)
                    {
                        var p = mid + direction * ((i / (float)CoastTerrain.Cells - 0.5f) * key.Size);
                        maxError = Math.Max(maxError, Math.Abs(Height(key, p) - Height(neighbor, p)));
                    }
                    Check(maxError <= 0.0001f, $"Edge {key} / {neighbor} gap {maxError}");
                    break;
                }
            }
        Check(transitions > 0);
        float Height(CoastTerrain.Address key, Vector2 p)
        {
            var grid = (p - key.Corner) * (CoastTerrain.Cells / (float)key.Size);
            return CoastTerrain.Sample(world.Samples(key), grid.X, grid.Y);
        }
    }

    public static void Gpu(string? directory)
    {
        const int w = 513, h = 289;
        var project = new ProjectPaths("Examples/Headland");
        _ = new ProjectBuilder(project).Build();
        using var assets = new AssetManager(project);
        using var world = SceneLoading.Startup(project, assets);
        using var frame = new SceneFrame(assets);
        using var device = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(device, w, h);
        frame.Build(world, (float)w / h);
        var coast = frame.Coast!;
        var c = coast.World;
        coast.Film.Reconstruction = Reconstruction.Native;
        coast.Lighting.Shadows = ShadowFilter.PCSS;
        coast.Film.FilmGrain = 0;
        coast.Film.AutoExposure = false;
        var camera = coast.Lens!.Node.Transform;
        var start = camera.Position;
        var reference = Draw();
        Check(device.VisiblePages > 0 && device.VisiblePages < device.ResidentPages);
        Console.WriteLine($"[Terrain] {device.DeviceName} · {device.VisiblePages}/{device.ResidentPages} visible pages");
        c.SetFeature(F.VirtualTexture, false);
        Check(Difference(reference, Draw()) < 0.0001);
        c.SetFeature(F.VirtualTexture, true);
        c.SetFeature(F.RuntimeVirtualTexture, false);
        Check(Difference(reference, Draw()) > 1e-6);
        c.SetFeature(F.RuntimeVirtualTexture, true);
        Check(Difference(reference, Draw()) < 0.0001);
        c.SetFeature(F.PVS, false);
        Check(Difference(reference, Draw()) < 0.001);
        c.SetFeature(F.PVS, true);
        CheckSecondaryVisibility();
        foreach (var f in new[] { F.WorldPartition, F.WorldStreaming, F.FloatingOrigin, F.PVS, F.Heightmap, F.TerrainLOD,
                     F.GeometryClipmap, F.VirtualTexture, F.RuntimeVirtualTexture, F.ProceduralGeneration, F.PCG })
        {
            camera.Position = f == F.FloatingOrigin ? start + new Vector3(131, 8, 0) : start;
            c.DebugFeature = f;
            var on = Draw();
            Check(Difference(reference, on) > 0.01, $"Diagnostic {f}");
            if (directory != null) VisibilityCases.Save(directory, f.ToString(), on, w, h);
            c.SetFeature(f, false);
            var off = Draw();
            Check(Difference(off, on) > 1e-6, $"Control {f}");
            c.SetFeature(f, true);
        }
        c.DebugFeature = F.None;
        camera.Position = start;
        Check(Difference(reference, Draw()) < 0.0001);
        var bytes = device.Statistics.ImageBytes;
        for (int step = 0; step < 7; step++)
        {
            camera.Position = start + new Vector3(32 * (step + 1), 0, 0);
            Draw();
            Check(device.PageUpdates is > 0 and < CoastTerrain.Capacity && device.Statistics.ImageBytes == bytes);
        }

        void CheckSecondaryVisibility()
        {
            // Isolate PVS from frustum/depth rejection. Hidden objects must still occlude secondary rays.
            bool gi = coast.Lighting.RayGI;
            coast.Lighting.RayGI = true;
            c.SetFeature(F.FrustumCulling, false);
            c.SetFeature(F.OcclusionCulling, false);
            using var readback = new RenderReadback(device, 13*32);
            uint[] Groups(bool gpu, bool pvs)
            {
                c.SetFeature(F.GPUDriven, gpu);
                c.SetFeature(F.PVS, pvs);
                frame.Build(world, (float)w/h);
                target.DrawScene(frame, capture: cmd => readback.Copy(cmd, device.Landscape!.DrawCommands));
                var commands = readback.Read<uint>();
                return Enumerable.Range(0,13).Select(i => commands[i*8+1]).ToArray();
            }
            var all = Groups(true,false);
            var landscape = device.Landscape!;
            var handle = landscape.RayStructure;
            int builds = landscape.AccelerationBuilds, triangles = device.RayTriangles;
            var reduced = Groups(true,true);
            Check(device.HiddenCells > 0);
            Check(reduced[6..12].SequenceEqual(all[6..12]) && all[6..12].Any(x => x > 0));
            Check(reduced.Take(6).Sum(x => (long)x) < all.Take(6).Sum(x => (long)x));
            Check(reduced.SequenceEqual(Groups(false,true)));
            Check(all.SequenceEqual(Groups(false,false)));
            Check(!device.SupportsPathTracing || handle != 0 && triangles > 0);
            Check(landscape.RayStructure == handle && landscape.AccelerationBuilds == builds && device.RayTriangles == triangles);
            Console.WriteLine($"[Check] PVS primary draws {all.Take(6).Sum(x => (long)x)} -> {reduced.Take(6).Sum(x => (long)x)}, " +
                $"unchanged shadow instances {all[6..12].Sum(x => (long)x)}, ray triangles {triangles}");
            coast.Lighting.RayGI = gi;
            c.SetFeature(F.GPUDriven, true);
            c.SetFeature(F.PVS, true);
            c.SetFeature(F.FrustumCulling, true);
            c.SetFeature(F.OcclusionCulling, true);
        }

        Vector4[] Draw()
        {
            frame.Build(world, (float)w / h);
            var pixels = Settled(device, target, frame);
            Check(pixels.All(p => float.IsFinite(p.LengthSquared()) && p.W == 1));
            return pixels;
        }

        static double Difference(Vector4[] a, Vector4[] b) => a.Zip(b, (x, y) => (double)Vector4.Distance(x, y)).Average();
    }
}
