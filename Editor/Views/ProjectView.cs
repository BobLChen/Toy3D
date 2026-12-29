using Avalonia.Controls.Templates;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia;
using Toy3D.Editor.ViewModels;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;

namespace Toy3D.Editor.Views;

public sealed class ProjectView : WorkspaceView
{
    protected override Control CreateGUI() => new ScrollViewer
    {
        Content = new StackPanel
        {
            Margin = new Thickness(4, 3),
            Children =
            {
                TreeHeader("resources", "Project", Amber, Scene.ToggleResourcesCommand, w => w.ResourcesOpen),
                new Grid
                {
                    [!IsVisibleProperty] = Read(w => w.ResourcesOpen),
                    Children =
                    {
                        new Border
                        {
                            Width = 1, Margin = new Thickness(9, 0, 0, 11),
                            HorizontalAlignment = HorizontalAlignment.Left, Background = Edge,
                        },
                        new ItemsControl
                        {
                            ItemsSource = Scene.Assets, Margin = new Thickness(14, 0, 0, 0),
                            ItemTemplate = new FuncDataTemplate<ProjectAsset>((asset, _) => AssetRow(asset)),
                        },
                    },
                },
            },
        },
    };

    private Button AssetRow(ProjectAsset asset)
    {
        var button = new Button
        {
            Classes = { "flat", "row" }, Padding = new Thickness(6, 0, 1, 0),
            Command = Scene.InspectCommand, CommandParameter = asset.Name, [ToolTip.TipProperty] = asset.Name,
            Content = new Grid
            {
                ColumnDefinitions = new("Auto,*"),
                Children =
                {
                    new Glyph { Kind = asset.Icon, Classes = { "small" }, Margin = new Thickness(0, 0, 5, 0) },
                    new TextBlock
                    {
                        [Grid.ColumnProperty] = 1, Text = asset.Name, TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                },
            },
        };
        button.BindClass("selected", CompiledBinding.Create((ProjectAsset item) => item.Selected), button);
        return button;
    }
}
