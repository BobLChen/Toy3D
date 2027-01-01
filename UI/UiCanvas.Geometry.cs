using System.Numerics;
using Toy3D.Core;

namespace Toy3D.UI;

public sealed partial class UiCanvas
{
    // Keep primitive IDs in sync with resources/ui.shader.
    private const uint Rectangle = 0, Segment = 1, DropShadow = 2, Glyph = 3, Sprite = 4, AlphaMask = 5;
    private static readonly CanvasTexture White = new(1, 1, [255, 255, 255, 255]);
    private readonly List<CanvasVertex> _vertices = [];
    private readonly List<uint> _indices = [];
    private readonly List<CanvasStyle> _styles = [];
    private readonly List<CanvasBatch> _batches = [];
    private int _first;
    private CanvasTexture? _texture, _batchMask;
    private MaskNode? _mask;

    private void BeginMesh()
    {
        _vertices.Clear();
        _indices.Clear();
        _styles.Clear();
        _batches.Clear();
        _texture = _batchMask = null;
        _mask = null;
        _first = 0;
    }

    private void FinishBatch()
    {
        if (_first == _indices.Count) return;
        _batches.Add(new((uint)_first, (uint)(_indices.Count - _first), _texture ?? White, _batchMask));
        _first = _indices.Count;
        _texture = _batchMask = null;
    }

    private bool Visible(Box box) => box.Width > 0 && box.Height > 0 && _clip.Width > 0 && _clip.Height > 0 &&
        box.X < _clip.Right && box.Right > _clip.X && box.Y < _clip.Bottom && box.Bottom > _clip.Y;

    private uint Style(uint kind, Vector4 bounds, Vector4 parameters, UiColor a, UiColor b)
    {
        if (!_drawing) throw new InvalidOperationException("Draw from inside UiCanvas.Render.");
        if (_styles.Count >= 262144) throw new InvalidOperationException("Too many canvas primitives.");
        _styles.Add(new(bounds, new(_clip.X, _clip.Y, _clip.Right, _clip.Bottom), parameters,
            a.Packed, b.Packed, kind, _mask?.Index ?? 0));
        return (uint)_styles.Count - 1;
    }

    // Consecutive compatible items share one draw. Untextured items work with either sampler.
    private void Quad(Box box, uint style, CanvasTexture? texture = null, Vector4 uv = default)
    {
        var alpha = _mask?.Texture;
        if ((_texture != null && texture != null && texture != _texture) ||
            (_batchMask != null && alpha != null && alpha != _batchMask)) FinishBatch();
        _texture ??= texture;
        _batchMask ??= alpha;
        if (_vertices.Count >= 1_048_576) throw new InvalidOperationException("Too many canvas vertices.");
        uint i = (uint)_vertices.Count;
        _vertices.Add(new(new(box.X, box.Y), new(uv.X, uv.Y), style));
        _vertices.Add(new(new(box.Right, box.Y), new(uv.Z, uv.Y), style));
        _vertices.Add(new(new(box.X, box.Bottom), new(uv.X, uv.W), style));
        _vertices.Add(new(new(box.Right, box.Bottom), new(uv.Z, uv.W), style));
        _indices.Add(i); _indices.Add(i + 1); _indices.Add(i + 2);
        _indices.Add(i + 2); _indices.Add(i + 1); _indices.Add(i + 3);
    }

    private static Vector4 Rect(Box r) => new(r.Center, r.Width * 0.5f, r.Height * 0.5f);
    private static float Radius(Box r, float radius) => Math.Min(Math.Max(radius, 0), Math.Min(r.Width, r.Height) / 2);

    public void Panel(Box box, UiColor color, float radius = 6, float stroke = 0) =>
        Gradient(box, color, color, Vector2.UnitY, radius, stroke);

    public void Gradient(Box box, UiColor from, UiColor to, Vector2 direction, float radius = 6, float stroke = 0)
    {
        if (box.Width <= 0 || box.Height <= 0) return;
        float pad = Math.Max(stroke, 0) * 0.5f + 1;
        var bounds = box.Inset(-pad, -pad);
        if (!Visible(bounds)) return;
        float length = Math.Abs(direction.X) * box.Width + Math.Abs(direction.Y) * box.Height;
        var axis = length > 0 ? direction / length : Vector2.Zero;
        Quad(bounds, Style(Rectangle, Rect(box), new(Radius(box, radius), stroke, axis.X, axis.Y), from, to));
    }

    public void Shadow(Box box, UiColor color, float radius, float blur, Vector2 offset)
    {
        if (box.Width <= 0 || box.Height <= 0 || !(blur > 0)) return;
        box = box with { X = box.X + offset.X, Y = box.Y + offset.Y };
        var bounds = box.Inset(-blur * 3, -blur * 3);
        if (Visible(bounds)) Quad(bounds, Style(DropShadow, Rect(box), new(Radius(box, radius), blur, 0, 0), color, color));
    }

    public void Circle(float x, float y, float radius, UiColor color, float stroke = 0) =>
        Panel(new(x - radius, y - radius, radius * 2, radius * 2), color, radius, stroke);

