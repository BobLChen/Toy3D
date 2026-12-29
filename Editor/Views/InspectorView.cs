using System.Linq.Expressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Toy3D.Core.Reflection;
using Toy3D.Editor.ViewModels;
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

    private Grid TransformFields()
    {
        var grid = new Grid { ColumnDefinitions = new("0.35*,0.65*"), RowSpacing = 7, Margin = new Thickness(15, 4, 15, 14) };
        var fields = Scene.TriangleSchema.InspectorProperties.Where(p => p.Group == "Transform");
        foreach (var group in fields.GroupBy(p => p.Label))
        {
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = Label(group.Key);
            Grid.SetRow(label, row);
            grid.Children.Add(label);
            var inputs = new Grid { [Grid.RowProperty] = row, [Grid.ColumnProperty] = 1, ColumnSpacing = 6 };
            grid.Children.Add(inputs);
            foreach (var field in group)
            {
                int column = inputs.ColumnDefinitions.Count;
                inputs.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
                var input = TransformInput(field);
                Grid.SetColumn(input, column);
                inputs.Children.Add(input);
            }
        }
        return grid;
    }

    private static NumericUpDown TransformInput(EnginePropertyInfo field)
    {
        var scene = Expression.Parameter(typeof(Workspace), "scene");
        var path = Expression.Lambda<Func<Workspace, decimal>>(Expression.Property(scene, field.MemberName), scene);
        var limits = field.DecimalRange ?? throw new InvalidOperationException("Expected decimal transform limits.");
        var input = new NumericUpDown
        {
            Name = "Transform_" + field.MemberName,
            Minimum = limits.Minimum, Maximum = limits.Maximum, Increment = limits.Step,
            FormatString = "0.00", IsReadOnly = field.ReadOnly, [!NumericUpDown.ValueProperty] = Edit(path),
        };
        if (field.MemberName is nameof(Workspace.X) or nameof(Workspace.Y))
        {
            ToolTip.SetTip(input, field.Label + " " + field.MemberName);
            input.InnerLeftContent = new TextBlock
            {
                Text = field.MemberName, Margin = new Thickness(8, 0, 0, 0), FontSize = 11, FontWeight = FontWeight.SemiBold,
                Foreground = field.MemberName == nameof(Workspace.X) ? Red : Green, VerticalAlignment = VerticalAlignment.Center,
            };
        }
        else if (field.MemberName is nameof(Workspace.Rotation) or nameof(Workspace.Scale))
        {
            bool angle = field.MemberName == nameof(Workspace.Rotation);
            input.InnerRightContent = new TextBlock
            {
                Classes = { angle ? "label" : "note" }, Text = angle ? "°" : "×",
                Margin = new Thickness(0, 0, 6, 0), FontSize = angle ? 14 : 11,
            };
        }
        return input;
    }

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
