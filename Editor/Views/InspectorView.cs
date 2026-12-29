using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Toy3D.Shaders;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;
using Path = Avalonia.Controls.Shapes.Path;

namespace Toy3D.Editor.Views;

public sealed partial class InspectorView : WorkspaceView
{
    protected override Control CreateGUI()
    {
        var properties = new StackPanel { Children = { ObjectHeader() } };
        var reset = ToolButton("Reset", Scene.ResetTransformCommand, "Reset transform", small: true);
        reset.HorizontalAlignment = HorizontalAlignment.Right;
        reset.Margin = new Thickness(0, 0, 3, 0);
        Section(properties, "TransformHeader", "Transform", "Move", TransformFields(), reset);
        Section(properties, "RendererHeader", "Mesh Renderer", "Renderer", RendererFields());
        Section(properties, "ShaderHeader", "Shaders", "Code", new StackPanel
        {
            Margin = new Thickness(10, 8), Spacing = 5,
            Children =
            {
                Shader("triangle.shader", "Code", Highlight),
                Shader("triangle.vert", "Vertex", Green),
                Shader("triangle.frag", "Fragment", Purple),
            },
        });
        Section(properties, "ActionsHeader", "Quick Actions", "Code", new ContentControl
        {
            Content = Scene, [!ContentControl.ContentTemplateProperty] = Read(w => w.QuickActions),
            Margin = new Thickness(10, 8), HorizontalContentAlignment = HorizontalAlignment.Stretch,
        });
        return new Grid
        {
            Children =
            {
                new ScrollViewer { [!IsVisibleProperty] = Not(w => w.InspectingAsset), Content = properties },
                AssetPreview(),
            },
        };
    }

    private static void Section(StackPanel parent, string name, string title, string icon, Control body, Button? action = null)
    {
        var header = new ToggleButton
        {
            Name = name, Classes = { "groupHeader" }, IsChecked = true,
            Content = Row(6, SmallIcon(icon, Secondary), Label(title, "section")),
        };
        body.Bind(IsVisibleProperty, header.GetObservable(ToggleButton.IsCheckedProperty, value => value == true));
        parent.Children.Add(action == null ? header : new Grid { Children = { header, action } });
        parent.Children.Add(body);
    }

