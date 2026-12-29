using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Toy3D.Editor.ViewModels;
using Toy3D.Editor.Viewport;
using static Toy3D.Editor.Theme.ControlStyles;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;
using Path = Avalonia.Controls.Shapes.Path;

namespace Toy3D.Editor.Views;

public sealed class SceneView : WorkspaceView
{
    public SceneView()
    {
        Styles.Add(For(s => s.OfType<ListBoxItem>(),
            (ListBoxItem.PaddingProperty, new Thickness(0)), (ListBoxItem.HeightProperty, 30d),
            (ListBoxItem.WidthProperty, 30d), (ListBoxItem.MinHeightProperty, 0d),
            (ListBoxItem.CornerRadiusProperty, new CornerRadius(5)), (ListBoxItem.MarginProperty, new Thickness(0, 2)),
            (ListBoxItem.ForegroundProperty, Secondary),
            (ListBoxItem.HorizontalContentAlignmentProperty, HorizontalAlignment.Center),
            (ListBoxItem.VerticalContentAlignmentProperty, VerticalAlignment.Center)));
        Styles.Add(For(s => s.OfType<ListBoxItem>().Class(":selected").Template().OfType<ContentPresenter>(),
            (ContentPresenter.BackgroundProperty, Highlight), (ContentPresenter.ForegroundProperty, Frame)));
        Styles.Add(For(s => s.OfType<ListBoxItem>().Template().OfType<Border>().Name("SelectionIndicator"),
            (IsVisibleProperty, false)));
        Styles.Add(For(s => s.OfType<Border>().Class("group"),
            (Border.BackgroundProperty, Brush.Parse("#F014151E")),
            (Border.BoxShadowProperty, BoxShadows.Parse("0 4 14 0 #54000000"))));
    }

    protected override Control CreateGUI() => new Grid
    {
        ClipToBounds = true,
        Background = new RadialGradientBrush
        {
            Center = new RelativePoint(0.52, 0.4, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.52, 0.4, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.72, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.84, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.Parse("#2B2B43"), 0),
                new GradientStop(Color.Parse("#1B1E30"), 0.5),
                new GradientStop(Color.Parse("#10121B"), 1),
            },
        },
        Children =
        {
            new SceneGrid
            {
                [!IsVisibleProperty] = Read(w => w.ShowGrid), [!SceneGrid.ZoomProperty] = Read(w => w.Zoom),
                IsHitTestVisible = false,
            },
            new VulkanViewport(),
            Projection(),
            Tools(),
            GridActions(),
            Axes(),
            ZoomActions(),
            ErrorMessage(),
        },
    };

    private static StackPanel Projection() => new()
    {
        Orientation = Orientation.Horizontal, IsHitTestVisible = false, Spacing = 7,
        VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left,
        Margin = new Thickness(17, 19, 0, 0),
        Children = { SmallIcon("Camera", Secondary), Label("Orthographic"), Label("XY", "note") },
    };

    private Border Tools() => new()
    {
        Classes = { "group" }, VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(14, 0),
        Child = new ListBox
        {
            ItemsSource = Scene.Tools, [!ListBox.SelectedItemProperty] = Edit(w => w.Tool),
            SelectionMode = SelectionMode.AlwaysSelected, Background = Brushes.Transparent,
            Padding = new Thickness(0), BorderThickness = new Thickness(0),
            [ScrollViewer.HorizontalScrollBarVisibilityProperty] = ScrollBarVisibility.Disabled,
            [ScrollViewer.VerticalScrollBarVisibilityProperty] = ScrollBarVisibility.Disabled,
            ItemsPanel = new FuncTemplate<Avalonia.Controls.Panel?>(() => new StackPanel { Orientation = Orientation.Vertical }),
            ItemTemplate = new FuncDataTemplate<SceneTool>((tool, _) => new Glyph
            {
                Kind = tool.ToString(), Width = 18, Height = 18, [ToolTip.TipProperty] = tool,
            }),
        },
    };

    private Border GridActions() => new()
    {
        Classes = { "group" }, VerticalAlignment = VerticalAlignment.Top,
        HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(14),
        Child = Row(2,
            new ToggleButton
            {
                Classes = { "flat", "tool" }, [!ToggleButton.IsCheckedProperty] = Edit(w => w.ShowGrid),
                [ToolTip.TipProperty] = "Toggle grid (Ctrl+G)", Content = new Glyph { Kind = "Grid" },
            },
            ToolButton("Expand", Scene.ResetViewCommand, "Actual size (Ctrl+0)")),
    };

    private static Canvas Axes() => new()
    {
        Width = 52, Height = 52, HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16),
        IsHitTestVisible = false, [!IsVisibleProperty] = Read(w => w.ShowGrid),
        Children =
        {
            new Path { Stroke = Green, StrokeThickness = 1.5, Data = Geometry.Parse("M10 11V42") },
            new Path { Stroke = Red, StrokeThickness = 1.5, Data = Geometry.Parse("M10 42H41") },
            new Ellipse
            {
                [Canvas.LeftProperty] = 4d, [Canvas.TopProperty] = 36d,
                Fill = Inset, Stroke = Highlight, StrokeThickness = 2, Width = 12, Height = 12,
            },
            AxisLabel("X", Red, 33, 33), AxisLabel("Y", Green, 1, 1),
        },
    };

    private static Border AxisLabel(string label, IBrush color, double x, double y) => new()
    {
        [Canvas.LeftProperty] = x, [Canvas.TopProperty] = y, Background = color,
        Width = 18, Height = 18, CornerRadius = new CornerRadius(9),
        Child = new TextBlock
        {
            Text = label, FontSize = 10, Foreground = Frame, FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
        },
    };

    private Border ZoomActions() => new()
    {
        Classes = { "group" }, VerticalAlignment = VerticalAlignment.Bottom,
        HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(14),
        Child = Row(0,
            ToolButton("Minus", Scene.ZoomOutCommand, "Zoom out", small: true),
            new Button
            {
                Classes = { "flat" }, Width = 52, Padding = new Thickness(0),
                [!Button.ContentProperty] = Read(w => w.ZoomLabel), Command = Scene.ResetViewCommand,
                [ToolTip.TipProperty] = "Reset zoom",
            },
            ToolButton("Plus", Scene.ZoomInCommand, "Zoom in", small: true)),
    };

    private static Border ErrorMessage() => new()
    {
        Background = Brush.Parse("#EE171B22"), CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(24), Padding = new Thickness(18),
        [!IsVisibleProperty] = Read(w => w.HasError),
        Child = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = "Scene unavailable", Foreground = Red, FontWeight = FontWeight.SemiBold },
                new TextBlock { [!TextBlock.TextProperty] = Read(w => w.Error), TextWrapping = TextWrapping.Wrap, MaxWidth = 480 },
            },
        },
    };
}
