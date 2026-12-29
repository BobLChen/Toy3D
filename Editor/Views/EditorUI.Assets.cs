using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using static Toy3D.Editor.Theme.Palette;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;
using Path = Avalonia.Controls.Shapes.Path;

namespace Toy3D.Editor.Views;

// Scalable file-type illustrations shared by the browser and inspector.
internal static partial class EditorUI
{
    public static Border AssetThumbnail(string kind, double height, double width = double.NaN)
    {
        var art = new Canvas { Width = 64, Height = 64 };
        var light = kind switch
        {
            "Vertex" => "#284A49",
            "Fragment" => "#473257",
            "Json" => "#4A372C",
            _ => "#403760",
        };
        switch (kind)
        {
            case "Triangle": Triangle(art); break;
            case "Vertex": Vertex(art); break;
            case "Fragment": Fragment(art); break;
            case "Json": Json(art); break;
            default: Shader(art); break;
        }
        return new Border
        {
            Height = height, Width = width, CornerRadius = new CornerRadius(6),
            Background = Radial(0.5, 0.55, 0.7, (light, 0), ("#1D1F29", 1)),
            Child = new Viewbox
            {
                Height = height * 0.86, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, Child = art,
            },
        };
    }

    private static void Shader(Canvas art)
    {
        var orb = Radial(0.27, 0.18, 0.87, ("#F9FAFF", 0), ("#D7CCFF", 0.13), ("#AE8BFF", 0.29),
            ("#8862F0", 0.46), ("#452891", 0.70), ("#282052", 0.84), ("#5170BD", 0.94), ("#ABEDFF", 1));
        art.Children.Add(new Ellipse
        {
            Width = 51, Height = 51, [Canvas.LeftProperty] = 6.5, [Canvas.TopProperty] = 6.5,
            Fill = orb, Stroke = Gradient("#EDEAFF", "#7260D0", "#ADF0FF"), StrokeThickness = 0.8,
        });
        Shape(art, "M8 25C16 5 34 4 46 12C36 11 29 18 26 22C21 29 13 34 8 32Z",
            Gradient("#BFFFFFFF", "#0CE4DDFF", "#18FFFFFF"));
        Shape(art, "M9 37C16 58 42 55 56 37C50 62 15 65 9 37Z", Gradient("#67EF8BFF", "#B0809AFF", "#D196ECFF"));
        Shape(art, "M9 26C13 15 20 10 32 8C22 12 19 17 16 21Z", Gradient("#FFFFFFFF", "#80F2FCFF", "#14F4EDFF"));
    }

    private static void Triangle(Canvas art)
    {
        const string mesh = "M32 7L60 55H4Z";
        Shape(art, mesh, Gradient("#F57FA4", "#A7BCE0", "#68E2BD"));
        Shape(art, mesh, new LinearGradientBrush
        {
            StartPoint = RelativePoint.TopLeft, EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new(Color.Parse("#73B7FF"), 0), new(Color.Parse("#0073B7FF"), 1) },
        });
    }

    private static void Vertex(Canvas art)
    {
        Shape(art, "M32 8L59 54H5Z", Gradient("#625BDBF2", "#1832E8CE", "#4544DBAA"));
        Shape(art, "M32 8L59 54H5Z M18.5 31H45.5L32 54Z M25 20L45 54M39 20L19 54M12 42H52",
            null, Green, 1.5);
        foreach (var point in new Point[] { new(32, 8), new(59, 54), new(5, 54), new(18.5, 31), new(45.5, 31), new(32, 54) })
            art.Children.Add(new Ellipse
            {
                [Canvas.LeftProperty] = point.X - 3, [Canvas.TopProperty] = point.Y - 3,
                Width = 6, Height = 6, Fill = Brush.Parse("#C0FFEB"), Stroke = Brush.Parse("#247E75"), StrokeThickness = 1,
            });
    }

    private static void Fragment(Canvas art)
    {
        Shape(art, "M4 41L32 27L60 41L32 56Z", Gradient("#7551C3", "#6B44A0", "#9C61E0"), Purple);
        Shape(art, "M4 31L32 17L60 31L32 46Z", Gradient("#9E69DD", "#9553D0", "#E584DE"), Purple);
        Shape(art, "M4 21L32 7L60 21L32 36Z", Gradient("#E3C6FF", "#C88BFF", "#FAACE4"), Brush.Parse("#E8CAFF"));
        Shape(art, "M18 14L46 28.5M46 14L18 28.5", null, Brush.Parse("#BA764496"), 1.3);
    }

    private static void Json(Canvas art)
    {
        Shape(art, "M14 10Q14 6 18 6H38L51 19V54Q51 58 47 58H18Q14 58 14 54Z",
            Gradient("#FFDB9D", "#ECAB68", "#BE6D3D"));
        Shape(art, "M38 6V16Q38 19 41 19H51Z", Brush.Parse("#FFF0D1"));
        Shape(art, "M28 24Q24 24 24 28V31Q24 35 20 35Q24 35 24 39V42Q24 46 28 46 " +
            "M37 24Q41 24 41 28V31Q41 35 45 35Q41 35 41 39V42Q41 46 37 46", null, Brush.Parse("#623625"), 2.5);
    }

    private static void Shape(Canvas art, string data, IBrush? fill, IBrush? stroke = null, double thickness = 1) =>
        art.Children.Add(new Path
        {
            Data = Geometry.Parse(data), Fill = fill, Stroke = stroke, StrokeThickness = thickness,
            StrokeJoin = PenLineJoin.Round, StrokeLineCap = PenLineCap.Round,
        });

    private static LinearGradientBrush Gradient(string start, string middle, string end) => new()
    {
        StartPoint = RelativePoint.TopLeft, EndPoint = RelativePoint.BottomRight,
        GradientStops = { new(Color.Parse(start), 0), new(Color.Parse(middle), 0.5), new(Color.Parse(end), 1) },
    };

    private static RadialGradientBrush Radial(double x, double y, double radius, params (string Color, double At)[] stops)
    {
        var brush = new RadialGradientBrush
        {
            Center = new RelativePoint(x, y, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(x, y, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(radius, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(radius, RelativeUnit.Relative),
        };
        foreach (var stop in stops) brush.GradientStops.Add(new(Color.Parse(stop.Color), stop.At));
        return brush;
    }
}
