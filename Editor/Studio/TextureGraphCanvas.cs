using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Toy3D.Assets.Build;
using static Toy3D.Editor.Theme.Palette;

namespace Toy3D.Editor.Studio;

internal sealed class TextureGraphCanvas(TextureGraphWindow editor) : Control
{
    private const int Card = 159;
    private static readonly IBrush Cool = Brush.Parse("#81C8FF");
    private static readonly IBrush Backdrop = Brush.Parse("#101117");
    private static readonly Pen Grid = new(Brush.Parse("#20232D"));
    private static readonly Pen Socket = new(Inset, 2);
    private static readonly string[] Ports = ["A", "B", "Mask"];
    private double _scale = 1;
    private Vector _offset, _before;
    private MapNode? _moving, _wire;
    private bool _panning;
    private Point _start, _cursor;
    private Vector _delta;

    internal Point Screen(Point world) => new(world.X * _scale + _offset.X, world.Y * _scale + _offset.Y);
    private Point World(Point p) => new((p.X - _offset.X) / _scale, (p.Y - _offset.Y) / _scale);
    public Point Center => World(new Rect(Bounds.Size).Center);
    private Point Origin(MapNode n) => new Point(n.X, n.Y) + (n == _moving ? _delta : default);
    private Point Out(MapNode n) => Origin(n) + new Vector(Card, 46);
    private Point In(MapNode n, int i) => Origin(n) + new Vector(0, 46 + 24 * i);
    private static int CardHeight(MapNode n) => n.Ports == 0 ? 104 : 41 + n.Ports * 24;
    private static IBrush AccentFor(MapNode n) => n.Operation switch
    {
        MapOperation.Color or MapOperation.Image => Cool,
        MapOperation.Add or MapOperation.Multiply or MapOperation.Invert or MapOperation.Blend => Highlight,
        _ => Amber,
    };

