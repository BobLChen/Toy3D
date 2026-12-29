using System.Linq.Expressions;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.Media;
using Toy3D.Editor.Theme;
using Toy3D.Editor.ViewModels;

namespace Toy3D.Editor.Views;

internal static partial class EditorUI
{
    public static CompiledBinding Read<T>(Expression<Func<Workspace, T>> path) => CompiledBinding.Create(path);

    public static CompiledBinding Edit<T>(Expression<Func<Workspace, T>> path) =>
        CompiledBinding.Create(path, mode: BindingMode.TwoWay);

    public static CompiledBinding Not(Expression<Func<Workspace, bool>> path) =>
        CompiledBinding.Create(path, converter: BoolConverters.Not);

    public static BindingBase SizeResource(string key) => Application.Current!.GetResourceObservable(key).ToBinding();

    public static StackPanel Row(double spacing, params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing };
        row.Children.AddRange(children);
        return row;
    }

    public static TextBlock Label(string text, string style = "label") => new() { Text = text, Classes = { style } };

    public static Glyph SmallIcon(string kind, IBrush? color = null)
    {
        var icon = new Glyph { Kind = kind, Classes = { "small" } };
        if (color != null) icon.Foreground = color;
        return icon;
    }

    public static Button ToolButton(string icon, ICommand command, string tip, bool small = false) => new()
    {
        Classes = { "flat", "tool" }, Command = command, [ToolTip.TipProperty] = tip,
        Content = small ? SmallIcon(icon) : new Glyph { Kind = icon },
    };

    public static Button TreeHeader(string title, string icon, IBrush color, ICommand toggle,
        Expression<Func<Workspace, bool>> open) => new()
    {
        Classes = { "flat", "row" }, Height = 30, Padding = new Thickness(3, 0), Command = toggle,
        Content = Row(7,
            new Glyph { Kind = "Down", Width = 12, Height = 12, Foreground = Palette.Muted, [!Visual.IsVisibleProperty] = Read(open) },
            new Glyph { Kind = "Right", Width = 12, Height = 12, Foreground = Palette.Muted, [!Visual.IsVisibleProperty] = Not(open) },
            SmallIcon(icon, color), Label(title, "section")),
    };
}
