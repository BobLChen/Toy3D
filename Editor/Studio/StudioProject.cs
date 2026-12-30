using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Toy3D.Assets;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;
using static Toy3D.Editor.Studio.StudioUI;

namespace Toy3D.Editor.Studio;

internal sealed class StudioProject : StudioPanel
{
    private static readonly Cursor CopyCursor = new(StandardCursorType.DragCopy);
    private readonly HashSet<string> _closed = [];
    private Vector _offset;

    protected override Control CreateGUI()
    {
        if (Studio.Project == null)
            return new StackPanel
            {
                Spacing = 10, Margin = new Thickness(13),
                Children =
                {
                    Note("Open a project to import textures, models and shaders."),
                    ActionButton("New project", () => Window(this).ChooseProject(true), "Plus"),
                    ActionButton("Open project", () => Window(this).ChooseProject(false), "Project"),
                },
            };
        var search = new TextBox
        {
            Classes = { "search" }, PlaceholderText = "Find assets", Text = Studio.Search,
            Margin = new Thickness(8, 6, 4, 6), MinWidth = 0,
        };
        var actions = Row(1, IconButton("Tiles", "New material map", () => TextureGraphWindow.Open(this, Studio)),
            IconButton("Code", "New shader graph", () => ShaderGraphWindow.Open(this, Studio)),
            IconButton("Plus", "Import assets", () => Window(this).ImportAssets()),
            IconButton("Reset", "Refresh assets", () => Studio.Guard(Studio.Rebuild)));
        actions.VerticalAlignment = VerticalAlignment.Center;
        actions.Margin = new Thickness(0, 0, 6, 0);
        Grid.SetColumn(actions, 1);
        var rows = new StackPanel { Spacing = 1, Margin = new Thickness(5, 0, 5, 6) };
        var scroll = new ScrollViewer { Content = rows, [Grid.RowProperty] = 1 };
        scroll.ScrollChanged += (_, _) => _offset = scroll.Offset;
        scroll.Loaded += (_, _) => scroll.Offset = _offset;
        search.TextChanged += (_, _) =>
        {
            if (Studio.Search == search.Text) return;
            Studio.Search = search.Text ?? "";
            Populate(rows);
        };
        Populate(rows);
        return new Grid
        {
            RowDefinitions = new("Auto,*"),
            Children = { new Grid { ColumnDefinitions = new("*,Auto"), Children = { search, actions } }, scroll },
        };
    }

    private void Populate(StackPanel rows)
    {
        rows.Children.Clear();
        var filtered = Studio.Assets.Catalog.Entries.Where(a => a.Path.Contains(Studio.Search, StringComparison.OrdinalIgnoreCase));
        foreach (var folder in filtered.GroupBy(a => Path.GetDirectoryName(a.Path) ?? "")
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            string key = folder.Key;
            var expanded = Studio.Search.Length > 0 || !_closed.Contains(key);
            var heading = new Button
            {
                Classes = { "flat", "row" }, Padding = new Thickness(4, 0), Height = 28,
                Content = Row(5, SmallIcon(expanded ? "Down" : "Right"), SmallIcon("Project", Amber),
                    Label(key.Length == 0 ? "Assets" : key.Replace('\\', '/'), "section")),
            };
            heading.Click += (_, _) =>
            {
                if (!_closed.Add(key)) _closed.Remove(key);
                Populate(rows);
            };
            rows.Children.Add(heading);
            if (expanded) foreach (var asset in folder) rows.Children.Add(AssetRow(asset));
        }
        if (rows.Children.Count == 0) rows.Children.Add(Note("No assets found."));
    }

    private Border AssetRow(AssetRecord asset)
    {
        var (kind, color) = asset.Kind switch
        {
            AssetKind.Shader or AssetKind.Include => ("Code", Purple),
            AssetKind.Model or AssetKind.ModelScene or AssetKind.Prefab => ("Scene", Green),
            AssetKind.Material or AssetKind.ModelMaterial => ("Renderer", Purple),
            AssetKind.Texture => ("Tiles", Amber),
            AssetKind.Scene => ("Hierarchy", Highlight),
            _ => ("Json", Muted),
        };
        bool selected = Studio.Inspected?.Id == asset.Id;
        var icon = SmallIcon(kind, color);
        DockPanel.SetDock(icon, Avalonia.Controls.Dock.Left);
        var row = new Border
        {
            Background = selected ? Selected : Brushes.Transparent, CornerRadius = new CornerRadius(5),
            Height = 27, Padding = new Thickness(25, 0, 6, 0), [ToolTip.TipProperty] = asset.Path,
            Child = new DockPanel
            {
                Children =
                {
                    icon,
                    new TextBlock
                    {
                        Text = Path.GetFileName(asset.Path), TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 0), Foreground = Secondary,
                    },
                },
            },
        };
        row.PointerEntered += (_, _) => { if (!selected) row.Background = Hover; };
        row.PointerExited += (_, _) => { if (!selected) row.Background = Brushes.Transparent; };
        Point? start = null;
        row.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2)
            {
                if (asset.Kind == AssetKind.Scene) Window(this).OpenStudioScene(Studio.Source(asset.Path));
                else if (asset.Kind is AssetKind.Model or AssetKind.ModelScene or AssetKind.ModelMaterial or
                    AssetKind.Material or AssetKind.Prefab or AssetKind.Shader or AssetKind.Texture or AssetKind.Audio or AssetKind.Animation) Studio.Use(asset);
                else Studio.Inspect(asset);
                return;
            }
            start = e.GetPosition(this);
            e.Pointer.Capture(row);
            e.Handled = true;
        };
        row.PointerMoved += (_, e) =>
        {
            if (start.HasValue && ((Vector)(e.GetPosition(this) - start.Value)).Length >= 5)
                row.Cursor = CopyCursor;
        };
        row.PointerReleased += (_, e) =>
        {
            if (!start.HasValue) return;
            var top = TopLevel.GetTopLevel(this)!;
            var hit = top.InputHitTest(e.GetPosition(top)) as Visual;
            if (((Vector)(e.GetPosition(this) - start.Value)).Length >= 5 &&
                hit?.GetSelfAndVisualAncestors().OfType<StudioOverlay>().Any() == true)
                Studio.Use(asset);
            else Studio.Inspect(asset);
            e.Pointer.Capture(null);
            e.Handled = true;
        };
        row.PointerCaptureLost += (_, _) => { start = null; row.Cursor = null; };
        return row;
    }
}
