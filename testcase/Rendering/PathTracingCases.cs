using System.Diagnostics;
using System.Numerics;
using RuntimeProfiling;
using SkiaSharp;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;
using static Tests;

internal static class PathTracingCases
{
    public static void Geometry()
    {
        const int side = 128, stride = side + 1;
        var vertices = new Vertex[stride * stride];
        var indices = new uint[side * side * 6];
        var parts = new MeshPart[side];
        for (int i = 0; i < vertices.Length; i++)
            vertices[i] = new(new(i % stride, i / stride, 0), Vector3.UnitZ, new Vector2(i % stride, i / stride) / side);
        for (int y = 0; y < side; y++)
        {
            parts[y] = new(y * side * 6, side * 6, Vector4.One);
            for (int x = 0; x < side; x++)
            {
                uint a = (uint)(y * stride + x);
                ReadOnlySpan<uint> face = [a, a + 1, a + stride, a + stride, a + 1, a + stride + 1];
                face.CopyTo(indices.AsSpan((y * side + x) * 6));
            }
        }
        var mesh = new MeshData(vertices, indices, parts);
        var texture = new TextureData(1, 1, 1, false, [255, 255, 255, 255]);
        TraceObject Row(int i) => new(mesh, i,
            new(Matrix4x4.CreateScale(2, 3, 1), new(i, 0, 0, 1), new(0.5f, 2)),
            SurfaceModel.Diffuse, 1, 1, i % 2 == 0 ? Vector3.One : default, texture, default, null, 0, null, null);
        var rows = Enumerable.Range(0, side).Select(Row).ToArray();
        _ = new TraceGeometry([rows[0]]);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        var data = new TraceGeometry(rows);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Trace streams] {side} parts, {data.Vertices.Length} vertices, {ms:F3} ms, {bytes} B");
        Check(data.Vertices.Length == vertices.Length);
        Check(data.Triangles == indices.Length / 3 && data.Maps.Count == 1 && data.Materials.Length == side);
        int lights = data.Triangles / 2;
        Check(data.Indices[1] == lights && BitConverter.UInt32BitsToSingle(data.Indices[2]) == 3 * lights);
        int light = 0;
        for (int t = 0; t < data.Triangles; t++)
        {
            int row = t / (2 * side);
            Check(data.Indices[4 + indices.Length + t] == row && data.Materials[row].Color.X == row);
            if (row % 2 != 0) continue;
            int offset = 4 + 4 * data.Triangles + 2 * light;
            Check(data.Indices[offset] == t && BitConverter.UInt32BitsToSingle(data.Indices[offset + 1]) == (float)++light / lights);
        }
        Verify(data, rows);
        var other = rows[0].Instance with { Model = Matrix4x4.CreateTranslation(10, -10, 0) };
        TraceObject[] subset = [rows[^1], rows[0], rows[0] with { Instance = other },
            rows[1] with { Instance = other with { Tiling = Vector2.One } }];
        var compact = new TraceGeometry(subset);
        Check(compact.Vertices.Length == 8 * stride);
        Verify(compact, subset);
        var flat = new MeshData(vertices, [0, 0, 0, 0, 1, stride]);
        var degenerate = new TraceGeometry([rows[0] with { Mesh = flat }]);
        Check(degenerate.Indices.Length == 14 && degenerate.Indices[1] == 1 && degenerate.Indices[^2] == 1 &&
            BitConverter.UInt32BitsToSingle(degenerate.Indices[^1]) == 1 && degenerate.Vertices.Length == 3);
        var empty = new TraceGeometry([]);
        Check(empty.Vertices.Length == 0 && empty.Indices is [0, 0, 0, 0]);

