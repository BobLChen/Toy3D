using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Toy3D.Editor.Theme;

internal static class Palette
{
    public static readonly IBrush Frame = Brush.Parse("#0D0E12");
    public static readonly IBrush Surface = Brush.Parse("#191A20");
    public static readonly IBrush Header = Brush.Parse("#1D1E25");
    public static readonly IBrush Raised = Brush.Parse("#252731");
    public static readonly IBrush Inset = Brush.Parse("#121319");
    public static readonly IBrush Text = Brush.Parse("#F0F1F8");
    public static readonly IBrush Secondary = Brush.Parse("#BAC0D0");
    public static readonly IBrush Muted = Brush.Parse("#9298AC");
    public static readonly IBrush Rule = Brush.Parse("#2C2E39");
    public static readonly IBrush Edge = Brush.Parse("#393B49");
    public static readonly IBrush Hover = Brush.Parse("#30323F");
    public static readonly IBrush Selected = Brush.Parse("#373456");
    public static readonly IBrush Highlight = Brush.Parse("#B6A8FF");
    public static readonly IBrush Accent = Brush.Parse("#8F79FF");
    public static readonly IBrush Green = Brush.Parse("#61DFBE");
    public static readonly IBrush Purple = Brush.Parse("#C38AFB");
    public static readonly IBrush Amber = Brush.Parse("#F0BA74");
    public static readonly IBrush Red = Brush.Parse("#FF8197");
    public static readonly FontFamily EditorFont = new("avares://Avalonia.Fonts.Inter/Assets#Inter, Segoe UI");
    public static readonly FontFamily CodeFont = new("Cascadia Mono, Consolas, monospace");
    public static readonly FontFamily SourceFont = new("Consolas, monospace");
    public const double ToolButtonSize = 26;
    public const double FieldHeight = 28;
    public const double PanelHeaderHeight = 36;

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
        resources[nameof(CodeFont)] = CodeFont;
        resources[nameof(SourceFont)] = SourceFont;
        resources[nameof(ToolButtonSize)] = ToolButtonSize;
        resources[nameof(FieldHeight)] = FieldHeight;
        resources[nameof(PanelHeaderHeight)] = PanelHeaderHeight;

        resources["DockSurfacePanelBrush"] = Surface;
        resources["DockSurfaceHeaderBrush"] = Header;
        resources["DockSurfaceHeaderActiveBrush"] = Brush.Parse("#22232D");
        resources["DockDocumentTabStripBackgroundBrush"] = Header;
        resources["DockSeparatorBrush"] = Rule;
        resources["DockDocumentContentBorderBrush"] = Frame;
        resources["DockDocumentTabSelectedForegroundBrush"] = Text;
        resources["DockBorderSubtleBrush"] = Frame;
        resources["DockBorderStrongBrush"] = Frame;
        resources["DockSplitterIdleBrush"] = Frame;
        resources["DockSplitterHoverBrush"] = Accent;
        resources["DockTabActiveBackgroundBrush"] = Header;
        resources["DockTabActiveIndicatorBrush"] = Accent;
        resources["DockTabActiveForegroundBrush"] = Text;
        resources["DockChromeButtonForegroundBrush"] = Secondary;
        resources["DockDocumentContentBorderThickness"] = new Thickness(0);
        resources["DockDocumentTabItemPadding"] = new Thickness(14, 0);
        resources["DockDocumentTabItemMinHeight"] = PanelHeaderHeight - 1;
        resources["DockDocumentTabStripSeparatorSize"] = 1d;
    }
}