    private static Grid ObjectHeader() => new()
    {
        ColumnDefinitions = new("Auto,*,Auto"), Margin = new Thickness(10, 8),
        Children =
        {
            new Border
            {
                Width = 30, Height = 30, Background = Brush.Parse("#2A3343"), CornerRadius = new CornerRadius(4),
                Child = new Path
                {
                    Width = 19, Height = 17, Stretch = Stretch.Uniform, Data = Geometry.Parse("M12 1L24 22H0Z"),
                    Fill = new LinearGradientBrush
                    {
                        StartPoint = new RelativePoint(0, 0.8, RelativeUnit.Relative),
                        EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                        GradientStops =
                        {
                            new GradientStop(Color.Parse("#FE819C"), 0),
                            new GradientStop(Color.Parse("#8EBBFC"), 0.5),
                            new GradientStop(Color.Parse("#6BE9B7"), 1),
                        },
                    },
                },
            },
            new StackPanel
            {
                [Grid.ColumnProperty] = 1, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = "Triangle", FontWeight = FontWeight.SemiBold, [!TextBlock.FontSizeProperty] = SizeResource("ObjectNameFontSize"),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    },
                    Label("Mesh", "note"),
                },
            },
            new Viewbox
            {
                [Grid.ColumnProperty] = 2, Width = 38, HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new ToggleSwitch
                {
                    [!ToggleSwitch.IsCheckedProperty] = Edit(w => w.Visible), [ToolTip.TipProperty] = "Visible",
                    OnContent = "", OffContent = "", MinWidth = 0,
                },
            },
        },
    };

    private static Grid TransformFields() => new()
    {
        RowDefinitions = new("Auto,Auto,Auto"), ColumnDefinitions = new("65,*"), RowSpacing = 5, Margin = new Thickness(10, 8),
        Children =
        {
            Label("Position"),
            new Grid
            {
                [Grid.ColumnProperty] = 1, ColumnDefinitions = new("*,*"), ColumnSpacing = 5,
                Children =
                {
                    Position(0, "X", Red, Edit(w => w.X)),
                    Position(1, "Y", Green, Edit(w => w.Y)),
                },
            },
            new TextBlock { [Grid.RowProperty] = 1, Text = "Rotation", Classes = { "label" } },
            new NumericUpDown
            {
                [Grid.RowProperty] = 1, [Grid.ColumnProperty] = 1, Minimum = -360, Maximum = 360,
                Increment = 5, FormatString = "0.00", [!NumericUpDown.ValueProperty] = Edit(w => w.Rotation),
                InnerRightContent = new TextBlock { Classes = { "label" }, Text = "°", Margin = new Thickness(0, 0, 6, 0), FontSize = 14 },
            },
            new TextBlock { [Grid.RowProperty] = 2, Text = "Scale", Classes = { "label" } },
            new NumericUpDown
            {
                [Grid.RowProperty] = 2, [Grid.ColumnProperty] = 1, Minimum = 0.01m, Maximum = 10,
                Increment = 0.05m, FormatString = "0.00", [!NumericUpDown.ValueProperty] = Edit(w => w.Scale),
                InnerRightContent = new TextBlock { Classes = { "note" }, Text = "×", Margin = new Thickness(0, 0, 6, 0) },
            },
        },
    };

    private static NumericUpDown Position(int column, string axis, IBrush color, CompiledBinding value) => new()
    {
        [Grid.ColumnProperty] = column, Minimum = -2, Maximum = 2, Increment = 0.05m, FormatString = "0.00",
        [ToolTip.TipProperty] = "Position " + axis, [!NumericUpDown.ValueProperty] = value,
        InnerLeftContent = new TextBlock
        {
            Text = axis, Margin = new Thickness(5, 0, 0, 0), FontSize = 11, FontWeight = FontWeight.SemiBold,
            Foreground = color, VerticalAlignment = VerticalAlignment.Center,
        },
    };

    private Grid RendererFields() => new()
    {
        Margin = new Thickness(10, 8), RowDefinitions = new("Auto,Auto,Auto"), ColumnDefinitions = new("65,*"), RowSpacing = 7,
        Children =
        {
            Label("Topology"),
            new TextBlock { [Grid.ColumnProperty] = 1, Text = "Triangle list" },
            new TextBlock { [Grid.RowProperty] = 1, Classes = { "label" }, Text = "Vertices" },
            new TextBlock { [Grid.RowProperty] = 1, [Grid.ColumnProperty] = 1, Text = "3" },
            new TextBlock { [Grid.RowProperty] = 2, Classes = { "label" }, Text = "Allocator" },
            new ComboBox
            {
                [Grid.RowProperty] = 2, [Grid.ColumnProperty] = 1, Classes = { "field" }, ItemsSource = Scene.AllocatorNames,
                [!ComboBox.SelectedIndexProperty] = Edit(w => w.AllocatorIndex), [ToolTip.TipProperty] = "Vulkan buffer allocation strategy",
            },
        },
    };

    private Button Shader(string name, string icon, IBrush color) => new()
    {
        Classes = { "flat", "row" }, Command = Scene.InspectCommand, CommandParameter = name,
        Height = FieldHeight, Background = Inset, BorderBrush = Rule, BorderThickness = new Thickness(1),
        Content = new Grid
        {
            ColumnDefinitions = new("Auto,*,Auto"),
            Children =
            {
                SmallIcon(icon, color),
                new TextBlock
                {
                    [Grid.ColumnProperty] = 1, Text = name, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(6, 0, 0, 0),
                },
                new Glyph { [Grid.ColumnProperty] = 2, Kind = "Right", Foreground = Muted, Width = 13, Height = 13 },
            },
        },
    };

    private Grid AssetPreview() => new()
    {
        RowDefinitions = new("Auto,*"), [!IsVisibleProperty] = Read(w => w.InspectingAsset),
        Children =
        {
            new Grid
            {
                ColumnDefinitions = new("Auto,*,Auto"), Margin = new Thickness(4, 2),
                Children =
                {
                    ToolButton("ArrowLeft", Scene.SelectTriangleCommand, "Back to Triangle", small: true),
                    new TextBlock
                    {
                        [Grid.ColumnProperty] = 1, Classes = { "section" }, Margin = new Thickness(4),
                        [!TextBlock.TextProperty] = Read(w => w.SelectedAsset), TextTrimming = TextTrimming.CharacterEllipsis,
                    },
                    new Button
                    {
                        [Grid.ColumnProperty] = 2, Classes = { "flat" }, Foreground = Highlight,
                        [!IsVisibleProperty] = Read(w => w.HasShader), [!ContentProperty] = Read(w => w.ShaderViewLabel),
                        Command = Scene.ToggleShaderSourceCommand,
                    },
                },
            },
            new ScrollViewer
            {
                [Grid.RowProperty] = 1, [!IsVisibleProperty] = Read(w => w.ShowingShader),
                Content = new ContentControl
                {
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    [!ContentProperty] = Read(w => w.InspectedShader),
                    ContentTemplate = new FuncDataTemplate<ShaderInterface>((shader, _) => ShaderPanel(shader)),
                },
            },
            new ScrollViewer
            {
                [Grid.RowProperty] = 1, [!IsVisibleProperty] = Not(w => w.ShowingShader),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Inset,
                Content = new Grid
                {
                    ColumnDefinitions = new("Auto,Auto"), Margin = new Thickness(0, 8),
                    Children =
                    {
                        new Border
                        {
                            BorderBrush = Rule, BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(7, 0),
                            Child = new TextBlock
                            {
                                FontFamily = CodeFont, TextAlignment = TextAlignment.Right, Foreground = Muted,
                                [!TextBlock.TextProperty] = Read(w => w.LineNumbers),
                                [!TextBlock.FontSizeProperty] = SizeResource("CodeFontSize"),
                                [!TextBlock.LineHeightProperty] = SizeResource("CodeLineHeight"),
                            },
                        },
                        new SelectableTextBlock
                        {
                            [Grid.ColumnProperty] = 1, FontFamily = CodeFont, Margin = new Thickness(8, 0),
                            Foreground = Brush.Parse("#CCD9ED"), [!TextBlock.TextProperty] = Read(w => w.Source),
                            [!TextBlock.FontSizeProperty] = SizeResource("CodeFontSize"),
                            [!TextBlock.LineHeightProperty] = SizeResource("CodeLineHeight"),
                        },
                    },
                },
            },
        },
    };
}
