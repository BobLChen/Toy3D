using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Toy3D.Editor.ViewModels;
using Toy3D.Editor.Viewport;
using static Toy3D.Editor.Theme.ControlStyles;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;
using Path = Avalonia.Controls.Shapes.Path;

namespace Toy3D.Editor.Views;

public sealed class SceneView : WorkspaceView
{
    public SceneView()
    {
        Styles.Add(For(s => s.OfType<ListBoxItem>(),
            (ListBoxItem.PaddingProperty, new Thickness(0)), (ListBoxItem.HeightProperty, ToolButtonSize),
            (ListBoxItem.WidthProperty, ToolButtonSize), (ListBoxItem.MinHeightProperty, 0d),
            (ListBoxItem.CornerRadiusProperty, new CornerRadius(3)), (ListBoxItem.MarginProperty, new Thickness(1, 0)),
            (ListBoxItem.ForegroundProperty, Secondary),
            (ListBoxItem.HorizontalContentAlignmentProperty, HorizontalAlignment.Center),
            (ListBoxItem.VerticalContentAlignmentProperty, VerticalAlignment.Center)));
        Styles.Add(For(s => s.OfType<ListBoxItem>().Class(":selected").Template().OfType<ContentPresenter>(),
            (ContentPresenter.BackgroundProperty, Selected), (ContentPresenter.ForegroundProperty, Highlight)));
        Styles.Add(For(s => s.OfType<ListBoxItem>().Template().OfType<Border>().Name("SelectionIndicator"),
            (IsVisibleProperty, false)));
        Styles.Add(For(s => s.OfType<Border>().Class("group"),
            (Border.BackgroundProperty, Brush.Parse("#EE171B22")),
            (Border.BoxShadowProperty, BoxShadows.Parse("0 2 5 0 #35000000"))));
    }

    protected override Control CreateGUI() => new Grid
    {
        ClipToBounds = true,
        Background = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.48, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.48, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.74, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.84, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.Parse("#283343"), 0),
                new GradientStop(Color.Parse("#171E29"), 1),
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
            Tools(),
            GridActions(),
            Axes(),
            ZoomActions(),
            ErrorMessage(),
        },
    };

    private Border Tools() => new()
    {
        Classes = { "group" }, VerticalAlignment = VerticalAlignment.Top,
        HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(10),
        Child = new ListBox
        {
            ItemsSource = Scene.Tools, [!ListBox.SelectedItemProperty] = Edit(w => w.Tool),
            SelectionMode = SelectionMode.AlwaysSelected, Background = Brushes.Transparent,
            Padding = new Thickness(0), BorderThickness = new Thickness(0),
            [ScrollViewer.HorizontalScrollBarVisibilityProperty] = ScrollBarVisibility.Disabled,
            [ScrollViewer.VerticalScrollBarVisibilityProperty] = ScrollBarVisibility.Disabled,
            ItemsPanel = new FuncTemplate<Avalonia.Controls.Panel?>(() => new StackPanel { Orientation = Orientation.Horizontal }),
            ItemTemplate = new FuncDataTemplate<SceneTool>((tool, _) => new Glyph
            {
                Kind = tool.ToString(), [ToolTip.TipProperty] = tool,
            }),
        },
    };

    private Border GridActions() => new()
    {
        Classes = { "group" }, VerticalAlignment = VerticalAlignment.Top,
        HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(10),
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
        Width = 42, Height = 42, HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12),
        IsHitTestVisible = false, [!IsVisibleProperty] = Read(w => w.ShowGrid),
        Children =
        {
            new Path { Stroke = Green, StrokeThickness = 1.4, Data = Geometry.Parse("M8 12V34") },
            new Path { Stroke = Red, StrokeThickness = 1.4, Data = Geometry.Parse("M8 34H30") },
            new Ellipse
            {
                [Canvas.LeftProperty] = 5d, [Canvas.TopProperty] = 31d,
                Fill = Brush.Parse("#BBC9DA"), Width = 6, Height = 6,
            },
            new TextBlock
            {
                [Canvas.LeftProperty] = 5d, [Canvas.TopProperty] = -4d, Text = "Y",
                Foreground = Green, FontSize = 11, FontWeight = FontWeight.Bold,
            },
            new TextBlock
            {
                [Canvas.LeftProperty] = 33d, [Canvas.TopProperty] = 26d, Text = "X",
                Foreground = Red, FontSize = 11, FontWeight = FontWeight.Bold,
            },
        },
    };

    private Border ZoomActions() => new()
    {
        Classes = { "group" }, VerticalAlignment = VerticalAlignment.Bottom,
        HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(10),
        Child = Row(0,
            ToolButton("Minus", Scene.ZoomOutCommand, "Zoom out", small: true),
            new Button
            {
                Classes = { "flat" }, Width = 44, Padding = new Thickness(0),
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
