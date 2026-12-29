using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Toy3D.Editor.Theme;

internal static class Palette
{
    public static readonly IBrush Frame = Brush.Parse("#101216");
    public static readonly IBrush Surface = Brush.Parse("#1C1F25");
    public static readonly IBrush Header = Brush.Parse("#23262D");
    public static readonly IBrush Raised = Brush.Parse("#282C34");
    public static readonly IBrush Inset = Brush.Parse("#15181E");
    public static readonly IBrush Text = Brush.Parse("#E5E9F1");
    public static readonly IBrush Secondary = Brush.Parse("#ABB3C2");
    public static readonly IBrush Muted = Brush.Parse("#8D97A9");
    public static readonly IBrush Rule = Brush.Parse("#323741");
    public static readonly IBrush Edge = Brush.Parse("#3A414D");
    public static readonly IBrush Hover = Brush.Parse("#313741");
    public static readonly IBrush Selected = Brush.Parse("#253C5C");
    public static readonly IBrush Highlight = Brush.Parse("#86B8FF");
    public static readonly IBrush Accent = Brush.Parse("#3976DF");
    public static readonly IBrush Green = Brush.Parse("#6ED6AF");
    public static readonly IBrush Purple = Brush.Parse("#B39CFF");
    public static readonly IBrush Amber = Brush.Parse("#EEC080");
    public static readonly IBrush Red = Brush.Parse("#FF8A94");
    public static readonly FontFamily EditorFont = new("Segoe UI, avares://Avalonia.Fonts.Inter/Assets#Inter");
    public static readonly FontFamily CodeFont = new("Consolas,monospace");
    public const double ToolButtonSize = 22;
    public const double FieldHeight = 23;
    public const double PanelHeaderHeight = 27;

    // Keep named resources available to floating docks and C# extensions.
    public static void Register(IResourceDictionary resources)
    {
        resources[nameof(Frame)] = Frame;
        resources[nameof(Surface)] = Surface;
        resources[nameof(Header)] = Header;
        resources[nameof(Raised)] = Raised;
        resources[nameof(Inset)] = Inset;
        resources[nameof(Text)] = Text;
        resources[nameof(Secondary)] = Secondary;
        resources[nameof(Muted)] = Muted;
        resources[nameof(Rule)] = Rule;
        resources[nameof(Edge)] = Edge;
        resources[nameof(Hover)] = Hover;
        resources[nameof(Selected)] = Selected;
        resources[nameof(Highlight)] = Highlight;
        resources[nameof(Accent)] = Accent;
        resources[nameof(Green)] = Green;
        resources[nameof(Purple)] = Purple;
        resources[nameof(Amber)] = Amber;
        resources[nameof(Red)] = Red;
        resources[nameof(EditorFont)] = EditorFont;
        resources[nameof(ToolButtonSize)] = ToolButtonSize;
        resources[nameof(FieldHeight)] = FieldHeight;
        resources[nameof(PanelHeaderHeight)] = PanelHeaderHeight;

        resources["DockSurfacePanelBrush"] = Surface;
        resources["DockSurfaceHeaderBrush"] = Header;
        resources["DockSurfaceHeaderActiveBrush"] = Brush.Parse("#242932");
        resources["DockDocumentTabStripBackgroundBrush"] = Header;
        resources["DockSeparatorBrush"] = Rule;
        resources["DockDocumentContentBorderBrush"] = Frame;
        resources["DockDocumentTabSelectedForegroundBrush"] = Text;
        resources["DockBorderSubtleBrush"] = Frame;
        resources["DockBorderStrongBrush"] = Frame;
        resources["DockSplitterIdleBrush"] = Frame;
        resources["DockSplitterHoverBrush"] = Brush.Parse("#41699E");
        resources["DockTabActiveBackgroundBrush"] = Brush.Parse("#282E38");
        resources["DockTabActiveIndicatorBrush"] = Rule;
        resources["DockTabActiveForegroundBrush"] = Text;
        resources["DockChromeButtonForegroundBrush"] = Secondary;
        resources["DockDocumentContentBorderThickness"] = new Thickness(0);
        resources["DockDocumentTabItemPadding"] = new Thickness(10, 0);
        resources["DockDocumentTabItemMinHeight"] = 26d;
        resources["DockDocumentTabStripSeparatorSize"] = 1d;
    }
}
