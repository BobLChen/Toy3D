using System.Numerics;
using Toy3D.Core;

namespace Toy3D.UI;

/// <summary>Shared by canvases on the same UI thread. Font files, glyphs and atlas pages are loaded on demand.</summary>
public sealed class FontAtlas
{
    internal const int Em = 40, Spread = 4;
    private const int Side = 640;
    private readonly Lazy<TrueType?>[] _faces;
    // Bounded direct-mapped lookup. Allocate only the ranges actually measured.
    private readonly record struct Mapping(int Tag, int Id, TrueType? Font);
    private readonly Mapping[]?[] _map = new Mapping[64][];
    private sealed class Page
    {
        public readonly CanvasTexture Texture = new(Side, Side);
        public readonly List<(TrueType, int)> Keys = [];
        public int Bytes;
    }
    private readonly LinkedList<Page> _pages = [];
    private readonly Dictionary<(TrueType, int), (Entry Glyph, LinkedListNode<Page>? Owner)> _glyphs = [];
    private LinkedListNode<Page>? _page;
    private int _blanks;
    private GlyphField? _field;
    private int _x, _y, _rowHeight;
    public int PageLimit { get; }
    public int PageCount => _pages.Count;
    public long EvictedPages { get; private set; }
    public int GlyphCount => _glyphs.Count;
    public long TexelBytes { get; private set; }

    internal readonly record struct Entry(float Advance, CanvasTexture? Page, Vector4 UV, Box Plane);

    public FontAtlas(ReadOnlyMemory<byte> regular = default, ReadOnlyMemory<byte> strong = default,
        ReadOnlyMemory<byte> mono = default, ReadOnlyMemory<byte> fallback = default)
        : this(32, regular, strong, mono, fallback) { }

    public FontAtlas(int pageLimit, ReadOnlyMemory<byte> regular = default, ReadOnlyMemory<byte> strong = default,
        ReadOnlyMemory<byte> mono = default, ReadOnlyMemory<byte> fallback = default)
    {
        if (pageLimit is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(pageLimit));
        PageLimit = pageLimit;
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
        int tag = code | ((int)face << 21);
        int slot = (code + ((int)face << 8)) & 8191;
        var range = _map[slot >> 7] ??= new Mapping[128];
        ref var mapped = ref range[slot & 127];
        if (mapped.Tag == tag && mapped.Font != null) return (mapped.Font, mapped.Id);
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
        mapped = new(tag, id, font);
        return (font, id);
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

    /// <summary>Drop cached glyphs and mappings. Existing meshes retain their append-only textures.</summary>
    public void Clear()
    {
        Array.Clear(_map);
        _pages.Clear();
        _glyphs.Clear();
        _glyphs.TrimExcess();
        _page = null;
        _field = null;
        _blanks = 0;
        TexelBytes = 0;
    }

    private void Touch(LinkedListNode<Page> node)
    {
        if (node == _pages.Last) return;
        _pages.Remove(node);
        _pages.AddLast(node);
    }

    private void BeginPage()
    {
        if (_pages.Count == PageLimit)
        {
            var oldest = _pages.First!.Value;
            _pages.RemoveFirst();
            foreach (var key in oldest.Keys) _glyphs.Remove(key);
            TexelBytes -= oldest.Bytes;
            EvictedPages++;
        }
        // Meshes on other canvases and frame slots may still reference evicted pages.
        // Always allocate a new texture, never repack or overwrite previously published UVs.
        _page = _pages.AddLast(new Page());
        _x = _y = _rowHeight = 0;
    }

    internal Entry Get(int code, Face face, bool bake)
    {
        var key = Resolve(code, face);
        if (_glyphs.TryGetValue(key, out var cached))
        {
            if (bake && cached.Owner != null) Touch(cached.Owner);
            return cached.Glyph;
        }
        float advance = key.Font.Advance(key.Id);
        var blank = new Entry(advance, null, default, default);
        if (!bake) return blank;
        var pixels = (_field ??= new()).Build(key.Font, key.Id, out Box plane);
        if (pixels == null)
        {
            if (_blanks < 256)
            {
                _glyphs[key] = (blank, null);
                _blanks++;
            }
            return blank;
        }
        int w = (int)plane.Width, h = (int)plane.Height;
        if (_x + w > Side) { _x = 0; _y += _rowHeight; _rowHeight = 0; }
        if (_page == null || _y + h > Side) BeginPage();
        var node = _page!;
        Touch(node);
        var page = node.Value;
        page.Texture.Append(_x, _y, w, h, pixels);
        page.Keys.Add(key);
        page.Bytes += pixels.Length;
        TexelBytes += pixels.Length;
        // Leave a one-texel gutter so bilinear filtering never reads another glyph.
        var uv = new Vector4(_x + 1, _y + 1, _x + w - 1, _y + h - 1) / Side;
        _x += w;
        _rowHeight = Math.Max(_rowHeight, h);
        var entry = new Entry(advance, page.Texture, uv,
            new((plane.X + 1) / Em, (plane.Y + 1) / Em, (plane.Width - 2) / Em, (plane.Height - 2) / Em));
        _glyphs[key] = (entry, node);
        return entry;
    }
}
