using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.Input;
using Dock.Avalonia.Controls;
using Dock.Controls.DeferredContentControl;
using Dock.Model.Controls;
using Toy3D.Editor.Views;
using static Toy3D.Editor.Theme.ControlStyles;
using static Toy3D.Editor.Theme.Palette;
using IDockable = Dock.Model.Core.IDockable;

namespace Toy3D.Editor.Theme;

internal static class DockStyles
{
    public static void Apply(Styles styles)
    {
        styles.Add(For(s => s.OfType<ToolChromeControl>(),
            (ToolChromeControl.TemplateProperty, new FuncControlTemplate<ToolChromeControl>(ToolChrome))));
        styles.Add(For(s => s.OfType<ToolChromeControl>().Class(":active").Template().OfType<Grid>().Name("PART_Grip"),
            (Grid.BackgroundProperty, Application.Current!.Resources["DockSurfaceHeaderActiveBrush"]!)));
        styles.Add(For(s => s.OfType<ToolControl>(),
            (ToolControl.HeaderTemplateProperty, new FuncDataTemplate<IDockable>((_, _) => ToolTab()))));
        styles.Add(For(s => Selectors.Or(
                s.OfType<ToolTabStripItem>().Class(":selected").Descendant().OfType<TextBlock>().Class("label"),
                s.OfType<ToolTabStripItem>().Class(":pointerover").Descendant().OfType<TextBlock>().Class("label")),
            (TextBlock.ForegroundProperty, Text)));
        styles.Add(For(s => s.OfType<DocumentControl>(),
            (DocumentControl.CornerRadiusProperty, new CornerRadius(7)), (DocumentControl.ClipToBoundsProperty, true),
            (DocumentControl.HeaderTemplateProperty, new FuncDataTemplate<IDockable>((_, _) => DocumentTab()))));
        styles.Add(For(s => s.OfType<DocumentTabStripItem>().Class(":selected").Template().OfType<Border>().Name("PART_TabBody"),
            (Border.BorderThicknessProperty, new Thickness(0, 0, 0, 2)), (Border.BorderBrushProperty, Accent)));
    }

    private static Control ToolChrome(ToolChromeControl chrome, INameScope scope)
    {
        var grip = new Grid
        {
            Name = "PART_Grip", ColumnDefinitions = new("Auto,*,Auto,Auto,Auto"),
            Children =
            {
                new Glyph
                {
                    Classes = { "small" }, Margin = new Thickness(13, 0, 8, 0), Foreground = Highlight,
                    [!Glyph.KindProperty] = CompiledBinding.Create((IToolDock dock) => dock.ActiveDockable!.Id),
                },
                new TextBlock
                {
                    [Grid.ColumnProperty] = 1, Classes = { "section" }, TextTrimming = TextTrimming.CharacterEllipsis,
                    [!TextBlock.TextProperty] = CompiledBinding.Create((IToolDock dock) => dock.ActiveDockable!.Title),
                },
                new Button
                {
                    [Grid.ColumnProperty] = 2, Name = "PART_MaximizeRestoreButton", Classes = { "flat", "tool" },
                    [!Visual.IsVisibleProperty] = new TemplateBinding(ToolChromeControl.IsFloatingProperty),
                    [ToolTip.TipProperty] = "Maximize or restore", Content = new Glyph { Kind = "Restore" },
                }.RegisterInNameScope(scope),
                new Button
                {
                    [Grid.ColumnProperty] = 3, Name = "PART_CloseButton", Classes = { "flat", "tool" },
                    Command = new RelayCommand<IDockable>(panel => panel?.Factory?.CloseDockable(panel)),
                    [!Button.CommandParameterProperty] = CompiledBinding.Create((IToolDock dock) => dock.ActiveDockable),
                    [!Visual.IsVisibleProperty] = CompiledBinding.Create((IToolDock dock) => dock.ActiveDockable!.CanClose),
                    [ToolTip.TipProperty] = "Close panel", Content = new Glyph { Kind = "Close" },
                }.RegisterInNameScope(scope),
                new Button
                {
                    [Grid.ColumnProperty] = 4, Name = "PART_MenuButton", Classes = { "flat", "tool" },
                    Margin = new Thickness(0, 0, 3, 0), [ToolTip.TipProperty] = "Panel options",
                    [!Button.FlyoutProperty] = new TemplateBinding(ToolChromeControl.ToolFlyoutProperty),
                    Content = new Glyph { Kind = "More" },
                }.RegisterInNameScope(scope),
            },
        }.RegisterInNameScope(scope);
        grip.SetValue(Grid.BackgroundProperty, Header, BindingPriority.Template);

        var content = new Grid
        {
            RowDefinitions = new("Auto,*"),
            Children =
            {
                new Border
                {
                    Name = "PART_Border", Height = PanelHeaderHeight, Child = grip,
                    [!Control.ContextFlyoutProperty] = new TemplateBinding(ToolChromeControl.ToolFlyoutProperty),
                    BorderBrush = Rule, BorderThickness = new Thickness(0, 0, 0, 1),
                }.RegisterInNameScope(scope),
                new DeferredContentPresenter
                {
                    Name = "PART_ContentPresenter", [Grid.RowProperty] = 1,
                    [!DeferredContentPresenter.BackgroundProperty] = new TemplateBinding(ToolChromeControl.BackgroundProperty),
                    [!DeferredContentPresenter.ContentProperty] = new TemplateBinding(ToolChromeControl.ContentProperty),
                    [!DeferredContentPresenter.ContentTemplateProperty] = new TemplateBinding(ToolChromeControl.ContentTemplateProperty),
                }.RegisterInNameScope(scope),
            },
        };
        return new Border { CornerRadius = new CornerRadius(7), ClipToBounds = true, Child = content };
    }

    private static Control ToolTab() => new Border
    {
        Padding = new Thickness(6, 2), BorderThickness = new Thickness(0, 0, 0, 2), BorderBrush = Brushes.Transparent,
        Child = new TextBlock
        {
            Classes = { "label" }, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 210,
            [!TextBlock.TextProperty] = CompiledBinding.Create((IDockable item) => item.Title),
        },
    };

    private static Control DocumentTab() => new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center,
        Children =
        {
            new Glyph
            {
                Classes = { "small" }, Foreground = Highlight,
                [!Glyph.KindProperty] = CompiledBinding.Create((IDockable item) => item.Id),
            },
            new TextBlock
            {
                Classes = { "section" }, [!TextBlock.TextProperty] = CompiledBinding.Create((IDockable item) => item.Title),
            },
        },
    };
}
