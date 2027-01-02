using System.Numerics;
using System.Runtime.InteropServices;
using RuntimeProfiling;
using Silk.NET.Vulkan;
using SkiaSharp;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Rendering;
using Toy3D.Scenes;
using Toy3D.Vulkan;
using VulkanMemory;
using static Tests;
using F = Toy3D.Scenes.RenderFeature;
using State = Toy3D.Rendering.ResourceState;

internal static class VisibilityCases
{
    private static void PackedIndices()
    {
        const int count = CoastTerrain.MaxObjects, pages = CoastTerrain.Capacity;
        static CoastTerrain.Item Item(CoastTerrain.Kind type, int level = 0) =>
            new(new(0, 0, 50, 1), new(0, level, 0, (int)type), default);
        var inputs = new CoastTerrain.Item[count];
        var offsets = new uint[CoastVisibility.GroupCount + 1];
        Array.Fill(inputs, Item(CoastTerrain.Kind.Impostor));
        CoastVisibility.Layout(inputs, offsets, 1024);
        Check(offsets[^1] == 1024 + 4 * count);
        foreach (int i in new[] { 2, 3, 8, 9 }) Check(offsets[i + 1] - offsets[i] == count);

        for (int i = 0; i < pages; i++) inputs[i] = Item(CoastTerrain.Kind.Ground, i % 4);
        for (int i = pages; i < count; i++) inputs[i] = Item((CoastTerrain.Kind)(1 + i % 5));
        CoastVisibility.Layout(inputs, offsets, 1024);
        Check(offsets[1] - offsets[0] == pages / 2 && offsets[13] - offsets[12] == pages / 2 &&
            offsets[7] - offsets[6] == 3 * pages && offsets[^1] <= 1024 + CoastVisibility.IndexWords(count));
        var visibility = new CoastVisibility();
        foreach (bool impostors in new[] { false, true })
        {
            visibility.Build(inputs, Matrix4x4.Identity, default, false, impostors, false, [Matrix4x4.Identity]);
            for (int i = 0; i < visibility.Groups.Length; ++i)
                Check(visibility.Groups[i].Count <= offsets[i + 1] - offsets[i]);
        }
        inputs[pages] = Item(CoastTerrain.Kind.Ground);
        Reject<InvalidDataException>(() => CoastVisibility.Layout(inputs, offsets, 1024));
        inputs[pages] = Item((CoastTerrain.Kind)6);
        Reject<InvalidDataException>(() => CoastVisibility.Layout(inputs, offsets, 1024));
        CoastVisibility.Layout([], offsets, 256);
        Check(offsets.All(value => value == 256));
    }

