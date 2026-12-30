using System.Numerics;
using Toy3D.Core;

namespace Toy3D.UI;

/// <summary>Shared by canvases on the same UI thread. Font files, glyphs and atlas pages are loaded on demand.</summary>
public sealed class FontAtlas
{
    internal const int Em = 40, Spread = 4;
    private const int Side = 640;
    private readonly Lazy<TrueType?>[] _faces;
    private readonly Dictionary<(Face, int), (TrueType Font, int Id)> _map = [];
    private readonly Dictionary<(TrueType, int), Entry> _glyphs = [];
    private CanvasTexture? _page;
    private int _x, _y, _rowHeight;
    public int PageCount { get; private set; }
    public int GlyphCount => _glyphs.Count;
    public long TexelBytes { get; private set; }

    internal readonly record struct Entry(float Advance, CanvasTexture? Page, Vector4 UV, Box Plane);

    public FontAtlas(ReadOnlyMemory<byte> regular = default, ReadOnlyMemory<byte> strong = default,
        ReadOnlyMemory<byte> mono = default, ReadOnlyMemory<byte> fallback = default)
    {
        _faces =
        [
            new(() => Load(regular, "segoeui.ttf", "DejaVuSans.ttf", "Arial.ttf")),
            new(() => Load(strong, "seguisb.ttf", "DejaVuSans-Bold.ttf", "Arial Bold.ttf")),
            new(() => Load(mono, "consola.ttf", "DejaVuSansMono.ttf", "Courier New.ttf")),
            new(() => Load(fallback, "msyh.ttc", "simhei.ttf", "DroidSansFallbackFull.ttf", "Arial Unicode.ttf")),
        ];
    }

    private static TrueType? Load(ReadOnlyMemory<byte> font, params string[] files)
    {
        if (!font.IsEmpty) return new(font);
        string[] locations = OperatingSystem.IsWindows() ? [Environment.GetFolderPath(Environment.SpecialFolder.Fonts)] :
            OperatingSystem.IsMacOS() ? ["/System/Library/Fonts/Supplemental", "/Library/Fonts"] :
            ["/usr/share/fonts/truetype/dejavu", "/usr/share/fonts/dejavu", "/usr/share/fonts/truetype/droid"];
        foreach (string folder in locations)
        foreach (string name in files)
        {
            if (string.IsNullOrEmpty(folder)) continue;
            string path = Path.Combine(folder, name);
            if (File.Exists(path) && new FileInfo(path).Length <= 64 * 1024 * 1024)
                return new(File.ReadAllBytes(path));
        }
        return null;
    }

    private TrueType Primary(Face face) => _faces[(int)face].Value ?? _faces[0].Value ??
        throw new FileNotFoundException("No TrueType UI font available. Supply the regular face to FontAtlas.");

    private (TrueType Font, int Id) Resolve(int code, Face face)
    {
        if (_map.TryGetValue((face, code), out var mapped)) return mapped;
        var font = Primary(face);
        int id = font.Glyph(code);
        if (id == 0 && face != Face.Normal)
        {
            font = Primary(Face.Normal);
            id = font.Glyph(code);
        }
        if (id == 0 && _faces[3].Value is { } other && other.Glyph(code) is > 0 and var alt)
            (font, id) = (other, alt);
        if (id == 0) id = font.Glyph('?');
        return _map[(face, code)] = (font, id);
    }

    internal float Baseline(Face face) => Primary(face).Baseline;

    public float Measure(string text, float size, Face face = Face.Normal)
    {
        if (!float.IsFinite(size) || size <= 0) throw new ArgumentOutOfRangeException(nameof(size));
        float total = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var (font, id) = Resolve(rune.Value, face);
            total += font.Advance(id);
        }
        return total * size;
    }

    internal Entry Get(int code, Face face, bool bake)
    {
        var key = Resolve(code, face);
        if (_glyphs.TryGetValue(key, out var entry)) return entry;
        float advance = key.Font.Advance(key.Id);
        var blank = new Entry(advance, null, default, default);
        if (!bake) return blank;
        var points = key.Font.Outline(key.Id);
        if (points.Count == 0) return _glyphs[key] = blank;
        var pixels = GlyphField.Build(points, (float)Em / key.Font.Units, out Box plane);
        int w = (int)plane.Width, h = (int)plane.Height;
        if (_x + w > Side) { _x = 0; _y += _rowHeight; _rowHeight = 0; }
        if (_page == null || _y + h > Side)
        {
            // Pages never move live glyphs. Only the appended rectangles have to be sent to another frame slot.
            if (PageCount >= 32) throw new InvalidOperationException("UI font atlas full. Reset the font scope.");
            _page = new(Side, Side);
            _x = _y = _rowHeight = 0;
            PageCount++;
        }
        _page.Append(_x, _y, w, h, pixels);
        TexelBytes += pixels.Length;
        // Leave a one-texel gutter so bilinear filtering never reads another glyph.
        var uv = new Vector4(_x + 1, _y + 1, _x + w - 1, _y + h - 1) / Side;
        _x += w;
        _rowHeight = Math.Max(_rowHeight, h);
        return _glyphs[key] = new(advance, _page, uv,
            new((plane.X + 1) / Em, (plane.Y + 1) / Em, (plane.Width - 2) / Em, (plane.Height - 2) / Em));
    }
}
