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

namespace Toy3D.Editor.Views;

public sealed partial class InspectorView : WorkspaceView
{
    protected override Control CreateGUI()
    {
        var properties = new StackPanel { Children = { ObjectHeader() } };
        var reset = ToolButton("Reset", Scene.ResetTransformCommand, "Reset transform", small: true);
        reset.HorizontalAlignment = HorizontalAlignment.Right;
        reset.Margin = new Thickness(0, 0, 33, 0);
        Section(properties, "TransformHeader", "Transform", "Move", TransformFields(), reset);
        Section(properties, "RendererHeader", "Mesh Renderer", "Renderer", RendererFields());
        Section(properties, "ShaderHeader", "Shaders", "Code", new StackPanel
        {
            Margin = new Thickness(14, 3, 14, 14), Spacing = 5,
            Children =
            {
                Shader("triangle.shader", "Code", Highlight),
                Shader("triangle.vert", "Vertex", Green),
                Shader("triangle.frag", "Fragment", Purple),
            },
        });
        Section(properties, "ActionsHeader", "Quick Actions", "Bolt", new ContentControl
        {
            Classes = { "quickActions" }, Content = Scene, [!ContentControl.ContentTemplateProperty] = Read(w => w.QuickActions),
            Margin = new Thickness(14, 3, 14, 14), HorizontalContentAlignment = HorizontalAlignment.Stretch,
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
            Content = Row(8, SmallIcon(icon, Secondary), Label(title, "section")),
        };
        body.Bind(IsVisibleProperty, header.GetObservable(ToggleButton.IsCheckedProperty, value => value == true));
        parent.Children.Add(action == null ? header : new Grid { Children = { header, action } });
        parent.Children.Add(body);
    }

    private static Grid ObjectHeader() => new()
    {
        ColumnDefinitions = new("Auto,*,Auto"), Margin = new Thickness(14, 13),
        Children =
        {
            AssetThumbnail("Triangle", 46, 46),
            new StackPanel
            {
                [Grid.ColumnProperty] = 1, Margin = new Thickness(12, 0, 0, 0), Spacing = 3, VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = "Triangle", FontWeight = FontWeight.SemiBold, [!TextBlock.FontSizeProperty] = SizeResource("ObjectNameFontSize"),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    },
                    Label("Mesh object", "note"),
                },
            },
            new Viewbox
            {
                [Grid.ColumnProperty] = 2, Width = 44, HorizontalAlignment = HorizontalAlignment.Right,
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
        RowDefinitions = new("Auto,Auto,Auto"), ColumnDefinitions = new("0.35*,0.65*"), RowSpacing = 7, Margin = new Thickness(15, 4, 15, 14),
        Children =
        {
            Label("Position"),
            new Grid
            {
                [Grid.ColumnProperty] = 1, ColumnDefinitions = new("*,*"), ColumnSpacing = 6,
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
            Text = axis, Margin = new Thickness(8, 0, 0, 0), FontSize = 11, FontWeight = FontWeight.SemiBold,
            Foreground = color, VerticalAlignment = VerticalAlignment.Center,
        },
    };

    private Grid RendererFields() => new()
    {
        Margin = new Thickness(15, 4, 15, 14), RowDefinitions = new("20,20,Auto"), ColumnDefinitions = new("0.35*,0.65*"), RowSpacing = 7,
        Children =
        {
            Label("Topology"),
            new TextBlock { [Grid.ColumnProperty] = 1, Text = "Triangle list", VerticalAlignment = VerticalAlignment.Center },
            new TextBlock { [Grid.RowProperty] = 1, Classes = { "label" }, Text = "Vertices" },
            new TextBlock { [Grid.RowProperty] = 1, [Grid.ColumnProperty] = 1, Text = "3", VerticalAlignment = VerticalAlignment.Center },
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
        Height = 32, Background = Raised, Padding = new Thickness(8, 0),
        BorderBrush = Rule, BorderThickness = new Thickness(1),
        Content = new Grid
        {
            ColumnDefinitions = new("Auto,*,Auto,Auto"), ColumnSpacing = 7,
            Children =
            {
                icon == "Code" ? AssetThumbnail("Code", 21, 21) : SmallIcon(icon, color),
                new TextBlock
                {
                    [Grid.ColumnProperty] = 1, Text = name, VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
                new TextBlock
                {
                    [Grid.ColumnProperty] = 2, Text = icon == "Code" ? "Shader" : icon, Classes = { "note" },
                },
                new Glyph { [Grid.ColumnProperty] = 3, Kind = "Right", Foreground = Muted, Width = 13, Height = 13 },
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
                ColumnDefinitions = new("Auto,*,Auto"), Margin = new Thickness(7, 6, 12, 5),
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
                        [Grid.ColumnProperty] = 2, Classes = { "flat" }, Foreground = Highlight, Background = Selected,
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
                    ColumnDefinitions = new("Auto,Auto"), Margin = new Thickness(0, 14),
                    Children =
                    {
                        new Border
                        {
                            BorderBrush = Rule, BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(7, 0),
                            Child = new TextBlock
                            {
                                FontFamily = SourceFont, TextAlignment = TextAlignment.Right, Foreground = Muted,
                                [!TextBlock.TextProperty] = Read(w => w.LineNumbers),
                                [!TextBlock.FontSizeProperty] = SizeResource("EditorFontSize"),
                                [!TextBlock.LineHeightProperty] = SizeResource("CodeLineHeight"),
                            },
                        },
                        new SourcePreview
                        {
                            [Grid.ColumnProperty] = 1, FontFamily = SourceFont, Margin = new Thickness(9, 0),
                            Foreground = Text, SelectionBrush = Selected, [!TextBlock.TextProperty] = Read(w => w.Source),
                            [!TextBlock.FontSizeProperty] = SizeResource("EditorFontSize"),
                            [!TextBlock.LineHeightProperty] = SizeResource("CodeLineHeight"),
                        },
                    },
                },
            },
        },
    };
}
