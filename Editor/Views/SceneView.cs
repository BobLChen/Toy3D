using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Toy3D.Editor.ViewModels;
using Toy3D.Editor.Studio;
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

    protected override Control CreateGUI() => Scene.Studio is { } studio ? StudioViewport(studio) : new Grid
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

    private Control StudioViewport(StudioSession studio)
    {
        var scene = StudioUI.ActionButton("Scene", () => studio.SetGame(false), "Scene");
        var game = StudioUI.ActionButton("Game", () => studio.SetGame(true), "Camera");
        var projection = StudioUI.ActionButton("", () =>
        {
            studio.Orthographic = !studio.Orthographic;
            studio.Refresh();
        });
        var space = StudioUI.ActionButton("", () =>
        {
            studio.Local = !studio.Local;
            studio.Refresh();
        });
        var tools = Tools();
        var grid = GridActions();
        var status = new Border
        {
            Background = Brush.Parse("#D6171821"), CornerRadius = new CornerRadius(5), Padding = new Thickness(8, 5),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12), IsHitTestVisible = false,
            Child = new TextBlock { Classes = { "label" }, [!TextBlock.TextProperty] = Read(w => w.Metrics) },
        };
        var hint = new Border
        {
            Background = status.Background, CornerRadius = new CornerRadius(5), Padding = new Thickness(8, 5),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12), IsHitTestVisible = false,
            Child = Label("RMB orbit    ·    MMB pan    ·    F frame"),
        };
        var overlay = new StudioOverlay(Scene, studio);
        var content = new Grid
        {
            RowDefinitions = new("39,*"), ClipToBounds = true,
            Children =
            {
                new Border
                {
                    Background = Surface, Padding = new Thickness(8, 5), BorderBrush = Rule, BorderThickness = new Thickness(0, 0, 0, 1),
                    Child = new DockPanel
                    {
                        Children =
                        {
                            new StackPanel
                            {
                                Orientation = Orientation.Horizontal, Spacing = 4,
                                [DockPanel.DockProperty] = Avalonia.Controls.Dock.Right, Children = { projection, space },
                            },
                            Row(4, scene, game),
                        },
                    },
                },
                new Grid
                {
                    [Grid.RowProperty] = 1, ClipToBounds = true, Background = Brush.Parse("#222639"),
                    Children =
                    {
                        new StudioOverlay(Scene, studio, true) { IsHitTestVisible = false },
                        new VulkanViewport() { IsHitTestVisible = false }, overlay, tools, grid, status, hint, ErrorMessage(),
                    },
                },
            },
        };
        content.SizeChanged += (_, _) => hint.IsVisible = !studio.Game && content.Bounds.Width >= 605;
        content.AttachedToVisualTree += (_, _) => { studio.Changed += Update; Update(); };
        content.DetachedFromVisualTree += (_, _) => studio.Changed -= Update;
        return content;

        void Update()
        {
            projection.Content = studio.Orthographic ? "Orthographic" : "Perspective";
            space.Content = studio.Local ? "Local" : "World";
            space.IsVisible = projection.IsVisible = grid.IsVisible = !studio.Game;
            hint.IsVisible = !studio.Game && content.Bounds.Width >= 605;
            tools.IsVisible = !studio.Game && !studio.Document.Playing;
            scene.Classes.Set("primary", !studio.Game);
            game.Classes.Set("primary", studio.Game);
            overlay.IsHitTestVisible = !studio.Game;
        }
    }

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
