using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace Toy3D.Editor.Views;

// All toolbar and panel icons use the same 24-unit grid, stroke and corner radius.
public sealed class Glyph : TemplatedControl
{
    public static readonly StyledProperty<string> KindProperty =
        AvaloniaProperty.Register<Glyph, string>(nameof(Kind), string.Empty);

    static Glyph() => AffectsRender<Glyph>(KindProperty, ForegroundProperty);

    public string Kind
    {
        get => GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var icon = Kind?.StartsWith("EditorTool.", StringComparison.Ordinal) == true ? "Code" : Kind;
        if (!this.TryFindResource("Glyph." + icon, out var resource) || resource is not Geometry geometry) return;
        double size = Math.Min(Bounds.Width, Bounds.Height);
        var transform = Matrix.CreateScale(size / 24, size / 24) *
                        Matrix.CreateTranslation((Bounds.Width - size) / 2, (Bounds.Height - size) / 2);
        using var scale = context.PushTransform(transform);
        var pen = new Pen(Foreground, 1.8, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        context.DrawGeometry(null, pen, geometry);
    }
}