        static void Verify(TraceGeometry trace, TraceObject[] source)
        {
            int cursor = 4;
            foreach (var row in source)
            {
                var part = row.Mesh.Parts[row.Part];
                foreach (var index in row.Mesh.Indices.AsSpan(part.FirstIndex, part.IndexCount))
                {
                    var v = row.Mesh.Vertices[index];
                    var p = trace.Vertices[trace.Indices[cursor++]];
                    var uv = v.UV * row.Instance.Tiling;
                    Check(p.PositionU == new Vector4(Vector3.Transform(v.Position, row.Instance.Model), uv.X) &&
                        p.NormalV == new Vector4(Vector3.UnitZ, uv.Y));
                }
            }
        }
    }

    public static void Edits(SceneWorld source, string? output)
    {
        using var world = source;
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var device = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        if (!device.SupportsPathTracing)
        {
            Console.WriteLine("SKIP · VK_KHR_ray_query unavailable.");
            return;
        }
        const int size = 128, frames = 24;
        using var target = new FloatRenderTarget(device, size, size);
        world.Settings.PathTracing = true;
        world.Settings.TraceView = TraceView.Albedo;
        var edited = world.CreateMaterial("Edited");
        var fixedColor = world.CreateMaterial("Fixed");
        fixedColor.Tint = new(0.1f, 0.6f, 0.8f, 1);
        var center = world.CreateMesh(Primitive.Sphere, edited);
        center.Transform.Scale = new(0.34f);
        for (int y = -2; y <= 2; ++y)
            for (int x = -2; x <= 2; ++x)
            {
                if (x == 0 && y == 0) continue;
                var sphere = world.CreateMesh(Primitive.Sphere, fixedColor);
                sphere.Transform.Scale = center.Transform.Scale;
                sphere.Transform.Position = new(0.4f * x, 0.4f * y, 0);
            }

        Vector4 Draw()
        {
            frame.Build(world, 1);
            return target.DrawScene(frame)[size / 2 * size + size / 2];
        }

        Draw();
        Draw();
        Check(device.TraceSceneBuilds == 1 && device.TraceSamples == 2);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < frames; i++)
        {
            edited.Tint = new((i + 1f) / frames, 0.25f, 0.12f, 1);
            edited.Roughness = i / (float)frames;
            Check(Vector4.Distance(Draw(), edited.Tint) < 0.001f && device.TraceSamples == 1);
        }
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Trace edits] {device.Statistics.Triangles} triangles, {frames} frames, {device.TraceSceneBuilds} builds, {ms:F2} ms, {bytes} B");
        Check(device.TraceSceneBuilds == 1);
        var unchanged = target.DrawScene(frame).ToArray();
        Check(device.TraceSamples == 2);
        if (output != null) VisibilityCases.Save(output, "edited", unchanged, size, size);

        int at = frame.TraceObjects.FindIndex(item => item.Instance.Model.Translation == Vector3.Zero);
        var green = new TextureData(1, 1, 1, false, [0, 255, 0, 255]);
        frame.TraceObjects[at] = frame.TraceObjects[at] with { Color = green };
        var pixel = target.DrawScene(frame)[size / 2 * size + size / 2];
        Check(Vector4.Distance(pixel, new(0, 0.25f, 0, 1)) < 0.001f && device.TraceSamples == 1);
        Check(Vector4.Distance(Draw(), edited.Tint) < 0.001f && device.TraceSceneBuilds == 1);
        edited.Surface = SurfaceModel.Coated;
        edited.Roughness = 0.2f;
        world.Settings.TraceView = TraceView.Roughness;
        Check(Math.Abs(Draw().X - 0.2f) < 0.001f && device.TraceSceneBuilds == 1);
        edited.Tiling = new(2, 2);
        Draw();
        Check(device.TraceSceneBuilds == 2 && device.TraceSamples == 1);
        edited.Emission = Vector3.One;
        Draw();
        Check(device.TraceSceneBuilds == 3 && device.TraceSamples == 1);
        center.Transform.Position += new Vector3(0.1f, 0, 0);
        Draw();
        Check(device.TraceSceneBuilds == 4 && device.TraceSamples == 1);
    }

    public static void Run(SceneWorld source, string? output = null)
    {
        using var world = source;
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        var settings = world.Settings;
        settings.PathTracing = true;
        settings.Background = new(0.2f, 0.4f, 0.6f, 1);
        var material = world.CreateMaterial("Mirror");
        material.Surface = SurfaceModel.Mirror;
        var cube = world.CreateMesh(Primitive.Cube, material);
        var light = world.CreateMaterial("Emitter");
        light.Emission = new(4, 0.01f, 0.01f);
        var behindCamera = world.CreateMesh(Primitive.Cube, light);
        behindCamera.Transform.Position = new(0, 0, 6);
        behindCamera.Transform.Scale = new(3, 3, 1);
        frame.Build(world, 1);
        Check(frame.Culled == 1 && frame.TraceObjects.Count == 2);
        var geometry = new TraceGeometry(frame.TraceObjects);
        Check(geometry.Triangles == 24 && geometry.Indices[1] == 12);
        Check(geometry.Maps.Count == 1 && geometry.Materials.Length == 2);
        Check(BitConverter.UInt32BitsToSingle(geometry.Indices[^1]) == 1);

        using var device = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(device, 64, 64);
        if (!device.SupportsPathTracing)
        {
            Console.WriteLine("SKIP · VK_KHR_ray_query unavailable, checking the forward preview.");
            Center();
            Check(device.TraceSamples == 0 && device.Statistics.Triangles == 12);
            return;
        }

        var reflection = Center();
        Check(reflection.X > 0.8f && reflection.Y < 0.1f);
        Check(device.TraceSamples == 1 && device.Accumulating && device.Statistics.Triangles == 24);
        Center();
        Check(device.TraceSamples == 2);
        settings.Denoise = false;
        settings.ExposureEV = -1;
        Check(Center().X < reflection.X && device.TraceSamples == 3);
        settings.ExposureEV = 0;
        settings.MainCamera!.Node.Transform.Position += new Vector3(0, 0, 0.25f);
        Center();
        Check(device.TraceSamples == 1);
        behindCamera.Active = false;
        var background = Center();
        Check(background.Z > background.X && device.TraceSamples == 1 && device.Statistics.Triangles == 12);
        material.Tint = new(0.85f, 0.15f, 0.2f, 1);
        settings.TraceView = TraceView.Albedo;
        frame.Build(world, 1);
        var plain = target.DrawScene(frame).ToArray();
        Check(Vector4.Distance(plain[32 * 64 + 32], material.Tint) < 0.001f);
        var mesh = frame.TraceObjects.Single().Mesh;
        var filter = cube.Get<MeshFilter>()!;
        filter.Deformed = new MeshData(mesh.Vertices, mesh.Indices,
            Enumerable.Range(0, 12).Select(i => new MeshPart(i * 3, 3, Vector4.One)).ToArray());
        frame.Build(world, 1);
        var split = target.DrawScene(frame).ToArray();
        if (output != null) VisibilityCases.Save(output, "split", split, 64, 64);
        int differences = split.Where((pixel, i) => pixel != plain[i]).Count();
        Console.WriteLine($"[Trace split] {frame.TraceObjects.Count} parts, {differences} changed pixels");
        Check(frame.TraceObjects.Count == 12 && differences == 0);
        filter.Deformed = null;
        settings.TraceView = TraceView.Normals;
        Check(Vector4.Distance(Center(), new(0.5f, 0.5f, 1, 1)) < 0.001f);
        settings.TraceView = TraceView.Roughness;
        Check(Math.Abs(Center().X - material.Roughness) < 0.001f);
        settings.TraceView = TraceView.AmbientOcclusion;
        Check(Center().X > 0.99f);
        settings.TraceView = TraceView.Depth;
        Check(Center().X is > 0.1f and < 0.5f);

        material.Surface = SurfaceModel.Diffuse;
        var sun = world.Add<DirectionalLight>(world.Create("Sun"));
        settings.Background = new(0, 0, 0, 1);
        settings.TraceView = TraceView.Direct;
        Check(Center().X > 0.2f);
        settings.TraceView = TraceView.Indirect;
        Check(Center().X < 0.001f);
        settings.TraceView = TraceView.Beauty;
        sun.Enabled = false;
        settings.Background = new(0.2f, 0.4f, 0.6f, 1);
        foreach (var surface in Enum.GetValues<SurfaceModel>())
        {
            material.Surface = surface;
            var pixel = Center();
            Check(float.IsFinite(pixel.X + pixel.Y + pixel.Z) && pixel.W == 1);
        }
        material.Surface = SurfaceModel.Diffuse;
        material.Emission = new(2);
        var emissive = Center();
        settings.Bloom = 1;
        Check(Center().X > emissive.X && device.TraceSamples == 2);
        settings.Bloom = 0;
        settings.FogDensity = 10;
        Check(Center().X < emissive.X && device.TraceSamples == 1);
        settings.FogDensity = 0;
        settings.MainCamera.ApertureRadius = 0.005f;
        Check(Center().X > 0.6f && device.TraceSamples == 1);
        settings.MainCamera.AspectRatio = 2;
        frame.Build(world, 1);
        var letterboxed = target.DrawScene(frame);
        Check(letterboxed[32].X < 0.01f && letterboxed[63 * 64 + 32].Z < 0.02f);
        settings.PathTracing = false;
        Center();
        Check(device.TraceSamples == 0 && frame.TraceObjects.Count == 0 && device.Statistics.DrawCalls == 1);
        cube.Active = false;
        Check(Center() == settings.Background);

        Vector4 Center()
        {
            frame.Build(world, 1);
            return target.DrawScene(frame)[32 * 64 + 32];
        }
    }

    public static void Reference(string reference)
    {
        const int side = 1024;
        var project = new ProjectPaths("Examples/Bathroom");
        _ = new ProjectBuilder(project).Build();
        using var assets = new AssetManager(project);
        using var world = SceneLoading.Startup(project, assets);
        using var frame = new SceneFrame(assets);
        frame.Build(world, 1);
        using var device = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        Check(device.SupportsPathTracing && frame.TraceObjects.Count == 33);
        using var target = new FloatRenderTarget(device, side, side);
        var pixels = target.DrawScene(frame, side);
        Check(device.TraceSamples == side && !device.Accumulating);
        Check(device.Statistics.Triangles == 592188);
        // Load the external comparison only after rendering. Neither application reads the reference image.
        using var stream = File.OpenRead(reference);
        using var codec = SKCodec.Create(stream);
        Check(codec != null && codec.Info.Width == side && codec.Info.Height == side);
        using var bmp = SKBitmap.Decode(codec!);
        var original = bmp.Pixels;
        double absolute = 0, squared = 0;
        var luma = new Vector2[pixels.Length];
        for (int i = 0; i < pixels.Length; i++)
        {
            var expected = original[i];
            luma[i] = 0.299f * Compare(pixels[i].X, expected.Red)
                    + 0.587f * Compare(pixels[i].Y, expected.Green)
                    + 0.114f * Compare(pixels[i].Z, expected.Blue);
        }
        double mae = absolute / (pixels.Length * 3);
        double psnr = 10 * Math.Log10(255.0 * 255 * pixels.Length * 3 / squared);
        double ssim = LuminanceSsim(luma, side);
        Console.WriteLine($"{device.DeviceName} · {side}×{side} · MAE {mae:F3}/255 · PSNR {psnr:F2} dB · SSIM {ssim:F5}");
        Check(mae < 4 && psnr > 30 && ssim > 0.94);

        Vector2 Compare(float linear, byte expected)
        {
            double srgb = linear <= 0.0031308f ? linear * 12.92 : 1.055 * Math.Pow(linear, 1.0 / 2.4) - 0.055;
            double error = Math.Round(Math.Clamp(srgb, 0, 1) * 255) - expected;
            absolute += Math.Abs(error);
            squared += error * error;
            return new((float)(expected + error), expected);
        }
    }

    // SSIM on display luma, 11×11 Gaussian window (sigma 1.5) with mirrored borders.
    private static double LuminanceSsim(Vector2[] luma, int side)
    {
        const int radius = 5;
        const double c1 = 2.55 * 2.55, c2 = 7.65 * 7.65;
        var weights = Enumerable.Range(-radius, 2 * radius + 1).Select(i => Math.Exp(-i * i / 4.5)).ToArray();
        double sum = weights.Sum();
        for (int i = 0; i < weights.Length; i++) weights[i] /= sum;
        double total = 0;
        for (int y = 0; y < side; y++)
        for (int x = 0; x < side; x++)
        {
            double a = 0, b = 0, square = 0, cross = 0;
            for (int j = -radius; j <= radius; j++)
            {
                int row = Reflect(y + j) * side;
                for (int i = -radius; i <= radius; i++)
                {
                    var pair = luma[row + Reflect(x + i)];
                    double w = weights[j + radius] * weights[i + radius];
                    double u = pair.X, v = pair.Y;
                    a += w * u;
                    b += w * v;
                    square += w * (u * u + v * v);
                    cross += w * u * v;
                }
            }
            double ab = a * b, norm = a * a + b * b;
            total += (2 * ab + c1) * (2 * (cross - ab) + c2) / ((norm + c1) * (square - norm + c2));
        }
        return total / luma.Length;

        int Reflect(int i) => i < 0 ? -i : i < side ? i : 2 * (side - 1) - i;
    }
}
