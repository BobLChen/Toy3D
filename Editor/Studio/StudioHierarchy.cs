using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Toy3D.Editor.Views;
using Toy3D.Scenes;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;
using static Toy3D.Editor.Studio.StudioUI;

namespace Toy3D.Editor.Studio;

internal sealed class StudioHierarchy : StudioPanel
{
    public static readonly string[] Kinds = ["Empty", "Cube", "Sphere", "Plane", "Quad", "Triangle", "Camera", "Directional Light"];
    private Point _start;
    private Guid? _source;
    private bool _dragging;
    private Border? _target;

    protected override Control CreateGUI()
    {
        var search = new TextBox
        {
            Classes = { "search" }, PlaceholderText = "Find objects", Text = Studio.Filter,
            Margin = new Thickness(8, 6, 4, 6), MinWidth = 0,
        };
        var add = IconButton("Plus", "Create object", () => { });
        add.IsEnabled = !Scene.Playing;
        Menu(add, Kinds.Select(kind => Item(kind, () => Studio.Create(kind))));
        add.VerticalAlignment = VerticalAlignment.Center;
        add.Margin = new Thickness(0, 0, 7, 0);
        Grid.SetColumn(add, 1);
        var rows = new StackPanel { Spacing = 1, Margin = new Thickness(5, 0, 5, 6) };
        var scroll = new ScrollViewer { Content = rows, [Grid.RowProperty] = 1 };
        scroll.ScrollChanged += (_, _) => _offset = scroll.Offset;
        scroll.Loaded += (_, _) => scroll.Offset = _offset;
        search.TextChanged += (_, _) =>
        {
            if (Studio.Filter == search.Text) return;
            Studio.Filter = search.Text ?? "";
            Populate(rows);
        };
        Populate(rows);
        return new Grid
        {
            RowDefinitions = new("Auto,*"),
            Children = { new Grid { ColumnDefinitions = new("*,Auto"), Children = { search, add } }, scroll },
        };
    }

    private Vector _offset;

    private void Populate(StackPanel rows)
    {
        rows.Children.Clear();
        var title = new Border
        {
            Tag = Guid.Empty, Height = 30, Background = Brushes.Transparent, Padding = new Thickness(7, 0),
            Child = Row(7, SmallIcon("Hierarchy", Highlight), Label(Studio.Name, "section")),
            [ToolTip.TipProperty] = "Drop here to move to the scene root",
        };
        title.PointerPressed += (_, _) => Studio.Select(null);
        rows.Children.Add(title);
        if (!string.IsNullOrWhiteSpace(Studio.Filter))
        {
            foreach (var node in Studio.World.Nodes.Where(n => n.Name.Contains(Studio.Filter, StringComparison.OrdinalIgnoreCase)))
                AddRow(node, 0, false);
        }
        else
        {
            foreach (var node in Studio.World.Nodes)
                if (node.Parent == null) AddRow(node, 0, true);
        }

        void AddRow(GameObject node, int depth, bool expand)
        {
            bool selected = Studio.Document.Selection.Contains(node.Id);
            bool hasChildren = expand && !node.Children.IsEmpty;
            bool collapsed = Studio.Collapsed.Contains(node.Id);
            var line = new Grid { ColumnDefinitions = new("19,21,*,26") };
            if (hasChildren)
                line.Children.Add(IconButton(collapsed ? "Right" : "Down", "Toggle children", () =>
                {
                    if (collapsed) Studio.Collapsed.Remove(node.Id);
                    else Studio.Collapsed.Add(node.Id);
                    Studio.Refresh();
                }));
            var glyph = SmallIcon(node.Get<Camera>() != null ? "Camera" : node.Get<DirectionalLight>() != null ? "Bolt" :
                node.Get<MeshFilter>() != null ? "Scene" : "Hierarchy", node.Get<DirectionalLight>() != null ? Amber : Highlight);
            Grid.SetColumn(glyph, 1);
            var name = new TextBlock
            {
                Text = node.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = selected ? Text : Secondary, Margin = new Thickness(4, 0),
                [Grid.ColumnProperty] = 2, Opacity = node.ActiveInHierarchy ? 1 : 0.55,
            };
            var eye = IconButton(node.Active ? "Eye" : "EyeOff", "Toggle visibility",
                () => Studio.Edit(_ => node.Active = !node.Active));
            eye.IsEnabled = !Scene.Playing;
            Grid.SetColumn(eye, 3);
            line.Children.AddRange([glyph, name, eye]);
            var row = new Border
            {
                Tag = node.Id, CornerRadius = new CornerRadius(5), Child = line, Height = 28,
                Padding = new Thickness(Math.Min(depth * 13, 104) + 2, 0, 3, 0),
                Background = selected ? Selected : Brushes.Transparent, BorderThickness = new Thickness(1),
            };
            row.PointerEntered += (_, _) => { if (!selected) row.Background = Hover; };
            row.PointerExited += (_, _) => { if (!selected) row.Background = Brushes.Transparent; };
            row.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
                if (e.ClickCount == 2) { Studio.Select(node.Id); Studio.Focus(); return; }
                _start = e.GetPosition(this);
                _source = node.Id;
                e.Pointer.Capture(row);
                e.Handled = true;
            };
            row.PointerMoved += (_, e) =>
            {
                var point = e.GetPosition(this);
                if (_source != node.Id || Scene.Playing || ((Vector)(point - _start)).Length < 5) return;
                _dragging = true;
                var hit = this.InputHitTest(point) as Visual;
                var target = hit?.GetSelfAndVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Tag is Guid);
                if (_target != null) _target.BorderBrush = null;
                _target = target;
                if (_target != null) _target.BorderBrush = Accent;
            };
            row.PointerReleased += (_, e) =>
            {
                if (_source != node.Id) return;
                if (_dragging && _target?.Tag is Guid parent)
                {
                    if (!selected) Studio.Select(node.Id);
                    Studio.Reparent(parent == Guid.Empty ? null : parent);
                }
                else if (!_dragging) Studio.Select(node.Id, (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) != 0);
                EndDrag();
                e.Pointer.Capture(null);
                e.Handled = true;
            };
            row.PointerCaptureLost += (_, _) => EndDrag();
            rows.Children.Add(row);
            if (hasChildren && !collapsed)
                foreach (var child in node.Children) AddRow(child, depth + 1, true);
        }
    }

    private void EndDrag()
    {
        if (_target != null) _target.BorderBrush = null;
        _target = null;
        _source = null;
        _dragging = false;
    }
}
