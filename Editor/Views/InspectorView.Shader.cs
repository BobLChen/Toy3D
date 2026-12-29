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
        var title = new StackPanel { Margin = new Thickness(10, 5, 10, 10), Spacing = 3 };
        title.Children.Add(Pair(
            new TextBlock
            {
                Text = definition.Name, FontWeight = FontWeight.SemiBold,
                [!TextBlock.FontSizeProperty] = SizeResource("ObjectNameFontSize"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            },
            Label("SPIR-V 1.6", "note")));
        title.Children.Add(Row(5, SmallIcon("Ready", Green), Label($"{definition.Pass}   ·   Vulkan 1.4", "label")));
        panel.Children.Add(title);

        var properties = GroupBody();
        foreach (var property in definition.Properties)
        {
            var type = property.Kind == PropertyKind.Range
                ? FormattableString.Invariant($"Range  {property.Minimum} – {property.Maximum}") : property.Kind.ToString();
            var label = new TextBlock
            {
                Text = property.Label, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center, [ToolTip.TipProperty] = property.Name,
            };
            var defaults = string.Join(", ", property.Default.Select(v => v.ToString("G", CultureInfo.InvariantCulture)));
            var value = Row(6);
            if (property.Kind == PropertyKind.Color)
            {
                var rgba = property.Default.Select(v => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255)).ToArray();
                value.Children.Add(new Border
                {
                    Width = 18, Height = 12, CornerRadius = new CornerRadius(2),
                    Background = new SolidColorBrush(Color.FromArgb(rgba[3], rgba[0], rgba[1], rgba[2])),
                });
            }
            value.Children.Add(CodeValue(defaults, Highlight));
            var hint = Label(type, "note");
            Grid.SetColumn(hint, 1);
            Grid.SetColumn(value, 2);
            value.HorizontalAlignment = HorizontalAlignment.Right;
            properties.Children.Add(new Grid
            {
                ColumnDefinitions = new("*,78,100"), ColumnSpacing = 5,
                Children = { label, hint, value },
            });
        }
        if (properties.Children.Count != 0)
            Section(panel, "PropertiesHeader", "Property Defaults", "Inspector", properties);

        var defines = GroupBody();
        foreach (var (name, value) in definition.Defines)
            defines.Children.Add(Pair(CodeValue(name, Text), CodeValue(value.ToString(CultureInfo.InvariantCulture), Amber)));
        if (defines.Children.Count != 0)
            Section(panel, "DefinesHeader", "Defines", "Code", defines);

        var stages = GroupBody();
        stages.Children.Add(Shader(definition.Vertex, "Vertex", Green));
        stages.Children.Add(Shader(definition.Fragment, "Fragment", Purple));
        Section(panel, "StagesHeader", "Stages", "Renderer", stages);

        var layout = GroupBody();
        foreach (var binding in shader.Bindings)
        {
            var count = binding.Count == 1 ? "" : $"[{binding.Count}]";
            AddBlock(layout, binding.Name + count, $"Set {binding.Set}   ·   Binding {binding.Binding}",
                binding.Type.ToString(), binding.Stages, binding.BlockSize, binding.Fields);
        }
        foreach (var push in shader.PushConstants)
            AddBlock(layout, push.Name, $"Offset {push.Offset}", "Push constants", push.Stages, push.Size, push.Fields);
        if (layout.Children.Count != 0) Section(panel, "LayoutHeader", "Vulkan Layout", "Gpu", layout);

        var inputs = GroupBody();
        foreach (var input in shader.Vertex.Inputs)
            inputs.Children.Add(Pair(CodeValue(input.Name, Text), Label($"Location {input.Location}   ·   {input.Format}")));
        if (inputs.Children.Count != 0) Section(panel, "InputHeader", "Vertex Inputs", "Vertex", inputs);
        return panel;
    }

    private static StackPanel GroupBody() => new() { Margin = new Thickness(11, 8), Spacing = 6 };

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
        block.Children.Add(Pair(CodeValue(name, Highlight), Label(slot)));
        block.Children.Add(Pair(Label($"{type}   ·   {stage}", "note"), Label(size == 0 ? "" : $"{size} B", "note")));
        foreach (var field in fields)
        {
            var label = CodeValue(field.Name, Text);
            label.Margin = new Thickness(10, 0, 0, 0);
            block.Children.Add(Pair(label, CodeValue($"{field.Type}   +{field.Offset,2} B", Secondary)));
        }
        parent.Children.Add(new Border
        {
            Child = block, Padding = new Thickness(8, 6), CornerRadius = new CornerRadius(3),
            Background = Inset, BorderBrush = Rule, BorderThickness = new Thickness(1),
        });
    }

    private static TextBlock CodeValue(string text, IBrush color) => new()
    {
        Text = text, FontFamily = CodeFont, Foreground = color, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis, [ToolTip.TipProperty] = text,
    };

    private static Grid Pair(Control left, Control right)
    {
        Grid.SetColumn(right, 1);
        return new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 6, Children = { left, right } };
    }
}
