using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ShaderStageFlags = Silk.NET.Vulkan.ShaderStageFlags;
using Toy3D.Shaders;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;

namespace Toy3D.Editor.Views;

public sealed partial class InspectorView
{
    private StackPanel ShaderPanel(ShaderInterface shader)
    {
        var definition = shader.Definition;
        var panel = new StackPanel { Name = "ShaderPanel" };
        var details = new WrapPanel { ItemSpacing = 10, LineSpacing = 3 };
        details.Children.Add(Row(5, SmallIcon("Ready", Green), Label(definition.Pass)));
        details.Children.Add(Label("Vulkan 1.4", "note"));
        details.Children.Add(Label("SPIR-V 1.6", "note"));
        panel.Children.Add(new Grid
        {
            ColumnDefinitions = new("Auto,*"), ColumnSpacing = 12, Margin = new Thickness(14, 4, 14, 11),
            Children =
            {
                AssetThumbnail("Code", 48, 48),
                new StackPanel
                {
                    [Grid.ColumnProperty] = 1, Spacing = 4, VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = definition.Name, FontWeight = FontWeight.SemiBold,
                            [!TextBlock.FontSizeProperty] = SizeResource("ObjectNameFontSize"),
                            TextTrimming = TextTrimming.CharacterEllipsis, [ToolTip.TipProperty] = definition.Name,
                        },
                        details,
                    },
                },
            },
        });

        var properties = GroupBody();
        foreach (var property in definition.Properties) properties.Children.Add(PropertyRow(property));
        if (properties.Children.Count != 0)
            Section(panel, "PropertiesHeader", "Property Defaults", "Inspector", properties);

        var keywords = GroupBody();
        var enabled = definition.EnabledKeywords;
        foreach (var set in definition.KeywordSets)
        {
            var directive = set.Kind == ShaderKeywordKind.MultiCompile ? "multi_compile" : "shader_feature";
            var current = set.Keywords.FirstOrDefault(enabled.Contains) ?? ShaderKeywordSet.Off;
            var selector = new ComboBox
            {
                Name = "Keywords_" + set.Keywords.First(k => k != ShaderKeywordSet.Off),
                Classes = { "field" }, Width = 136, Foreground = Amber,
                ItemsSource = set.Keywords.Select(k => k == ShaderKeywordSet.Off ? "Off" : k).ToArray(),
                SelectedIndex = Array.IndexOf(set.Keywords, current),
                [ToolTip.TipProperty] = $"#pragma {directive} {string.Join(" ", set.Keywords)}",
            };
            selector.SelectionChanged += (_, _) =>
            {
                int index = selector.SelectedIndex;
                if (index >= 0 && Scene.InspectedShader == shader)
                    Scene.SelectKeyword(set, set.Keywords[index]);
            };
            keywords.Children.Add(Pair(CodeValue(directive, Text), selector));
        }
        if (keywords.Children.Count != 0)
            Section(panel, "KeywordsHeader", "Keywords", "Hash", keywords);

        var stages = GroupBody();
        stages.Children.Add(Pair(Row(6, SmallIcon("Vertex", Green), Label("Vertex")), CodeValue(definition.Vertex, Text)));
        stages.Children.Add(Pair(Row(6, SmallIcon("Fragment", Purple), Label("Fragment")), CodeValue(definition.Fragment, Text)));
        Section(panel, "StagesHeader", "Stages", "Renderer", stages);

        var layout = GroupBody();
        foreach (var binding in shader.Bindings)
        {
            var count = binding.Count == 1 ? "" : $"[{binding.Count}]";
            var type = binding.Type == Silk.NET.Vulkan.DescriptorType.UniformBuffer ? "Uniform buffer" : binding.Type.ToString();
            AddBlock(layout, binding.Name + count, $"Set {binding.Set} · Binding {binding.Binding}",
                type, binding.Stages, binding.BlockSize, binding.Fields);
        }
        foreach (var push in shader.PushConstants)
            AddBlock(layout, push.Name, $"Offset {push.Offset}", "Push constants", push.Stages, push.Size, push.Fields);
        if (layout.Children.Count != 0) Section(panel, "LayoutHeader", "Vulkan Layout", "Gpu", layout);

        var inputs = GroupBody();
        foreach (var input in shader.Vertex.Inputs)
        {
            var location = Label($"Location {input.Location}  ·  {input.Format}");
            location.TextWrapping = TextWrapping.Wrap;
            location.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(location, 1);
            inputs.Children.Add(new Grid
            {
                ColumnDefinitions = new("0.34*,0.66*"), ColumnSpacing = 5,
                Children = { CodeValue(input.Name, Text), location },
            });
        }
        if (inputs.Children.Count != 0) Section(panel, "InputHeader", "Vertex Inputs", "Vertex", inputs);
        return panel;
    }

    private static StackPanel GroupBody() => new() { Margin = new Thickness(15, 1, 15, 8), Spacing = 5 };

    private static Grid PropertyRow(ShaderProperty property)
    {
        var label = new TextBlock
        {
            Text = property.Label, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, [ToolTip.TipProperty] = property.Name,
        };
        var grid = new Grid { ColumnDefinitions = new("0.36*,0.64*"), Children = { label } };
        var defaults = string.Join(", ", property.Default.Select(v => v.ToString("G", CultureInfo.InvariantCulture)));
        Control display;
        if (property.Kind == PropertyKind.Range)
        {
            var start = property.Minimum!.Value;
            var end = property.Maximum!.Value;
            var fraction = (property.Default[0] - start) / (end - start);
            var range = FormattableString.Invariant($"Range  {start} – {end}");
            var meter = new Grid
            {
                Height = 3, Margin = new Thickness(0, 0, 14, 0), Background = Edge,
                ColumnDefinitions =
                {
                    new ColumnDefinition(new GridLength(fraction, GridUnitType.Star)),
                    new ColumnDefinition(new GridLength(1 - fraction, GridUnitType.Star)),
                },
                Children = { new Border { Background = Highlight, CornerRadius = new CornerRadius(2) } },
            };
            var readout = new StackPanel { Spacing = 4, Children = { Label(range, "note"), meter } };
            display = Pair(readout, ValueBox(defaults, Text));
        }
        else if (property.Kind == PropertyKind.Color)
        {
            var rgba = property.Default.Select(v => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255)).ToArray();
            var swatch = new Border
            {
                Height = 17, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), BorderBrush = Edge,
                Background = new SolidColorBrush(Color.FromArgb(rgba[3], rgba[0], rgba[1], rgba[2])),
                [ToolTip.TipProperty] = "Color · RGBA",
            };
            display = Pair(swatch, ValueBox(defaults, Text));
        }
        else
        {
            display = Pair(Label(property.Kind.ToString(), "note"), ValueBox(defaults, Text));
        }
        Grid.SetColumn(display, 1);
        grid.Children.Add(display);
        return grid;
    }

    private static Border ValueBox(string value, IBrush color) => new()
    {
        MinWidth = 42, Height = 24, Padding = new Thickness(8, 0), Background = Raised,
        CornerRadius = new CornerRadius(5), Child = CodeValue(value, color, HorizontalAlignment.Center),
    };

    private static void AddBlock(StackPanel parent, string name, string slot, string type, ShaderStageFlags stages,
        uint size, ShaderField[] fields)
    {
        var block = new StackPanel { Spacing = 3 };
        var stage = stages switch
        {
            ShaderStageFlags.VertexBit => "Vertex",
            ShaderStageFlags.FragmentBit => "Fragment",
            _ => "Vertex + Fragment",
        };
        var title = Label(name);
        title.FontWeight = FontWeight.SemiBold;
        title.Foreground = Text;
        title.TextWrapping = TextWrapping.Wrap;
        block.Children.Add(Pair(title, Label(slot, "note")));
        var visibility = Label($"{type} · {stage}");
        visibility.TextWrapping = TextWrapping.Wrap;
        block.Children.Add(Pair(visibility, CodeValue(size == 0 ? "" : $"{size} B", Highlight)));
        if (fields.Length != 0) block.Children.Add(new Border { Height = 1, Background = Rule, Margin = new Thickness(0, 2) });
        foreach (var field in fields)
        {
            var format = CodeValue(field.Type, Highlight);
            var offset = CodeValue($"+{field.Offset} B", Muted);
            offset.TextAlignment = TextAlignment.Right;
            offset.MinWidth = 43;
            var member = Label(field.Name);
            member.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTip.SetTip(member, field.Name);
            Grid.SetColumn(format, 1);
            Grid.SetColumn(offset, 2);
            block.Children.Add(new Grid
            {
                ColumnDefinitions = new("*,0.48*,Auto"), ColumnSpacing = 4,
                Children = { member, format, offset },
            });
        }
        parent.Children.Add(new Border
        {
            Child = block, Padding = new Thickness(9, 6), CornerRadius = new CornerRadius(6),
            Background = Inset, BorderBrush = Rule, BorderThickness = new Thickness(1),
        });
    }

    private static TextBlock CodeValue(string text, IBrush color,
        HorizontalAlignment alignment = HorizontalAlignment.Stretch) => new()
    {
        Text = text, FontFamily = CodeFont, Foreground = color, VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = alignment, [!TextBlock.FontSizeProperty] = SizeResource("CodeFontSize"),
        TextTrimming = TextTrimming.CharacterEllipsis, [ToolTip.TipProperty] = text,
    };

    private static Grid Pair(Control left, Control right)
    {
        Grid.SetColumn(right, 1);
        return new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 9, Children = { left, right } };
    }
}
