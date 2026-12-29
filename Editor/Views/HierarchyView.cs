using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia;
using Toy3D.Editor.ViewModels;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;

namespace Toy3D.Editor.Views;

public sealed class HierarchyView : WorkspaceView
{
    protected override Control CreateGUI() => new Grid
    {
        RowDefinitions = new("Auto,*,Auto"),
        Children =
        {
            Search(),
            new TextBlock
            {
                [Grid.RowProperty] = 1, Text = "No matching objects", Classes = { "note" },
                [!IsVisibleProperty] = Not(w => w.MatchesFilter), VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14),
            },
            new ScrollViewer
            {
                [Grid.RowProperty] = 1, [!IsVisibleProperty] = Read(w => w.MatchesFilter),
                Content = new StackPanel
                {
                    Margin = new Thickness(8, 2),
                    Children =
                    {
                        TreeHeader("Main Scene", "Scene", Secondary, Scene.ToggleHierarchyCommand, w => w.HierarchyOpen),
                        TriangleRow(),
                    },
                },
            },
            new Border
            {
                [Grid.RowProperty] = 2, BorderBrush = Rule, BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(13, 8),
                Child = new Grid
                {
                    Children =
                    {
                        Label("1 object", "note"),
                        new TextBlock
                        {
                            Text = "1 selected", Classes = { "note" }, HorizontalAlignment = HorizontalAlignment.Right,
                            [!IsVisibleProperty] = Not(w => w.InspectingAsset),
                        },
                    },
                },
            },
        },
    };

    private TextBox Search() => new()
    {
        Classes = { "search" }, PlaceholderText = "Search hierarchy", Margin = new Thickness(10, 10, 10, 6),
        [!TextBox.TextProperty] = Edit(w => w.Filter),
        InnerLeftContent = new Glyph
        {
            Kind = "Search", Classes = { "small" }, Margin = new Thickness(8, 0, 0, 0), Foreground = Muted,
        },
        InnerRightContent = new Button
        {
            Classes = { "flat", "tool" }, Width = 20, Height = 20, Margin = new Thickness(0, 0, 1, 0),
            Command = Scene.ClearFilterCommand, [ToolTip.TipProperty] = "Clear search", Content = SmallIcon("Close"),
            [!IsVisibleProperty] = CompiledBinding.Create((Workspace w) => w.Filter, converter: StringConverters.IsNotNullOrEmpty),
        },
    };

    private Grid TriangleRow()
    {
        var select = new Button
        {
            [Grid.ColumnSpanProperty] = 2, Classes = { "flat", "row" }, Height = 30, Padding = new Thickness(0),
            Command = Scene.SelectTriangleCommand,
            Content = new Grid
            {
                ColumnDefinitions = new("Auto,Auto,*"), Margin = new Thickness(9, 0, 31, 0),
                Children =
                {
                    new Border
                    {
                        BorderThickness = new Thickness(1, 0, 0, 1), BorderBrush = Brush.Parse("#506E7591"),
                        Width = 11, Height = 15, VerticalAlignment = VerticalAlignment.Top,
                    },
                    new Glyph
                    {
                        [Grid.ColumnProperty] = 1, Kind = "Triangle", Width = 16, Height = 16,
                        Margin = new Thickness(8, 0, 8, 0), Foreground = Highlight,
                    },
                    new TextBlock
                    {
                        [Grid.ColumnProperty] = 2, Text = "Triangle", FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    },
                },
            },
        };
        select.BindClass("selected", Not(w => w.InspectingAsset), select);
        return new Grid
        {
            ColumnDefinitions = new("*,Auto"), [!IsVisibleProperty] = Read(w => w.HierarchyOpen),
            Children =
            {
                select,
                new Button
                {
                    [Grid.ColumnProperty] = 1, Classes = { "flat", "tool" },
                    Margin = new Thickness(0, 0, 3, 0), Command = Scene.ToggleVisibilityCommand, [ToolTip.TipProperty] = "Toggle visibility",
                    Content = new Grid
                    {
                        Children =
                        {
                            new Glyph { Classes = { "small" }, Kind = "Eye", [!IsVisibleProperty] = Read(w => w.Visible) },
                            new Glyph { Classes = { "small" }, Kind = "EyeOff", [!IsVisibleProperty] = Not(w => w.Visible) },
                        },
                    },
                },
            },
        };
    }
}
