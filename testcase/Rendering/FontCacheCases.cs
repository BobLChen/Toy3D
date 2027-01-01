using System.Diagnostics;
using System.Text;
using Toy3D.Core;
using Toy3D.UI;
using static Tests;

internal static class FontCacheCases
{
    public static void Stream()
    {
        Reject<ArgumentOutOfRangeException>(() => new FontAtlas(0));
        Reject<ArgumentOutOfRangeException>(() => new FontAtlas(33));
        var font = new FontAtlas();
        Check(font.PageLimit == 32);
        var input = new StringBuilder();
        for (int i = 0; i < 131072; i++) input.Append(char.ConvertFromUtf32(i + 0x20000));
        string text = input.ToString();
        font.Measure(text[..2], 16);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        float width = font.Measure(text, 16);
        Console.WriteLine($"[Font stream] 131072 code points, {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2} ms, " +
            $"{GC.GetAllocatedBytesForCurrentThread() - before} B allocated");
        Check(width > 0 && font.PageCount == 0 && font.TexelBytes == 0);
        before = GC.GetAllocatedBytesForCurrentThread();
        float repeated = font.Measure(text, 16);
        Check(repeated == width && GC.GetAllocatedBytesForCurrentThread() == before);

        using var ui = new UiCanvas(fonts: font);
        start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 10240; i += 128)
        {
            var line = new string(Enumerable.Range(0x4e00 + i, 128).Select(c => (char)c).ToArray());
            ui.Invalidate();
            var mesh = ui.Render(new(4096, 48), 1, c => c.Label(c.Bounds, line, 20));
            Check(!mesh.Batches.IsEmpty && font.PageCount <= 32);
            Check(font.TexelBytes <= (long)font.PageCount * 640 * 640 * 4);
        }
        Console.WriteLine($"[Font stream] 10240 CJK scalars, {font.PageCount} pages, {font.EvictedPages} evicted, {font.GlyphCount} glyphs, " +
            $"{font.TexelBytes} B retained in {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2} ms");
    }

    public static void Reuse()
    {
        var font = new FontAtlas(pageLimit: 2);
        using var original = new UiCanvas(fonts: font);
        using var next = new UiCanvas(fonts: font);
        CanvasMesh Draw(UiCanvas ui)
        {
            ui.Invalidate();
            return ui.Render(new(96, 48), 1, c => c.Label(c.Bounds, "A", 24));
        }
        var mesh = Draw(original);
        var page = mesh.Batches[0].Texture;
        var glyph = page.Patches[0].Pixels.ToArray();
        var vertices = mesh.Vertices.ToArray();
        Overflow(font, keepA: true);
        Check(Draw(next).Batches[0].Texture == page, "A hit must keep the oldest page resident");
        Check(font.PageCount == 2 && font.EvictedPages == 1);
        int count = page.Patches.Length;
        Overflow(font);
        Overflow(font);
        var fresh = Draw(next).Batches[0].Texture;
        Check(fresh != page && page.Patches.Length == count);
        Check(fresh.Patches[^1].Pixels.Span.SequenceEqual(glyph), "Re-rasterized glyph changed");
        Check(font.PageCount == 2 && font.TexelBytes <= 2 * 640 * 640 * 4);
        font.Clear();
        Check(font.PageCount == 0 && font.TexelBytes == 0 && font.GlyphCount == 0);
        Check(mesh.Batches[0].Texture == page && mesh.Vertices.SequenceEqual(vertices));
        Check(page.Patches[0].Pixels.Span.SequenceEqual(glyph));
        var reset = Draw(next);
        Check(reset.Batches[0].Texture != page && reset.Vertices.SequenceEqual(vertices));
        Check(font.PageCount == 1 && font.GlyphCount == 1 && font.TexelBytes == glyph.Length);

        // Each pair below aliases the same mapping slot. A hit must still compare face and scalar.
        var faces = Enum.GetValues<Face>();
        foreach (var face in faces)
        {
            float expected = font.Measure("A", 17, face);
            font.Measure("\u2041", 17, face);
            Check(font.Measure("A", 17, face) == expected);
            font.Measure("\u0141", 17, Face.Normal);
            Check(font.Measure("A", 17, face) == expected);
        }
    }

    public static void Overflow(FontAtlas font, bool keepA = false)
    {
        using var writer = new UiCanvas(fonts: font);
        long initial = font.EvictedPages;
        foreach (var face in Enum.GetValues<Face>())
        {
            for (int block = 0xa1; block < 0x600; block += 64)
            {
                writer.Invalidate();
                writer.Render(new(128, 48), 1, c =>
                {
                    for (int i = 0; i < 64 && font.EvictedPages == initial; i++)
                    {
                        if (keepA) c.Label(c.Bounds, "A", 24);
                        c.Label(c.Bounds, ((char)(block + i)).ToString(), 24, face: face);
                    }
                });
                if (font.EvictedPages > initial) return;
            }
        }
        throw new InvalidOperationException("Could not fill the test atlas.");
    }
}
