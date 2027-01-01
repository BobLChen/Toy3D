using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using RuntimeProfiling;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Rendering;
using Toy3D.Scenes;
using Toy3D.UI;
using VulkanMemory;
using static Tests;

internal static class UiGpuCases
{
    private static readonly UiColor White = new(255, 255, 255);
    private static readonly UiColor Red = new(255, 0, 0);
    private static readonly UiColor Blue = new(0, 0, 255);
    private static readonly CanvasTexture Ramp = new(2, 1, [255, 255, 255, 0, 255, 255, 255, 255]);

    public static void Glyphs()
    {
        var text = new string(Enumerable.Range(32, 96).Select(i => (char)i).ToArray()) +
            "ÁÉÇðñüôçÅÆŁœßĐëÐÞžΓαβθΩφДЖЙЮЯжл→↙≥∑≡☺♫✦中文编辑器渲染测试场景纹理贴图着色器";
        var faces = Enum.GetValues<Face>();
        var font = new FontAtlas();
        using var ui = new UiCanvas(fonts: font);
        foreach (var face in faces) Check(ui.Measure(text, 24, face) < 8192);
        Check(font.PageCount == 0);
        CanvasMesh Draw() => ui.Render(new(8192, 180), 1, c =>
        {
            foreach (var face in faces) c.Label(new(0, 60 * (int)face, 8192, 60), text, 24, face: face);
        });

        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        var mesh = Draw();
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        var pages = new HashSet<CanvasTexture>();
        long total = 0;
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var batch in mesh.Batches)
        {
            if (!pages.Add(batch.Texture)) continue;
            foreach (var patch in batch.Texture.Patches)
            {
                Check(patch.Width * patch.Height * 4 == patch.Pixels.Length);
                digest.AppendData(patch.Pixels.Span);
                total += patch.Pixels.Length;
            }
        }
        Check(total == font.TexelBytes && pages.Count == font.PageCount && font.GlyphCount >= 90);
        Console.WriteLine($"[Glyphs] {font.GlyphCount} glyphs, {pages.Count} pages, {total} bytes, " +
            $"{ms:F2} ms, {bytes} B allocated, SIMD {Vector.IsHardwareAccelerated} x{Vector<float>.Count}");
        Console.WriteLine($"[Font texels] {Convert.ToHexString(digest.GetHashAndReset())}");
        var vertices = mesh.Vertices.ToArray();
        ui.Invalidate();
        Check(Draw().Vertices.SequenceEqual(vertices) && font.TexelBytes == total && font.PageCount == pages.Count);
    }

    public static void Geometry()
    {
        var font = new FontAtlas();
        using var ui = new UiCanvas(fonts: font);
        var size = new Vector2(512, 256);
        var empty = ui.Render(size, 1, _ => { });
        Check(empty.Batches.IsEmpty && empty.Vertices.IsEmpty && font.GlyphCount == 0);
        Reject<InvalidDataException>(() => new FontAtlas(new byte[32]).Measure("A", 16));
        Check(ui.Measure("A", 24) > 0 && font.PageCount == 0, "Measuring does not bake glyphs");
        ui.Invalidate();
        var letters = ui.Render(size, 1, c => c.Label(c.Bounds, "AAAA", 40));
        Check(font.GlyphCount == 1 && font.PageCount == 1 && letters.Batches.Length == 1);
        Check(letters.Vertices.Length == 16 && letters.Indices.Length == 24 && letters.Styles.Length == 1);
        var page = letters.Batches[0].Texture;
        Check(page.Patches.Length == 1);
        var texels = page.Patches[0].Pixels.Span;
        int colored = 0, inside = 0, outside = 0;
        for (int i = 0; i < texels.Length; i += 4)
        {
            if (texels[i] != texels[i + 1] || texels[i + 1] != texels[i + 2]) colored++;
            if (texels[i + 3] > 128) inside++;
            if (texels[i + 3] < 128) outside++;
        }
        Check(colored > 10 && inside > 20 && outside > 20, "MSDF edge colors and signed alpha");
        ui.Invalidate();
        var next = ui.Render(size, 1, c => c.Label(c.Bounds, "Aé", 80));
        Check(next.Batches[0].Texture == page && page.Patches.Length == 2, "Reused A and appended accented glyph");
        Reject<InvalidOperationException>(() => _ = letters.Indices.Length);
        ui.Invalidate();
        var many = ui.Render(size, 1, c =>
        {
            for (int i = 0; i < 17000; i++) c.Panel(new(i % 400, i / 400, 1, 1), White, 0);
        });
        Check(many.Batches is [{ FirstIndex: 0, IndexCount: 102000 }] && many.Indices[^1] == 67999);
        Check(many.Indices.ToArray().Max() < many.Vertices.Length && many.Vertices[^1].Style == 16999);
        int pressed = 0;
        ui.Invalidate();
        ui.Render(size, 1, c => c.Mask(new(0, 0, 100, 100), 50, () =>
            c.Mask(new(0, 0, 100, 100), Ramp, () => c.Button("test", c.Bounds, "Mask", () => pressed++))));
        void Click(float x, float y) { ui.Down(new(x, y)); ui.Up(new(x, y)); }
        Click(96, 4);
        Click(25, 50);
        Check(pressed == 0, "Transparent and rounded corners ignore input");
        Click(75, 50);
        Check(pressed == 1);
        ui.Invalidate();
        Reject<InvalidOperationException>(() => ui.Render(size, 1, _ => ui.Render(size, 1, _ => { })));
        Check(ui.Dirty);
        var clean = ui.Render(size, 1, c => c.Panel(c.Bounds, White));
        Check(clean.Batches is [{ IndexCount: 6 }] && clean.Styles[0].Mask == 0);
    }

    public static void Pixels(string? directory)
    {
        const int w = 768, h = 384;
        var size = new Vector2(w, h);
        using var scene = new SceneWorld();
        scene.Settings.Background = Vector4.UnitW;
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var gpu = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(gpu, w, h);
        var font = new FontAtlas(pageLimit: 1);
        using var ui = new UiCanvas(fonts: font);
        var a = new CanvasTexture(1, 1, [255, 0, 0, 255]);
        var b = new CanvasTexture(1, 1, [0, 255, 0, 128]);
        var place = CanvasPlacement.Screen(size, size, Vector2.Zero);
        var text = "MW 42";
        var circle = White;
        void Content(UiCanvas c)
        {
            c.Gradient(new(16, 16, 128, 64), Red, Blue, Vector2.UnitX, 18);
            c.Panel(new(166, 16, 128, 64), White, 16, 4);
            c.Shadow(new(324, 24, 100, 48), White, 9, 5, new(4, 2));
            c.Panel(new(324, 24, 100, 48), Blue, 9);
            c.Circle(500, 48, 32, circle);
            c.Line(570, 74, 710, 22, White, 6);
            c.Clip(new(16, 100, 130, 80), () => c.Clip(new(40, 110, 100, 100), () =>
                c.Panel(new(0, 85, 150, 115), Blue, 0)));
            c.Mask(new(160, 100, 100, 100), 50, () => c.Mask(new(182, 98, 120, 100), 12, () =>
                c.Panel(new(160, 90, 150, 120), White, 0)));
            c.Mask(new(300, 108, 112, 80), Ramp, () => c.Panel(new(290, 100, 140, 108), Red, 0));
            c.Image(new(450, 108, 100, 80), a);
            c.Image(new(470, 116, 60, 64), a);
            c.Image(new(480, 124, 120, 48), b);
            c.Image(new(520, 132, 120, 32), a);
            c.Label(new(16, 210, 395, 112), text, 94, White, Face.Strong);
            c.Label(new(426, 214, 335, 98), "渲染界面", 72, White);
            c.Label(new(16, 320, 414, 48), "SDF / MSDF    Toy3D    Café    0123456789", 14, White);
        }
        CanvasMesh Submit()
        {
            var mesh = ui.Render(size, 1, Content);
            frame.Build(scene, (float)w / h);
            frame.Overlays.Add(place.Layer(mesh));
            return mesh;
        }
        var mesh = Submit();
        var pixels = target.DrawScene(frame).ToArray();
        if (directory != null) VisibilityCases.Save(directory, "ui-primitives", pixels, w, h);
        Vector4 At(int x, int y) => pixels[y * w + x];
        Check(pixels.All(p => float.IsFinite(p.LengthSquared()) && p.W == 1));
        Check(At(17, 17) == Vector4.UnitW && At(24, 48).X > 0.9f && At(136, 48).Z > 0.9f);
        Check(Math.Abs(At(80, 48).X - 0.5f) < 0.01f && Math.Abs(At(80, 48).Z - 0.5f) < 0.01f);
        Check(At(166, 48).X == 1 && At(170, 48).X == 0 && At(167, 17).X == 0);
        Check(At(385, 50).Z == 1 && At(428, 48).X > At(436, 48).X && At(436, 48).X > 0);
        Check(At(500, 48).X == 1 && At(470, 18).X == 0 && At(640, 48).X > 0.99f);
        Check(At(39, 140).Z == 0 && At(40, 140).Z == 1 && At(139, 179).Z == 1 && At(139, 180).Z == 0);
        Check(At(184, 102).X == 0 && At(174, 150).X == 0 && At(205, 150).X == 1);
        Check(At(305, 144).X == 0 && At(356, 144).X is > 0.49f and < 0.52f && At(406, 144).X == 1);
        Check(At(455, 140).X == 1 && At(510, 140).Y is > 0.49f and < 0.51f && At(530, 140).Y == 0);
        int Ink(int x, int y, int width, int height)
        {
            int count = 0;
            for (int row = y; row < y + height; row++)
            for (int col = x; col < x + width; col++)
                if (At(col, row).X > 0.3f) count++;
            return count;
        }
        Check(Ink(16, 210, 395, 110) > 1000 && Ink(16, 320, 414, 48) > 200);
        Check(Ink(426, 214, 335, 98) > 600);
        var first = gpu.LastCanvas;
        Check(first.Draws == 4 && first.Textures == 4, $"Expected A, B, A, font batches. {first}");
        Check(mesh.Batches[0].Texture == a && mesh.Batches[0].Mask == Ramp);
        Check(mesh.Batches[1].Texture == b && mesh.Batches[2].Texture == a);
        Check(first.TextureUploadBytes == font.TexelBytes + 16);
        Check(first.GeometryCacheBytes >= first.GeometryUploadBytes && first.GeometryCacheBytes <= 256 * 1024);
        ui.Invalidate();
        Submit();
        Check(target.DrawScene(frame).SequenceEqual(pixels));
        Check(gpu.LastCanvas is { GeometryUploadBytes: 0, TextureUploadBytes: 0 });
        long before = font.TexelBytes;
        ui.Invalidate();
        text = "MW 427";
        Submit();
        target.RenderScene(frame);
        Check(gpu.LastCanvas.TextureUploadBytes > 0 && gpu.LastCanvas.TextureUploadBytes == font.TexelBytes - before,
            "Only appended glyph uploaded");
        ui.Invalidate();
        text = "MW";
        Submit();
        target.RenderScene(frame);
        Check(gpu.LastCanvas is { GeometryUploadBytes: > 0, TextureUploadBytes: 0 });
        foreach (var strategy in new[] { BufferAlgorithms.FirstFit, BufferAlgorithms.Linear, BufferAlgorithms.Buddy, BufferAlgorithms.Tlsf })
        {
            gpu.SwitchStrategy(strategy);
            var next = target.DrawScene(frame);
            Check(next[48 * w + 500].X == 1 && gpu.LastCanvas is { Draws: 4, GeometryUploadBytes: > 0, TextureUploadBytes: 0 });
            var reference = next.ToArray();
            circle = Blue;
            ui.Invalidate();
            Submit();
            var changed = target.DrawScene(frame)[48 * w + 500];
            Check(changed.Z == 1 && changed.X == 0);
            Check(gpu.LastCanvas is { GeometryUploadBytes: > 0 and <= 8, TextureUploadBytes: 0 });
            Console.WriteLine($"[UI partial] {gpu.LastCanvas.GeometryUploadBytes} bytes, cache {gpu.LastCanvas.GeometryCacheBytes} B");
            circle = White;
            ui.Invalidate();
            Submit();
            Check(target.DrawScene(frame).SequenceEqual(reference));
        }

        // A cached mesh may outlive atlas eviction and its frame slot's texture.
        var retained = target.DrawScene(frame).ToArray();
        var oldPage = Submit().Batches[^1].Texture;
        FontCacheCases.Overflow(font);
        Check(font.EvictedPages == 1 && Submit().Batches[^1].Texture == oldPage);
        Check(target.DrawScene(frame).SequenceEqual(retained));
        frame.Build(scene, (float)w / h);
        target.RenderScene(frame);
        Check(gpu.LastCanvas.Textures == 0);
        Submit();
        Check(target.DrawScene(frame).SequenceEqual(retained) && gpu.LastCanvas.TextureUploadBytes > 0);
        font.Clear();
        ui.Invalidate();
        Check(Submit().Batches[^1].Texture != oldPage);
        // The shorter title changes glyph packing and thus normalized UVs. Allow
        // sub-texel interpolation differences only inside the three text rows.
        var repacked = target.DrawScene(frame);
        int changedPixels = 0;
        float maxDifference = 0;
        for (int i = 0; i < retained.Length; i++)
        {
            if (repacked[i] == retained[i]) continue;
            Check(i / w >= 210);
            changedPixels++;
            maxDifference = Math.Max(maxDifference, Vector4.Distance(repacked[i], retained[i]));
        }
        Console.WriteLine($"[UI repack] {changedPixels} changed pixels, max delta {maxDifference}, {gpu.LastCanvas.Textures} textures");
        Check(maxDifference <= 0.02f && gpu.LastCanvas.Textures == 4);
        font.Clear();
        text = "MW 42";
        ui.Invalidate();
        Submit();
        Check(target.DrawScene(frame).SequenceEqual(pixels), "Identical packing must be bit-exact");

        // Larger streams bypass the comparison cache. A shorter prefix can
        // still draw correctly, including after an intervening empty layer.
        void Grid(int count)
        {
            ui.Invalidate();
            var panel = ui.Render(size, 1, c =>
            {
                for (int i = 0; i < count; i++)
                    c.Panel(new(4 * (i % 64), 4 * (i / 64), 4, 4), Red, 0);
            });
            frame.Build(scene, (float)w / h);
            frame.Overlays.Add(place.Layer(panel));
        }
        Grid(4096);
        var grid = target.DrawScene(frame).ToArray();
        Console.WriteLine($"[UI grid] edge {grid[200 * w + 200]}, center {grid[201 * w + 201]}, {gpu.LastCanvas}");
        if (directory != null) VisibilityCases.Save(directory, "ui-grid", grid, w, h);
        Check(grid[201 * w + 201].X == 1 && gpu.LastCanvas.GeometryCacheBytes <= 256 * 1024);
        Grid(0);
        Check(target.DrawScene(frame)[0].X == 0 && gpu.LastCanvas.Draws == 0);
        Grid(64);
        var row = target.DrawScene(frame);
        Check(row[w + 1].X == 1 && row[200 * w + 200].X == 0);
        Grid(4096);
        Check(target.DrawScene(frame).SequenceEqual(grid) && gpu.LastCanvas.GeometryCacheBytes <= 256 * 1024);
        frame.Build(scene, (float)w / h);
        target.RenderScene(frame);
        Check(gpu.LastCanvas == default && !gpu.LastGraph.Any(pass => pass.Name == "UI"));
        Console.WriteLine($"[UI] {first} · {font.GlyphCount} glyphs · {font.PageCount} pages");
    }
}