    public void Line(float x, float y, float x2, float y2, UiColor color, float stroke = 1)
    {
        if (!(stroke > 0)) return;
        float pad = stroke / 2 + 1;
        var bounds = new Box(Math.Min(x, x2) - pad, Math.Min(y, y2) - pad, Math.Abs(x - x2) + pad * 2,
            Math.Abs(y - y2) + pad * 2);
        if (Visible(bounds)) Quad(bounds, Style(Segment, new(x, y, x2, y2), new(stroke / 2, 0, 0, 0), color, color));
    }

    public void Image(Box box, CanvasTexture image, UiColor? tint = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        var color = tint ?? new UiColor(255, 255, 255);
        if (Visible(box)) Quad(box, Style(Sprite, Rect(box), default, color, color), image, new(0, 0, 1, 1));
    }

    public float Measure(string text, float size = 13, Face face = Face.Normal) => Fonts.Measure(text, size, face);

    public void Label(Box box, string text, float size = 13, UiColor? color = null, Face face = Face.Normal,
        TextAlign align = TextAlign.Left)
    {
        if (text.Length == 0 || !Visible(box)) return;
        if (!float.IsFinite(size) || size <= 0) throw new ArgumentOutOfRangeException(nameof(size));
        float width = align == TextAlign.Left ? 0 : Measure(text, size, face);
        float x = align == TextAlign.Left ? box.X : align == TextAlign.Center ? box.Center.X - width / 2 : box.Right - width;
        float y = MathF.Round((box.Center.Y + Fonts.Baseline(face) * size) * _scale) / _scale;
        var ink = color ?? Theme.Text;
        var previous = _clip;
        _clip = _clip.Intersect(box);
        try
        {
            uint style = Style(Glyph, default, new(FontAtlas.Spread, 0, 0, 0), ink, ink);
            foreach (var rune in text.EnumerateRunes())
            {
                if (x >= _clip.Right + size) break;
                var glyph = Fonts.Get(rune.Value, face, x + size >= _clip.X);
                if (glyph.Page != null)
                {
                    var p = glyph.Plane;
                    var r = new Box(x + size * p.X, y + size * p.Y, size * p.Width, size * p.Height);
                    if (Visible(r)) Quad(r, style, glyph.Page, glyph.UV);
                }
                x += glyph.Advance * size;
            }
        }
        finally { _clip = previous; }
    }

    public void Clip(Box box, Action draw)
    {
        var previous = _clip;
        _clip = _clip.Intersect(box);
        try { draw(); }
        finally { _clip = previous; }
    }

    public void Mask(Box box, float radius, Action draw) => Masked(box, radius, null, draw);
    public void Mask(Box box, CanvasTexture alpha, Action draw) => Masked(box, 0, alpha, draw);

    private void Masked(Box box, float radius, CanvasTexture? texture, Action draw)
    {
        if (texture != null && (texture.Patches.Length != 1 || texture.Patches[0].Width != texture.Width ||
            texture.Patches[0].Height != texture.Height)) throw new ArgumentException("A mask needs a complete image.");
        var parent = _mask;
        if (parent?.Depth >= 16) throw new InvalidOperationException("Maximum mask depth is 16.");
        if (texture != null && parent?.Texture != null && texture != parent.Texture)
            throw new InvalidOperationException("Nested texture masks must use the same image.");
        radius = Radius(box, radius);
        uint id = Style(texture == null ? Rectangle : AlphaMask, Rect(box), new(radius, 0, 0, 0), default, default);
        _mask = new(parent, id + 1, box, radius, texture);
        try { Clip(box, draw); }
        finally { _mask = parent; }
    }

    private sealed class MaskNode(MaskNode? parent, uint index, Box box, float radius, CanvasTexture? image)
    {
        public int Depth { get; } = (parent?.Depth ?? 0) + 1;
        public uint Index => index;
        public CanvasTexture? Texture { get; } = image ?? parent?.Texture;

        public bool Contains(Vector2 p)
        {
            if (!box.Contains(p)) return false;
            var d = Vector2.Abs(p - box.Center) - new Vector2(box.Width / 2 - radius, box.Height / 2 - radius);
            if (Vector2.Max(d, Vector2.Zero).LengthSquared() > radius * radius) return false;
            if (image != null)
            {
                float x = Math.Clamp((p.X - box.X) / box.Width * image.Width - 0.5f, 0, image.Width - 1);
                float y = Math.Clamp((p.Y - box.Y) / box.Height * image.Height - 0.5f, 0, image.Height - 1);
                float Row(int row)
                {
                    var pixels = image.Patches[0].Pixels.Span;
                    int start = 4 * (row * image.Width + (int)x) + 3;
                    return float.Lerp(pixels[start], pixels[(int)x + 1 < image.Width ? start + 4 : start], x - (int)x);
                }
                if (float.Lerp(Row((int)y), Row(Math.Min((int)y + 1, image.Height - 1)), y - (int)y) < 127.5f) return false;
            }
            return parent?.Contains(p) ?? true;
        }
    }
}
