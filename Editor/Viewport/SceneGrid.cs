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
        while (step < 16) step *= 2;
        while (step > 32) step /= 2;

        double dpi = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        double Snap(double value) => (Math.Floor(value * dpi) + 0.5) / dpi;
        // One dotted stroke per column keeps the retained drawing small on wide viewports.
        const double dot = 1.3;
        var point = Brush.Parse("#4C9399B9");
        var minor = new Pen(point, dot, new DashStyle([1, step / dot - 1], 0));
        var major = new Pen(Brush.Parse("#2199A3C8"), 1 / dpi);
        var xAxis = new Pen(Brush.Parse("#68E58B96"), 1 / dpi);
        var yAxis = new Pen(Brush.Parse("#5658D4AD"), 1 / dpi);

        int rows = (int)(height / (step * 2));
        int columns = (int)(width / (step * 2));
        for (int i = -columns; i <= columns; i++)
        {
            var x = Snap(width / 2 + i * step);
            context.DrawLine(minor, new(x, height / 2 - rows * step - dot / 2), new(x, height));
            if (i % 4 != 0) continue;
            context.DrawLine(i == 0 ? yAxis : major, new(x, 0), new(x, height));
            for (int j = -(rows / 4); j <= rows / 4; j++)
            {
                var y = Snap(height / 2 + j * step * 4);
                context.DrawEllipse(point, null, new Point(x, y), 1.2, 1.2);
            }
        }
        for (int i = -rows; i <= rows; i++)
        {
            if (i % 4 != 0) continue;
            var y = Snap(height / 2 + i * step);
            context.DrawLine(i == 0 ? xAxis : major, new(0, y), new(width, y));
        }
    }
}
