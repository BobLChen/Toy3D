using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Toy3D.Editor.ViewModels;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;

namespace Toy3D.Editor.Views;

public sealed class ProjectView : WorkspaceView
{
    private bool? _preferTiles;

    protected override Control CreateGUI()
    {
        var browser = new ScrollViewer { [Grid.RowProperty] = 1, [!IsVisibleProperty] = Read(w => w.ResourcesOpen) };
        var tiles = ViewButton("Tiles", "Show thumbnails", 1);
        var list = ViewButton("List", "Show list", 2);
        bool? showingTiles = null;
        tiles.Click += (_, _) => { _preferTiles = true; Display(true); };
        list.Click += (_, _) => { _preferTiles = false; Display(false); };
        var panel = new Grid
        {
            RowDefinitions = new("Auto,*"),
            Children =
            {
                new Grid
                {
                    ColumnDefinitions = new("*,Auto,Auto"), Margin = new Thickness(7, 5),
                    Children =
                    {
                        TreeHeader("resources", "Project", Amber, Scene.ToggleResourcesCommand, w => w.ResourcesOpen),
                        tiles, list,
                    },
                },
                browser,
            },
        };

        panel.SizeChanged += (_, e) => Display(_preferTiles ?? (e.NewSize.Width >= 206 && e.NewSize.Height >= 250));
        Display(_preferTiles ?? true);
        return panel;

        void Display(bool useTiles)
        {
            if (showingTiles == useTiles) return;
            showingTiles = useTiles;
            tiles.Classes.Set("selected", useTiles);
            list.Classes.Set("selected", !useTiles);
            var files = new ItemsControl
            {
                ItemsSource = Scene.Assets, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(7, 0, 7, 7),
                ItemTemplate = new FuncDataTemplate<ProjectAsset>((asset, _) => AssetButton(asset, useTiles)),
            };
            if (useTiles)
            {
                files.ItemsPanel = new FuncTemplate<Avalonia.Controls.Panel?>(() =>
                {
                    var grid = new UniformGrid { Columns = 2, VerticalAlignment = VerticalAlignment.Top };
                    grid.SizeChanged += (_, e) => grid.Columns = Math.Max(1, (int)(e.NewSize.Width / 94));
                    return grid;
                });
            }
            browser.Content = files;
        }
    }

    private static Button ViewButton(string icon, string tip, int column) => new()
    {
        [Grid.ColumnProperty] = column, Classes = { "flat", "tool" }, Name = icon + "View",
        Content = SmallIcon(icon), [ToolTip.TipProperty] = tip, Width = 24, Height = 24,
    };

    private Button AssetButton(ProjectAsset asset, bool tile)
    {
        var label = new TextBlock
        {
            Text = asset.Name, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.Wrap,
            MaxLines = 2, VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = tile ? TextAlignment.Center : TextAlignment.Left,
        };
        var button = new Button
        {
            Classes = { "flat", "row" }, Command = Scene.InspectCommand, CommandParameter = asset.Name,
            Margin = tile ? new Thickness(3) : new Thickness(0, 1),
            Height = tile ? 114 : double.NaN, MinHeight = 28, CornerRadius = new CornerRadius(7),
            Padding = tile ? new Thickness(2, 2, 2, 0) : new Thickness(5, 3),
            BorderThickness = new Thickness(1), BorderBrush = tile ? Rule : Brushes.Transparent,
            Background = tile ? Raised : Brushes.Transparent, [ToolTip.TipProperty] = asset.Name,
        };
        if (tile)
        {
            Grid.SetRow(label, 1);
            button.Content = new Grid
            {
                RowDefinitions = new("76,*"), Children = { AssetThumbnail(asset.Icon, 76), label },
            };
            button.VerticalContentAlignment = VerticalAlignment.Stretch;
        }
        else
        {
            Grid.SetColumn(label, 1);
            button.Content = new Grid
            {
                ColumnDefinitions = new("Auto,*"), ColumnSpacing = 5, Children = { SmallIcon(asset.Icon), label },
            };
        }
        button.BindClass("selected", CompiledBinding.Create((ProjectAsset item) => item.Selected), button);
        button.Classes.Add("asset");
        return button;
    }
}
