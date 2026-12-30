using System.Numerics;
using SkiaSharp;
using Toy3D.Core;

#if DEBUG
[assembly: System.Reflection.Metadata.MetadataUpdateHandler(typeof(Toy3D.UI.UiCanvas))]
#endif

namespace Toy3D.UI;

public readonly record struct Box(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;
    public float Bottom => Y + Height;
    public Vector2 Center => new(X + Width / 2, Y + Height / 2);
    public Box Inset(float x, float y) => new(X + x, Y + y, Width - 2 * x, Height - 2 * y);
    public Box Left(float width) => this with { Width = width };
    public Box End(float width) => this with { X = Right - width, Width = width };
    public bool Contains(Vector2 p) => p.X >= X && p.Y >= Y && p.X < Right && p.Y < Bottom;
    internal SKRect Rect => SKRect.Create(X, Y, Width, Height);
    internal Box Intersect(Box b)
    {
        float x = Math.Max(X, b.X), y = Math.Max(Y, b.Y);
        return new(x, y, Math.Min(Right, b.Right) - x, Math.Min(Bottom, b.Bottom) - y);
    }
}

public struct StackLayout(Box area, float gap = 0, bool horizontal = false)
{
    private float _offset;
    public Box Next(float length)
    {
        var box = horizontal ? new Box(area.X + _offset, area.Y, length, area.Height)
            : new Box(area.X, area.Y + _offset, area.Width, length);
        _offset += length + gap;
        return box;
    }
}

public sealed record UiTheme
{
    public SKColor Panel { get; init; } = new(15, 23, 32, 246);
    public SKColor Field { get; init; } = new(35, 46, 58);
    public SKColor Hover { get; init; } = new(48, 65, 79);
    public SKColor Edge { get; init; } = new(113, 142, 164, 70);
    public SKColor Text { get; init; } = new(233, 240, 246);
    public SKColor Muted { get; init; } = new(158, 176, 193);
    public SKColor Accent { get; init; } = new(91, 221, 193);
    public SKColor Ink { get; init; } = new(10, 33, 34);
}

public enum Face { Normal, Strong, Mono }

/// <summary>Immediate layout, retained input and cached pixels. Invalidate when an external model changes.</summary>
public sealed partial class UiCanvas : IDisposable
{
    private readonly SKTypeface[] _faces;
    private readonly SKFont[] _fonts;
    private readonly SKPaint _paint = new() { IsAntialias = true, StrokeCap = SKStrokeCap.Round };
    private SKCanvas _canvas = null!;
    private Box _clip;
    private byte[] _pixels = [];
    private CanvasBitmap? _bitmap;
    private float _scale;
    private bool _dirty = true, _disposed;
#if DEBUG
    private static int _generation;
    private int _painted;
    public static void ClearCache(Type[]? updatedTypes) => Interlocked.Increment(ref _generation);
#endif

    public UiTheme Theme { get; }
    public Vector2 Size { get; private set; }
    public Box Bounds => new(0, 0, Size.X, Size.Y);
    public bool Dirty => _dirty;

    public UiCanvas(UiTheme? theme = null)
    {
        Theme = theme ?? new();
        bool win = OperatingSystem.IsWindows();
        _faces = [SKTypeface.FromFamilyName(win ? "Segoe UI" : "sans-serif"),
            SKTypeface.FromFamilyName(win ? "Segoe UI Semibold" : "sans-serif", win ? SKFontStyle.Normal : SKFontStyle.Bold),
            SKTypeface.FromFamilyName(win ? "Consolas" : "monospace")];
        _fonts = _faces.Select(f => new SKFont(f) { Edging = SKFontEdging.Antialias, Subpixel = true }).ToArray();
    }

    public void Invalidate() => _dirty = true;

