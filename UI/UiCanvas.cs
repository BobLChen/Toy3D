using System.Numerics;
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

public readonly record struct UiColor(byte R, byte G, byte B, byte A = 255)
{
    internal uint Packed => (uint)R | ((uint)G << 8) | ((uint)B << 16) | ((uint)A << 24);
    public UiColor WithAlpha(byte alpha) => this with { A = alpha };
}

public enum TextAlign { Left, Center, Right }

public sealed record UiTheme
{
    public UiColor Panel { get; init; } = new(15, 23, 32, 246);
    public UiColor Field { get; init; } = new(35, 46, 58);
    public UiColor Hover { get; init; } = new(48, 65, 79);
    public UiColor Edge { get; init; } = new(113, 142, 164, 70);
    public UiColor Text { get; init; } = new(233, 240, 246);
    public UiColor Muted { get; init; } = new(158, 176, 193);
    public UiColor Accent { get; init; } = new(91, 221, 193);
    public UiColor Ink { get; init; } = new(10, 33, 34);
}

public enum Face { Normal, Strong, Mono }

/// <summary>Immediate layout, retained input and cached indexed geometry. Invalidate when an external model changes.</summary>
public sealed partial class UiCanvas : IDisposable
{
    private FontAtlas? _atlas;
    private FontAtlas Fonts => _atlas ?? throw new ObjectDisposedException(nameof(UiCanvas));
    private Box _clip;
    private CanvasMesh? _mesh;
    private float _scale;
    private bool _dirty = true, _disposed, _drawing;
#if DEBUG
    private static int _generation;
    private int _painted;
    public static void ClearCache(Type[]? updatedTypes) => Interlocked.Increment(ref _generation);
#endif

    public UiTheme Theme { get; }
    public Vector2 Size { get; private set; }
    public Box Bounds => new(0, 0, Size.X, Size.Y);
    public bool Dirty => _dirty;

    public UiCanvas(UiTheme? theme = null, FontAtlas? fonts = null)
    {
        Theme = theme ?? new();
        _atlas = fonts ?? new();
    }

    public void Invalidate() => _dirty = true;

    public CanvasMesh Render(Vector2 size, float scale, Action<UiCanvas> draw)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(draw);
#if DEBUG
        int generation = Volatile.Read(ref _generation);
        if (_painted != generation) { _painted = generation; Invalidate(); }
#endif
        if (_drawing) throw new InvalidOperationException("Cannot draw a canvas recursively.");
        if (!_dirty && Size == size && scale == _scale && _mesh != null) return _mesh;
        float w = MathF.Ceiling(size.X * scale), h = MathF.Ceiling(size.Y * scale);
        if (!(scale > 0 && w is >= 1 and <= 8192 && h is >= 1 and <= 8192))
            throw new ArgumentOutOfRangeException(nameof(size));
        Size = size;
        _scale = scale;
        _clip = Bounds;
        ClearHits();
        _areas.Clear();
        _popup = null;
        _dirty = false;
        _mesh?.Expire();
        _mesh = null;
        BeginMesh();
        _drawing = true;
        try
        {
            draw(this);
            _popup?.Invoke();
            FinishBatch();
            if (_focus != null)
            {
                if (Find(_focus) is not { } focused || (focused.Text == null) != (_editing == null)) Blur(false);
                else _editing = focused.Text;
            }
            if (_capture != null && Find(_capture) == null) _capture = null;
            if (_menu != null && _popup == null) CloseMenu();
            return _mesh = new((int)w, (int)h, _vertices, _indices, _styles, _batches);
        }
        catch
        {
            // An incomplete draw cannot serve as an input target.
            ResetInput();
            BeginMesh();
            throw;
        }
        finally { _drawing = false; _inPopup = false; _scroll = null; _popup = null; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (_drawing) throw new InvalidOperationException("Cannot dispose a canvas during drawing.");
        _disposed = true;
        _mesh?.Expire();
        _mesh = null;
        _atlas = null;
        _vertices.Clear();
        _indices.Clear();
        _styles.Clear();
        _vertices.TrimExcess();
        _indices.TrimExcess();
        _styles.TrimExcess();
        ResetInput();
        _hits.TrimExcess();
        _hitBlocks.TrimExcess();
        _hitIds = null;
        _areas.TrimExcess();
        _stops.TrimExcess();
        _texture = _batchMask = null;
        _batches.Clear();
    }
}
