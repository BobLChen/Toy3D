using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Toy3D.Editor.Viewport;

// One world unit spans half the shorter viewport side, as in the runtime projection.
public sealed class SceneGrid : Control
{
    public static readonly StyledProperty<int> ZoomProperty =
        AvaloniaProperty.Register<SceneGrid, int>(nameof(Zoom), 100);

    static SceneGrid() => AffectsRender<SceneGrid>(ZoomProperty);

    public int Zoom
    {
        get => GetValue(ZoomProperty);
        set => SetValue(ZoomProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var (width, height) = Bounds.Size;
        double step = Math.Min(width, height) * Zoom / 800.0;
        if (step <= 0) return;
        while (step < 20) step *= 2;
        while (step > 48) step /= 2;

        double dpi = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        double Snap(double value) => (Math.Floor(value * dpi) + 0.5) / dpi;
        var minor = new Pen(Brush.Parse("#1195ABC7"), 1 / dpi);
        var major = new Pen(Brush.Parse("#2195ABC7"), 1 / dpi);
        var xAxis = new Pen(Brush.Parse("#5CE58B96"), 1 / dpi);
        var yAxis = new Pen(Brush.Parse("#5058D4AD"), 1 / dpi);

        int columns = (int)(width / (step * 2));
        for (int i = -columns; i <= columns; i++)
        {
            var x = Snap(width / 2 + i * step);
            context.DrawLine(i == 0 ? yAxis : i % 4 == 0 ? major : minor, new(x, 0), new(x, height));
        }
        int rows = (int)(height / (step * 2));
        for (int i = -rows; i <= rows; i++)
        {
            var y = Snap(height / 2 + i * step);
            context.DrawLine(i == 0 ? xAxis : i % 4 == 0 ? major : minor, new(0, y), new(width, y));
        }
    }
}