    public unsafe CanvasBitmap Render(Vector2 size, float scale, Action<UiCanvas> draw)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
#if DEBUG
        int generation = Volatile.Read(ref _generation);
        if (_painted != generation) { _painted = generation; Invalidate(); }
#endif
        if (!_dirty && Size == size && scale == _scale && _bitmap != null) return _bitmap;
        float w = MathF.Ceiling(size.X * scale), h = MathF.Ceiling(size.Y * scale);
        if (!(scale > 0 && w is >= 1 and <= 8192 && h is >= 1 and <= 8192))
            throw new ArgumentOutOfRangeException(nameof(size));
        Size = size;
        _scale = scale;
        _clip = Bounds;
        _hits.Clear();
        _areas.Clear();
        _popup = null;
        _dirty = false;
        var info = new SKImageInfo((int)w, (int)h, SKColorType.Rgba8888, SKAlphaType.Premul);
        if (_pixels.Length != info.BytesSize) _pixels = GC.AllocateUninitializedArray<byte>(info.BytesSize);
        fixed (byte* data = _pixels)
        {
            using var surface = SKSurface.Create(info, (nint)data, info.RowBytes)
                ?? throw new InvalidOperationException("Cannot create canvas.");
            _canvas = surface.Canvas;
            _canvas.Clear(SKColors.Transparent);
            _canvas.Scale(scale);
            try
            {
                draw(this);
                _popup?.Invoke();
                _canvas.Flush();
            }
            catch { Invalidate(); throw; }
            finally { _canvas = null!; _inPopup = false; _scroll = null; }
        }
        if (_focus != null && Find(_focus) == null) Blur(false);
        if (_capture != null && Find(_capture) == null) _capture = null;
        if (_menu != null && _popup == null) _menu = null;
        return _bitmap = new(info.Width, info.Height, _pixels);
    }

    private SKPaint Paint(SKColor color, float stroke = 0)
    {
        _paint.Color = color;
        _paint.Style = stroke == 0 ? SKPaintStyle.Fill : SKPaintStyle.Stroke;
        _paint.StrokeWidth = stroke;
        return _paint;
    }

    public void Panel(Box box, SKColor color, float radius = 6, float stroke = 0) =>
        _canvas.DrawRoundRect(box.Rect, radius, radius, Paint(color, stroke));
    public void Circle(float x, float y, float radius, SKColor color, float stroke = 0) =>
        _canvas.DrawCircle(x, y, radius, Paint(color, stroke));
    public void Line(float x, float y, float x2, float y2, SKColor color, float stroke = 1) =>
        _canvas.DrawLine(x, y, x2, y2, Paint(color, stroke));
    public void Image(Box box, SKImage image) =>
        _canvas.DrawImage(image, box.Rect, new SKSamplingOptions(SKFilterMode.Linear));

    private SKFont Font(float size, Face face)
    {
        var font = _fonts[(int)face];
        font.Size = size;
        return font;
    }

    public float Measure(string text, float size = 13, Face face = Face.Normal) =>
        Font(size, face).MeasureText(text);

    public void Label(Box box, string text, float size = 13, SKColor? color = null, Face face = Face.Normal,
        SKTextAlign align = SKTextAlign.Left)
    {
        if (text.Length == 0 || box.Bottom < _clip.Y || box.Y >= _clip.Bottom) return;
        var font = Font(size, face);
        var m = font.Metrics;
        float x = align == SKTextAlign.Left ? box.X : align == SKTextAlign.Center ? box.Center.X : box.Right;
        _canvas.Save();
        _canvas.ClipRect(box.Rect);
        _canvas.DrawText(text, x, box.Center.Y - (m.Ascent + m.Descent) / 2, align, font, Paint(color ?? Theme.Text));
        _canvas.Restore();
    }

    public void Clip(Box box, Action draw)
    {
        var previous = _clip;
        _clip = _clip.Intersect(box);
        _canvas.Save();
        _canvas.ClipRect(box.Rect);
        try { draw(); }
        finally { _canvas.Restore(); _clip = previous; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var font in _fonts) font.Dispose();
        foreach (var face in _faces) face.Dispose();
        _paint.Dispose();
        _pixels = [];
        _bitmap = null;
        _hits.Clear();
    }
}
