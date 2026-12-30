using Avalonia.Controls;
using Avalonia.Media;

namespace Toy3D.Editor.Theme;

internal static class Icons
{
    public static void Register(IResourceDictionary resources)
    {
        resources["Brand"] = new DrawingImage
        {
            Drawing = new DrawingGroup
            {
                Children =
                {
                    Face("#CFCAFF", "M0 7L13 0L26 7L13 14Z"),
                    Face("#9678FF", "M0 9L12 15.5V29L0 22.5Z"),
                    Face("#5F51E6", "M14 15.5L26 9V22.5L14 29Z"),
                    Face("#ACA4FF", "M14 15.5L26 9L14 29Z"),
                },
            },
        };

        resources["Glyph.Keyframe"] = StreamGeometry.Parse("M12 3L21 12L12 21L3 12Z M12 8V16 M8 12H16");
        resources["Glyph.PlayTimeline"] = StreamGeometry.Parse("M6 4L20 12L6 20Z");
        resources["Glyph.PauseTimeline"] = StreamGeometry.Parse("M8 5V19 M16 5V19");
        resources["Glyph.StopTimeline"] = StreamGeometry.Parse("M5 5H19V19H5Z");
        resources["Glyph.PreviousKey"] = StreamGeometry.Parse("M5 5V19 M19 5L10 12L19 19");
        resources["Glyph.NextKey"] = StreamGeometry.Parse("M19 5V19 M5 5L14 12L5 19");
        resources["Glyph.Hierarchy"] = StreamGeometry.Parse("M12 3L2 8L12 13L22 8Z M2 12L12 17L22 12 M2 16L12 21L22 16");
        resources["Glyph.Project"] = StreamGeometry.Parse("M2 7V5Q2 4 3 4H9L12 7H20Q22 7 22 9V18Q22 20 20 20H4Q2 20 2 18Z M2 10H22");
        resources["Glyph.Console"] = StreamGeometry.Parse("M4 4H20Q22 4 22 6V18Q22 20 20 20H4Q2 20 2 18V6Q2 4 4 4Z M6 9L9 12L6 15 M12 15H17");
        resources["Glyph.Scene"] = StreamGeometry.Parse("M12 2L21 7V17L12 22L3 17V7Z M3 7L12 12L21 7 M12 12V22");
        resources["Glyph.Inspector"] = StreamGeometry.Parse("M3 7H6M12 7H21M3 17H12M18 17H21 M12 7A3 3 0 1 1 6 7A3 3 0 1 1 12 7 M18 17A3 3 0 1 1 12 17A3 3 0 1 1 18 17");
        resources["Glyph.More"] = StreamGeometry.Parse("M5 11.6V12.4M12 11.6V12.4M19 11.6V12.4");
        resources["Glyph.Layout"] = StreamGeometry.Parse("M4 3.5H20Q21 3.5 21 5V19Q21 20.5 20 20.5H4Q3 20.5 3 19V5Q3 3.5 4 3.5Z M9 4V20M9 14H21");
        resources["Glyph.Expand"] = StreamGeometry.Parse("M8 4H4V8M16 4H20V8M4 16V20H8M20 16V20H16");
        resources["Glyph.Restore"] = StreamGeometry.Parse("M9 3H21V15H17 M3 8H16V21H3Z");
        resources["Glyph.ArrowLeft"] = StreamGeometry.Parse("M20 12H4L11 5M4 12L11 19");
        resources["Glyph.Right"] = StreamGeometry.Parse("M9 6L15 12L9 18");
        resources["Glyph.Down"] = StreamGeometry.Parse("M6 9L12 15L18 9");
        resources["Glyph.Search"] = StreamGeometry.Parse("M17 10.5A6.5 6.5 0 1 1 4 10.5A6.5 6.5 0 1 1 17 10.5M15 15L21 21");
        resources["Glyph.Close"] = StreamGeometry.Parse("M6 6L18 18M6 18L18 6");
        resources["Glyph.Triangle"] = StreamGeometry.Parse("M12 3L22 20H2Z M12 3L12 14M12 14L22 20M12 14L2 20");
        resources["Glyph.Eye"] = StreamGeometry.Parse("M1.5 12Q5 5 12 5Q19 5 22.5 12Q19 19 12 19Q5 19 1.5 12Z M15 12A3 3 0 1 1 9 12A3 3 0 1 1 15 12Z");
        resources["Glyph.EyeOff"] = StreamGeometry.Parse("M3 3L21 21 M10 5Q18 4 22 12Q21 14 19 16 M6 6Q3 8 1.5 12 Q6 21 16 18M9.5 10A3 3 0 0 0 14 14");
        resources["Glyph.Reset"] = StreamGeometry.Parse("M4 5V10H9M4 10A8 8 0 1 1 5 16");
        resources["Glyph.Vertex"] = StreamGeometry.Parse("M4 17L10.5 6M13.5 6L20 17M6 19H18M10 2H14V6H10Z M2 17H6V21H2Z M18 17H22V21H18Z");
        resources["Glyph.Fragment"] = StreamGeometry.Parse("M12 3L22 8L12 13L2 8Z M2 13L12 18L22 13 M2 17L12 22L22 17");
        resources["Glyph.Json"] = StreamGeometry.Parse("M9 3H8Q6 3 6 5V9Q6 12 3 12Q6 12 6 15V19Q6 21 8 21H9 M15 3H16Q18 3 18 5V9Q18 12 21 12Q18 12 18 15V19Q18 21 16 21H15");
        resources["Glyph.Code"] = StreamGeometry.Parse("M7 6L1 12L7 18 M17 6L23 12L17 18 M14 3L10 21");
        resources["Glyph.Gpu"] = StreamGeometry.Parse("M7 5H17Q19 5 19 7V17Q19 19 17 19H7Q5 19 5 17V7Q5 5 7 5Z M9 9H15V15H9Z M9 2V5M15 2V5M9 19V22M15 19V22M2 9H5M2 15H5M19 9H22M19 15H22");
        resources["Glyph.Renderer"] = StreamGeometry.Parse("M4 4H20Q22 4 22 6V16Q22 18 20 18H4Q2 18 2 16V6Q2 4 4 4Z M8 22H16 M12 18V22");
        resources["Glyph.Info"] = StreamGeometry.Parse("M22 12A10 10 0 1 1 2 12A10 10 0 1 1 22 12Z M12 16V11 M12 7.5V7.7");
        resources["Glyph.Ready"] = StreamGeometry.Parse("M22 12A10 10 0 1 1 2 12A10 10 0 1 1 22 12Z M7.5 12L11 15.5L17 9");
        resources["Glyph.Error"] = StreamGeometry.Parse("M22 12A10 10 0 1 1 2 12A10 10 0 1 1 22 12Z M12 7V13M12 16.5V16.7");
        resources["Glyph.Clear"] = StreamGeometry.Parse("M4 6H20M9 6V3H15V6 M6 6L7 21H17L18 6M10 10V17M14 10V17");
        resources["Glyph.Camera"] = StreamGeometry.Parse("M3 5H14Q16 5 16 7V17Q16 19 14 19H3Q2 19 2 18V6Q2 5 3 5Z M16 10L22 6V18L16 14");
        resources["Glyph.List"] = StreamGeometry.Parse("M3 6H5M9 6H21M3 12H5M9 12H21M3 18H5M9 18H21");
        resources["Glyph.Tiles"] = StreamGeometry.Parse("M3 3H10V10H3Z M14 3H21V10H14Z M3 14H10V21H3Z M14 14H21V21H14Z");
        resources["Glyph.Bolt"] = StreamGeometry.Parse("M14 2L4 14H11L10 22L20 10H13Z");
        resources["Glyph.Hash"] = StreamGeometry.Parse("M9 3L6 21M18 3L15 21M3 9H21M2 15H20");
        resources["Glyph.Grid"] = StreamGeometry.Parse("M3 3H21V21H3Z M3 9H21M3 15H21 M9 3V21M15 3V21");
        resources["Glyph.Select"] = StreamGeometry.Parse("M4 3L10 21L13 13L21 10Z");
        resources["Glyph.Move"] = StreamGeometry.Parse("M2 12H22M12 2V22 M5 9L2 12L5 15M19 9L22 12L19 15 M9 5L12 2L15 5 M9 19L12 22L15 19");
        resources["Glyph.Rotate"] = StreamGeometry.Parse("M4 4V10H10M4 10A8.5 8.5 0 1 1 5 17M14 12A2 2 0 1 1 10 12A2 2 0 1 1 14 12Z");
        resources["Glyph.Scale"] = StreamGeometry.Parse("M3 14V4H20V20H10M3 15H9V21H3Z M9 15L16 8 M12 8H16V12");
        resources["Glyph.Plus"] = StreamGeometry.Parse("M5 12H19M12 5V19");
        resources["Glyph.Minus"] = StreamGeometry.Parse("M5 12H19");
        resources["Glyph.Step"] = StreamGeometry.Parse("M4 5L15 12L4 19Z M19 5V19");
    }

    private static GeometryDrawing Face(string color, string path) => new()
    {
        Brush = Brush.Parse(color), Geometry = StreamGeometry.Parse(path),
    };
}