    public static void Graph()
    {
        PackedIndices();
        var g = new RenderGraph();
        Reject<ArgumentException>(() => g.Import(" "));
        Reject<ArgumentException>(() => g.Temporary("A", ""));
        Reject<ArgumentOutOfRangeException>(() => g.Import("A", (State)255));
        g.Import("unused");
        g.Import("uninitialized");
        g.Add("unused", new("uninitialized", State.StorageRead), new("unused", State.StorageWrite));
        const int count = 2048;
        for (int i = 0; i < count; i++) g.Temporary(i.ToString(), "same");
        for (int i = count - 1; i > 0; i--)
            g.Add(i.ToString(), new((i - 1).ToString(), State.StorageRead), new(i.ToString(), State.StorageWrite));
        g.Add("0", new ResourceUse("0", State.StorageWrite));
        var plan = g.CompileFor((count - 1).ToString());
        Check(plan.Count == count && plan[0].Name == "0" && plan[^1].Name == "2047");
        Check(plan.All(p => p.Transitions.Last().Slot == int.Parse(p.Name) % 2));
        Check(plan.Skip(2).All(p => p.Transitions.Last().From == State.StorageRead));
        Check(plan.Skip(1).All(p => p.Dependencies.SequenceEqual([int.Parse(p.Name) - 1])));
        Reject<InvalidOperationException>(() => g.Compile());
        Reject<ArgumentException>(() => g.CompileFor("missing"));
        Reject<InvalidOperationException>(() => g.CompileFor("uninitialized"));
        Reject<ArgumentException>(() => g.CompileFor());
        var independent = new RenderGraph();
        independent.Temporary("a", "texture");
        independent.Temporary("b", "texture");
        independent.Add("produce", new ResourceUse("a", State.Color));
        independent.Add("sample", new ResourceUse("a", State.Sampled));
        independent.Add("reuse", new ResourceUse("b", State.Color));
        Check(independent.Compile()[2].Dependencies.SequenceEqual([1]));
        for (int mask = 0; mask < 1024; mask++)
        {
            bool Has(int bit) => (mask & (1 << bit)) != 0;
            var flags = new CoastFeatures(Has(0), Has(1), Has(2), Has(3), Has(4), Has(5), Has(6), Has(7), Has(8), Has(9));
            var graph = new CameraLayout(RenderPath.Realtime, flags, 257, 129, Format.R16G16B16A16Sfloat,
                State.TransferSource, false, 0).Record(new RenderPipeline());
            var names = graph.Steps.ToArray().Select(p => p.Name).ToArray();
            Check(names[0] == "Upload" && names[1] == "Stream" && names[^2] == "Composite" && names[^1] == "Output" && names.Distinct().Count() == names.Length);
            Check(names.Contains("Moments") == flags.Variance && names.Contains("Spectrum") == flags.Spectrum &&
                  names.Contains("RayQueries") == flags.Rays && names.Contains("Bloom") == flags.Bloom &&
                  names.Contains("HiZ") == flags.HiZ && names.Contains("EarlyHiZ") == (flags.HiZ && flags.Occlusion) &&
                  names.Contains("CullDetail") == flags.Occlusion && names.Contains("Fluid") == flags.Smoke);
            Check(graph.ReuseLighting == (flags.Scheduled && !flags.Rays));
            if (!flags.Deferred) Check(Array.IndexOf(names, "Sky") < Array.IndexOf(names, "GBuffer"));
        }
        Reject<ArgumentOutOfRangeException>(() => DepthLevel.Layout(0, 2));
        Reject<OverflowException>(() => DepthLevel.Layout(uint.MaxValue, 2));
        Check(DepthLevel.Layout(1, 8193)[^1].End == 16398);
        ReadOnlySpan<Matrix4x4> lights = [Matrix4x4.Identity, Matrix4x4.CreateScale(0.5f), Matrix4x4.CreateScale(0.25f)];
        Check(CoastVisibility.RejectedCascades(lights, new(1.5f, 0, 0), 0.5f) == 0);
        Check(CoastVisibility.RejectedCascades(lights, new(0, -2, 0), 0.5f) == 1);
        Check(CoastVisibility.RejectedCascades(lights, new(-4, 0, 0), 0.5f) == 3);
        Check(CoastVisibility.RejectedCascades(lights, new(0, 4.6f, 0), 0.5f) == 7);
        Check(CoastVisibility.RejectedCascades(lights[2..], default, 0.5f) == 3);
        Check(CoastVisibility.Intersects(Matrix4x4.Identity, new(0, 0, 0.5f), 0));
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
            foreach (float sign in new[] { -1f, 1f })
            {
                float distance = axis == Vector3.UnitZ ? 0.5f : 1;
                var p = new Vector3(0, 0, 0.5f) + axis * sign * (distance + 0.5f);
                Check(CoastVisibility.Intersects(Matrix4x4.Identity, p, 0.5f));
                Check(!CoastVisibility.Intersects(Matrix4x4.Identity, p + sign * axis * 0.001f, 0.5f));
            }
        using var scene = new SceneWorld();
        var coast = scene.Add<Coast>(scene.Create("Settings"));
        var shader = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "resources", "coast", "features.glsl"));
        foreach (var id in Enum.GetValues<F>().Skip(1))
        {
            Check(shader.Contains($"const uint F_{id} = {(int)id}u;"));
            coast.SetFeature(id, false);
            Check(!coast.IsEnabled(id) && coast.DisabledMask == UInt128.One << ((int)id - 1));
            coast.SetFeature(id, true);
            Check(coast.DisabledMask == 0);
        }
        Reject<ArgumentOutOfRangeException>(() => coast.SetFeature(F.None, false));
        Reject<ArgumentOutOfRangeException>(() => coast.DisabledFeatures = [F.SSR, (F)1025]);
        Check(coast.DisabledMask == 0);
        coast.DisabledFeatures = [F.OIT, F.HiZ, F.Foliage, F.HiZ];
        coast.DebugFeature = F.FrustumCulling;
        using var copy = SceneWorld.Deserialize(scene.Serialize());
        var restored = copy.Nodes.Single().Get<Coast>()!;
        Check(restored.DisabledFeatures.SequenceEqual([F.HiZ, F.Foliage, F.OIT]) && restored.DebugFeature == coast.DebugFeature);
    }

    public static void Gpu(string? directory)
    {
        var project = new ProjectPaths("Examples/Headland");
        _ = new ProjectBuilder(project).Build();
        using var assets = new AssetManager(project);
        using var world = SceneLoading.Startup(project, assets);
        using var frame = new SceneFrame(assets);
        using var device = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        frame.Build(world, 1.6f);
        var coast = frame.Coast!;
        var c = coast.World;
        coast.Film.Reconstruction = Reconstruction.Native;
        coast.Lighting.Shadows = ShadowFilter.PCSS;
        coast.Film.AutoExposure = false;
        coast.Film.FilmGrain = 0;
        var camera = coast.Lens!.Node.Transform;
        var start = camera.Position;
        Console.WriteLine($"[Visibility] {device.DeviceName}");
        foreach (var (w, h) in new[] { (1, 1), (1, 129), (257, 1), (129, 65), (128, 96), (513, 289) })
        {
            using var target = new FloatRenderTarget(device, w, h);
            using var capture = new Capture(device, w, h);
            frame.Build(world, (float)w / h);
            var first = target.DrawScene(frame, capture: capture.Record).ToArray();
            Check(first.All(p => float.IsFinite(p.LengthSquared())));
            var initial = capture.Verify();
            if (w != 513) continue;
            ulong normal = device.Statistics.ImageBytes;
            Console.WriteLine($"[Views] terrain commands {device.Landscape!.DrawCommands.Size} B, objects {device.Landscape.TerrainObjectBytes} B, renderer {device.Landscape.BufferBytes} B");
            Check(device.Landscape.DrawCommands.Size < 3 * 1024 * 1024);
            Check(device.OccludedInstances > 0);
            Console.WriteLine($"[Visibility] {device.OccludedInstances} hidden, {device.Statistics.Instances} visible, " +
                $"{device.Statistics.GpuMilliseconds:F3} ms, {normal:N0} image bytes");
            c.SetFeature(F.RenderGraph, false);
            var linear = Draw();
            Check(Difference(first, linear) < 0.0001);
            Check(device.Statistics.ImageBytes >= normal + (ulong)w * (ulong)h * 8);
            Console.WriteLine($"[Visibility] alias saves {device.Statistics.ImageBytes - normal:N0} bytes");
            c.SetFeature(F.RenderGraph, true);
            coast.Lighting.Shadows = ShadowFilter.Variance;
            Draw();
            Check(device.Statistics.ImageBytes >= normal + 23 * 1024 * 1024);
            Console.WriteLine($"[Visibility] moments cost {device.Statistics.ImageBytes - normal:N0} bytes");
            coast.Lighting.Shadows = ShadowFilter.PCSS;
            c.SetFeature(F.OcclusionCulling, false);
            var full = Draw();
            Check(device.Statistics.ImageBytes == normal);
            Check(initial.SequenceEqual(capture.Verify()));
            var gpu = capture.Counts();
            var gpuGround = capture.Ground();
            var terrain = capture.TerrainShadows();
            Check(terrain.All(n => n > 0 && n <= gpu[6]) && terrain.Sum() < 3 * gpu[6]);
            Console.WriteLine($"[Visibility] Cascade ground instances {string.Join(", ", terrain)} of {gpu[6]} candidates");
            c.SetFeature(F.CSM, false);
            Draw();
            Check(capture.TerrainShadows().SequenceEqual(new[] { 0, 0, terrain[2] }));
            c.SetFeature(F.CSM, true);
            c.SetFeature(F.GPUDriven, false);
            var cpu = Draw();
            Check(capture.Counts().SequenceEqual(gpu));
            Check(capture.Ground().SequenceEqual(gpuGround), "GPU and CPU ground order");
            Check(Difference(cpu, full) < 0.0001);
            c.SetFeature(F.GPUDriven, true);
            c.SetFeature(F.FrustumCulling, false);
            Draw();
            Check(capture.Counts().Take(6).Sum() > gpu.Take(6).Sum());
            Check(capture.Ground().Length == device.Landscape.Pages);
            c.SetFeature(F.FrustumCulling, true);
            c.SetFeature(F.OcclusionCulling, true);
            c.SetFeature(F.HiZ, false);
            Draw();
            Check(initial.SequenceEqual(capture.Depth()));
            c.SetFeature(F.HiZ, true);
            c.SetFeature(F.MeshShader, false);
            Draw();
            Check(!device.MeshShading && initial.SequenceEqual(capture.Verify()));
            c.SetFeature(F.MeshShader, true);
            c.SetFeature(F.VRS, false);
            Draw();
            Check(!device.VariableRateShading && initial.SequenceEqual(capture.Verify()));
            c.SetFeature(F.VRS, true);
            c.SetFeature(F.Deferred, false);
            var forward = Draw();
            Check(initial.SequenceEqual(capture.Verify()));
            Check(Difference(first, forward) < 0.08 && forward.Any(p => p.X > 0.85f));
            c.SetFeature(F.Deferred, true);
            var obstruction = world.CreateMesh(Primitive.Cube, world.CreateMaterial("Wall"));
            obstruction.Transform.Position = start - Vector3.UnitZ * 3;
            obstruction.Transform.Scale = new(8, 8, 0.25f);
            Draw();
            Check(!initial.SequenceEqual(capture.Verify()));
            world.Delete(obstruction);
            Draw();
            Check(initial.SequenceEqual(capture.Verify()));
            foreach (var offset in new[] { new Vector3(0.1f, 0, 0), new(-3, 0.7f, -4), new(140, 21, 0), Vector3.Zero })
            {
                camera.Position = start + offset;
                Draw();
                var culled = capture.Verify();
                c.SetFeature(F.OcclusionCulling, false);
                Draw();
                Check(culled.SequenceEqual(capture.Verify()), $"Depth after moving by {offset}");
                c.SetFeature(F.OcclusionCulling, true);
            }
            device.ProfilePasses = true;
            c.DebugFeature = F.Grass;
            var stable = Draw().ToArray();
            var primary = capture.Ground();
            int varying = 0;
            float maximum = 0;
            const int repeats = 32;
            var timings = new List<double>(repeats);
            for (int i = 0; i < repeats; ++i)
            {
                var pixels = Draw();
                Check(capture.Ground().SequenceEqual(primary), "Repeatable terrain draw lists");
                foreach (var pass in device.LastPassTimings)
                    if (pass.Name == "Cull" && pass.GpuMilliseconds is { } time) timings.Add(time);
                for (int j = 0; j < pixels.Length; ++j)
                {
                    if (stable[j] == pixels[j]) continue;
                    varying++;
                    maximum = Math.Max(maximum, Vector4.Distance(stable[j], pixels[j]));
                }
            }
            device.ProfilePasses = false;
            timings.Sort();
            string cost = timings.Count == 0 ? "n/a" : $"{timings[timings.Count / 2]:F4} ms";
            Console.WriteLine($"[Draw order] {repeats} repeated terrain frames, {varying} changed samples, max {maximum:F6}, median Cull {cost}");
            Check(varying == 0, "Stationary grass diagnostic");
            bool meshCapable = device.MeshShading, rateCapable = device.VariableRateShading;
            foreach (var f in new[] { F.RenderGraph,F.Deferred,F.GPUDriven,F.HiZ,F.OcclusionCulling,F.FrustumCulling,
                       F.MeshShader,F.VRS,F.Grass,F.Foliage,F.Impostor,F.Billboard })
            {
                c.DebugFeature = f;
                var view = Draw();
                Check(view.Max(p => p.Y) - view.Min(p => p.Y) > 0.05 && Difference(first, view) > 0.02, f.ToString());
                if (directory != null) Save(directory, f.ToString(), view, w, h);
                c.SetFeature(f, false);
                var off = Draw();
                Check(Difference(view, off) > 1e-7 || f is F.MeshShader && !meshCapable ||
                    f is F.VRS && !rateCapable, $"Switch {f}");
                c.SetFeature(f, true);
            }
            c.DebugFeature = F.None;
            Check(Difference(first, Draw()) < 0.0001);
            if (directory != null) Save(directory, "Beauty", first, w, h);

            var landscape = device.Landscape;
            ulong objects = landscape.TerrainObjectBytes, draws = landscape.DrawCommands.Size;
            Check(objects < CoastTerrain.MaxObjects * 48);
            c.SetFeature(F.Foliage, false);
            c.SetFeature(F.Grass, false);
            var sparse = Draw();
            Check(landscape.TerrainObjectBytes == objects && landscape.DrawCommands.Size == draws);
            var sparseGround = capture.Ground();
            for (int i = 1; i < 119; ++i) target.DrawScene(frame);
            Check(landscape.TerrainObjectBytes == objects && landscape.DrawCommands.Size == draws);
            target.DrawScene(frame);
            Check(device.Landscape == landscape && landscape.TerrainObjectBytes < objects && landscape.DrawCommands.Size < draws,
                $"Sparse terrain storage {objects} -> {landscape.TerrainObjectBytes}, commands {draws} -> {landscape.DrawCommands.Size}");
            Check(Difference(sparse, Draw()) < 0.0001, "Stationary terrain after shrink");
            Check(capture.Ground().SequenceEqual(sparseGround));
            Console.WriteLine($"[Views] sparse terrain commands {landscape.DrawCommands.Size} B, objects {landscape.TerrainObjectBytes} B");
            c.SetFeature(F.Foliage, true);
            c.SetFeature(F.Grass, true);
            Check(Difference(first, Draw()) < 0.0001, "Terrain after growth");
            Check(device.Landscape == landscape && landscape.TerrainObjectBytes == objects && landscape.DrawCommands.Size == draws);
            Check(capture.Ground().SequenceEqual(gpuGround));

            Vector4[] Draw()
            {
                frame.Build(world, (float)w / h);
                var pixels = TerrainCases.Settled(device, target, frame, capture: capture.Record);
                Check(pixels.All(p => float.IsFinite(p.LengthSquared()) && p.W == 1));
                return pixels;
            }
        }
    }

    private static double Difference(Vector4[] a, Vector4[] b) => a.Zip(b, (x, y) => (double)Vector4.Distance(x, y)).Average();

    internal static void Save(string directory, string name, Vector4[] view, int width, int height)
    {
        Directory.CreateDirectory(directory);
        using var bitmap = new SKBitmap(width, height);
        bitmap.Pixels = view.Select(p => new SKColor(Channel(p.X), Channel(p.Y), Channel(p.Z))).ToArray();
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = new FileStream(Path.Combine(directory, name + ".png"), FileMode.CreateNew, FileAccess.Write);
        png.SaveTo(stream);
        static byte Channel(float x) => (byte)Math.Round(Math.Clamp(x <= 0.0031308f ? 12.92f * x : 1.055f * MathF.Pow(x, 1 / 2.4f) - 0.055f, 0, 1) * 255);
    }

    private sealed unsafe class Capture : IDisposable
    {
        private readonly SceneRenderer _device;
        private readonly BufferPool _pool;
        private readonly BufferSlice _depth, _levels, _draws, _near, _far;
        private readonly int _width, _height;

        public Capture(SceneRenderer device, int width, int height)
        {
            _device = device;
            _width = width;
            _height = height;
            _pool = device.Context.CreateBufferPool(4096, BufferUsageFlags.TransferDstBit, BufferAccess.Readback, BufferAlgorithms.Tlsf);
            _depth = _pool.Allocate((ulong)width * (ulong)height * 4, 16);
            _levels = _pool.Allocate(DepthLevel.Layout((uint)width, (uint)height)[^1].End * 4UL, 16);
            _draws = _pool.Allocate((128 + 3 * 4) * 4, 16);
            _near = _pool.Allocate(CoastTerrain.Capacity * 4, 16);
            _far = _pool.Allocate(CoastTerrain.Capacity * 4, 16);
        }

        public void Record(CommandBuffer cmd)
        {
            var coast = _device.Landscape!;
            var vk = _device.Context.Api;
            TraceScene.Barrier(vk, cmd, PipelineStageFlags2.AllCommandsBit, AccessFlags2.MemoryWriteBit,
                PipelineStageFlags2.CopyBit, AccessFlags2.TransferReadBit);
            var region = new BufferImageCopy
            {
                BufferOffset = _depth.Offset,
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.DepthBit, 0, 0, 1),
                ImageExtent = new((uint)_width, (uint)_height, 1),
            };
            vk.CmdCopyImageToBuffer(cmd, coast.SceneDepth.Image, ImageLayout.General, _depth.Buffer, 1, &region);
            Copy(coast.DepthChain, _levels);
            Copy(coast.DrawCommands, _draws);
            CopyGroup(0, _near);
            CopyGroup(12, _far);

            void CopyGroup(int group, BufferSlice target)
            {
                var offsets = coast.TerrainDrawOffsets;
                ulong offset = offsets[group] * 4UL, size = offsets[group + 1] * 4UL - offset;
                if (size == 0) return;
                var source = coast.DrawCommands;
                if (size > target.Size || offset + size > source.Size) throw new InvalidDataException("Invalid ground list.");
                var region = new BufferCopy(source.Offset + offset, target.Offset, size);
                vk.CmdCopyBuffer(cmd, source.Buffer, target.Buffer, 1, &region);
            }

            void Copy(BufferSlice source, BufferSlice target)
            {
                if (source.Size < target.Size) throw new InvalidDataException("Invalid capture size.");
                var region = new BufferCopy(source.Offset, target.Offset, target.Size);
                vk.CmdCopyBuffer(cmd, source.Buffer, target.Buffer, 1, &region);
            }
        }

        private T[] Read<T>(BufferSlice slice) where T : unmanaged
        {
            var data = new T[slice.Size / (ulong)sizeof(T)];
            _pool.Read(slice, MemoryMarshal.AsBytes(data.AsSpan()));
            return data;
        }

        public float[] Depth() => Read<float>(_depth);
        public uint[] Ground()
        {
            var data = Read<int>(_draws);
            uint[] Group(BufferSlice source, int group)
            {
                int count = data[group * 8 + 1];
                var offsets = _device.Landscape!.TerrainDrawOffsets;
                Check(data[group * 8 + 7] == offsets[group] && (uint)count <= offsets[group + 1] - offsets[group]);
                var ids = Read<uint>(source)[..count];
                for (int i = 0; i < ids.Length; i++)
                    Check(ids[i] < data[104] && (i == 0 || ids[i] > ids[i - 1]));
                return ids;
            }
            return [.. Group(_near, 0), .. Group(_far, 12)];
        }

        public int[] TerrainShadows()
        {
            var data = Read<int>(_draws);
            return [data[129], data[133], data[137]];
        }

        public int[] Counts()
        {
            var data = Read<int>(_draws);
            for (int i = 0; i < CoastVisibility.GroupCount - 1; i++)
            {
                int length = data[(i + 1) * 8 + 7] - data[i * 8 + 7];
                Check(length >= 0 && data[i * 8 + 1] <= length, $"Draw list {i} exceeds capacity");
            }
            return Enumerable.Range(0, CoastVisibility.GroupCount).Select(i => data[i * 8 + 1]).ToArray();
        }

        public float[] Verify()
        {
            var depth = Depth();
            var gpu = Read<float>(_levels);
            Check(depth.All(d => d is >= 0 and <= 1));
            int w = _width, h = _height, offset = 0;
            float[] expected = depth;
            while (true)
            {
                Check(gpu.AsSpan(offset, w * h).SequenceEqual(expected), $"GPU Hi-Z {w}×{h}");
                offset += w * h;
                if (w == 1 && h == 1) break;
                int stride = (w + 1) / 2;
                var next = new float[stride * ((h + 1) / 2)];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int i = x / 2 + (y / 2) * stride;
                        next[i] = Math.Max(next[i], expected[x + y * w]);
                    }
                expected = next;
                w = stride;
                h = (h + 1) / 2;
            }
            Check(offset == gpu.Length && Counts().All(n => n is >= 0 and <= CoastTerrain.MaxObjects));
            return depth;
        }

        public void Dispose()
        {
            foreach (var slice in new[] { _depth, _levels, _draws, _near, _far }) _pool.Retire(slice, 0);
            _pool.Collect(0);
            _pool.Dispose();
        }
    }
}