    public void Fit()
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var nodes = editor.Graph.Nodes;
        double x = nodes.Min(n => n.X), y = nodes.Min(n => n.Y);
        double w = nodes.Max(n => n.X + Card) - x + 70, h = nodes.Max(n => n.Y + CardHeight(n)) - y + 76;
        _scale = Math.Clamp(Math.Min(Bounds.Width / w, Bounds.Height / h), 0.25, 1.25);
        _offset = new((Bounds.Width - w * _scale) / 2 + (35 - x) * _scale,
            (Bounds.Height - h * _scale) / 2 + (38 - y) * _scale);
        InvalidateVisual();
    }

    public override void Render(DrawingContext c)
    {
        var rect = new Rect(Bounds.Size);
        c.FillRectangle(Backdrop, rect);
        using var clip = c.PushClip(rect);
        double step = 22 * _scale;
        for (double x = _offset.X % step; x < rect.Width; x += step) c.DrawLine(Grid, new(x, 0), new(x, rect.Height));
        for (double y = _offset.Y % step; y < rect.Height; y += step) c.DrawLine(Grid, new(0, y), new(rect.Width, y));
        using var transform = c.PushTransform(Matrix.CreateScale(_scale, _scale) * Matrix.CreateTranslation(_offset));
        var graph = editor.Graph;
        var index = graph.Nodes.ToDictionary(n => n.Id);
        foreach (var node in graph.Nodes)
            for (int p = 0; p < node.Ports; p++)
                if (index.TryGetValue(node.Input(p), out var source))
                    Link(Out(source), In(node, p), AccentFor(source));
        foreach (var node in graph.Nodes)
            if (node.Id != editor.Selected) Draw(node);
        Draw(index[editor.Selected]);
        if (_wire != null) Link(Out(_wire), World(_cursor), Green);

        void Link(Point a, Point b, IBrush color)
        {
            var path = new StreamGeometry();
            var shift = new Vector(Math.Max(38, Math.Abs(a.X - b.X) * 0.43), 0);
            using (var line = path.Open())
            {
                line.BeginFigure(a, false);
                line.CubicBezierTo(a + shift, b - shift, b);
                line.EndFigure(false);
            }
            c.DrawGeometry(null, new Pen(color, 1.8), path);
        }
        void Label(string value, Point at, IBrush color, double size = 11, bool code = false)
        {
            var text = new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(code ? CodeFont : EditorFont), size, color);
            c.DrawText(text, at);
        }
        void Draw(MapNode node)
        {
            var from = Origin(node);
            using var local = c.PushTransform(Matrix.CreateTranslation(from.X, from.Y));
            int h = CardHeight(node);
            bool output = graph.Output == node.Id, selected = editor.Selected == node.Id;
            var color = AccentFor(node);
            c.DrawRectangle(Frame, null, new(2, 4, Card, h), 8, 8);
            c.DrawRectangle(Surface, new Pen(selected ? Highlight : output ? Green : Edge, selected ? 1.8 : 1),
                new(0, 0, Card, h), 8, 8);
            c.DrawRectangle(selected ? Selected : Raised, null, new(2, 2, Card - 4, 27), 6, 6);
            c.DrawEllipse(color, null, new(14, 15), 3, 3);
            Label(node.Operation.ToString(), new(25, 7), Text, 12);
            Label($"#{node.Id:00}", new(125, 8), Muted, 10, true);
            if (output) Label("MAP OUTPUT", new(2, -19), Green, 10, true);
            Label("RGBA", new(116, 39), color, 10, true);
            c.DrawEllipse(color, Socket, new(Card, 46), 5, 5);
            for (int i = 0; i < node.Ports; i++)
            {
                int y = 46 + 24 * i;
                var tint = index.TryGetValue(node.Input(i), out var other) ? AccentFor(other) : Muted;
                c.DrawEllipse(tint, Socket, new(0, y), 5, 5);
                Label(Ports[i], new(13, y - 7), Secondary);
                if (other != null) Label($"#{other.Id:00}", new(62, y - 6), tint, 10, true);
            }
            if (node.Ports != 0) return;
            if (node.Operation == MapOperation.Color)
            {
                Label(node.Color.ToUpperInvariant(), new(12, 38), Secondary, 11, true);
                c.DrawRectangle(Brush.Parse(node.Color), null, new(12, 61, Card - 24, 30), 4, 4);
            }
            else if (node.Operation == MapOperation.Image)
            {
                Label("Bitmap", new(12, 38), Muted);
                string path = Path.GetFileName(node.Image);
                Label(path == "" ? "No source" : path.Length > 16 ? path[..14] + "…" : path, new(12, 69), Text);
            }
            else
            {
                Label("Frequency", new(12, 39), Muted);
                Label($"{node.Scale:0.##}×", new(12, 64), Text, 16, true);
                if (node.Operation == MapOperation.Noise) Label("SEED " + node.Seed, new(83, 69), Muted, 9, true);
                else if (node.Operation != MapOperation.Rings) Label($"{node.Angle:0.#}°", new(99, 68), Secondary, 11, true);
            }
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        Focus();
        _cursor = _start = e.GetPosition(this);
        var p = World(_cursor);
        var hit = editor.Graph.Nodes.LastOrDefault(n => new Rect(Origin(n), new Size(Card, CardHeight(n))).Inflate(8).Contains(p));
        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsRightButtonPressed && hit != null)
        {
            for (int i = 0; i < hit.Ports; i++)
                if (((Vector)(In(hit, i) - p)).Length < 12) editor.Replace(hit.Connect(i, 0));
            return;
        }
        if (hit == null || props.IsMiddleButtonPressed) { _panning = true; _before = _offset; }
        else if (((Vector)(Out(hit) - p)).Length < 12) _wire = hit;
        else { _moving = hit; editor.SelectNode(hit.Id); }
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        _cursor = e.GetPosition(this);
        if (_panning) _offset = _before + (_cursor - _start);
        else if (_moving != null) _delta = (_cursor - _start) / _scale;
        else if (_wire == null) return;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        var p = World(e.GetPosition(this));
        if (_moving is { } n && _delta.Length > 1)
            editor.Replace(n with { X = (float)(n.X + _delta.X), Y = (float)(n.Y + _delta.Y) });
        if (_wire != null)
        {
            foreach (var target in editor.Graph.Nodes)
            for (int i = 0; i < target.Ports; ++i)
            {
                if (((Vector)(In(target, i) - p)).Length >= 12) continue;
                editor.Replace(target.Connect(i, _wire.Id));
                e.Pointer.Capture(null);
                return;
            }
        }
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _moving = _wire = null;
        _delta = default;
        _panning = false;
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        var mouse = e.GetPosition(this);
        var world = World(mouse);
        _scale = Math.Clamp(_scale * Math.Pow(1.14, e.Delta.Y), 0.25, 2.5);
        _offset += mouse - Screen(world);
        InvalidateVisual();
        e.Handled = true;
    }
}
