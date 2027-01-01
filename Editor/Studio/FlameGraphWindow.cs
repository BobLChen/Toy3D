using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Toy3D.Assets;
using Toy3D.Diagnostics;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;
using static Toy3D.Editor.Studio.StudioUI;

namespace Toy3D.Editor.Studio;

internal sealed class FlameGraphWindow : Window
{
    private readonly StackNode[] _threads;
    private readonly StackPanel _hot = new() { Margin = new(7, 1), Spacing = 2 };
    private readonly ScrollViewer _viewport = new(), _right = new();
    private readonly TextBlock _location = Caption("", Secondary), _share = Caption("", Highlight);
    private readonly TextBlock _function = Caption("", Text), _info = Caption("", Secondary);
    private readonly TextBlock _status = Caption("", Muted);
    private readonly Button _up, _export;
    private readonly TextBox _search;
    private int _thread;
    private StackMetric _metric;
    internal StackProfile Profile { get; }
    internal StackNode FocusNode { get; private set; }
    private StackNode ThreadRoot => _threads[_thread];

    internal FlameGraphWindow(StackProfile profile)
    {
        Profile = profile;
        Title = "Managed Stacks    ·    Toy3D";
        Width = 1140;
        Height = 724;
        MinWidth = 920;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Surface;
        ShowInTaskbar = false;
        Classes.Add("toolDialog");

        _threads = [profile.Root, .. profile.Root.Children.OrderByDescending(n => n.Total(StackMetric.Managed))];
        _thread = Math.Max(0, Array.FindIndex(_threads, n => n.ThreadId == profile.InitiatingThread && n.Total(_metric) > 0));
        FocusNode = ThreadRoot;
        var metric = Choice(["Managed samples", "External samples", "Allocation bytes"], 0,
            i => { _metric = (StackMetric)i; Reset(); });
        metric.Tag = "Stack metric";
        metric.Width = 167;
        var threads = Choice(_threads.Select(n => n.Level == 1 && n.ThreadId == profile.InitiatingThread
            ? $"Editor  ·  {n.ThreadId}" : n.Name).ToArray(), _thread, i => { _thread = i; Reset(); });
        threads.Tag = "Stack thread";
        threads.Width = 161;
        _search = Input("", _ => { }, "Find a function");
        _search.Width = 190;
        _search.MaxLength = 128;
        _search.Tag = "Stack search";
        _search.TextChanged += (_, _) => Refresh();
        _up = ActionButton("Up", () => { if (FocusNode.Parent != null) Zoom(FocusNode.Parent); });
        _export = ActionButton("Export", Export);
        var right = Row(6, _up, ActionButton("Reset", () => Zoom(ThreadRoot)), _export);
        right.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(right, Avalonia.Controls.Dock.Right);
        var selectors = Row(8, Caption($"{profile.Duration.TotalSeconds:F2} s", Green), metric, threads, _search);
        selectors.VerticalAlignment = VerticalAlignment.Center;
        var toolbar = new DockPanel { Children = { right, selectors } };
        var graphHeader = new Grid
        {
            Margin = new(14, 0), ColumnDefinitions = new("*,Auto"), Children = { _location, _share },
        };
        Grid.SetColumn(_share, 1);
        _function.FontFamily = CodeFont;
        _function.TextWrapping = TextWrapping.Wrap;
        _function.MaxLines = 2;
        _function.LineHeight = 17;
        var detail = new Grid
        {
            RowDefinitions = new("38,30"), Margin = new Thickness(15, 4),
            [Grid.RowProperty] = 2, Children = { _function, _info },
        };
        Grid.SetRow(_info, 1);
        Grid.SetRow(_viewport, 1);
        var graph = new Grid
        {
            RowDefinitions = new("40,*,78"), Children = { graphHeader, _viewport, detail },
        };
        _viewport.Background = Inset;
        _right.Content = _hot;
        Grid.SetRow(_right, 1);
        var hotLabel = new Grid
        {
            ColumnDefinitions = new("*,71"), Margin = new(15, 0),
            Children = { Caption("Hottest call sites", Text), Caption("Self", Amber) },
        };
        Grid.SetColumn(hotLabel.Children[1], 1);
        var sidebar = new Grid
        {
            RowDefinitions = new("40,*"), Background = Header, [Grid.ColumnProperty] = 1, Children = { hotLabel, _right },
        };
        var content = new Grid
        {
            ColumnDefinitions = new("*,316"), [Grid.RowProperty] = 1, Children = { graph, sidebar },
        };
        var footer = Strip(_status);
        Grid.SetRow(footer, 2);
        Content = new Grid { Background = Surface, RowDefinitions = new("50,*,36"), Children = { Strip(toolbar), content, footer } };
        KeyDown += (_, e) =>
        {
            if (e.Source is TextBox) return;
            if (e.Key == Key.Escape) Close();
            if (e.Key == Key.Back && _up.IsEnabled) Zoom(FocusNode.Parent!);
        };
        Reset();
    }

    private static Border Strip(Control child) => new()
    {
        Background = Header, Padding = new(12, 0), BorderBrush = Edge, BorderThickness = new(0, 1), Child = child,
    };

    private static TextBlock Caption(string text, IBrush brush) => new()
    {
        Text = text, Foreground = brush, Classes = { "label" }, TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static string Method(string name)
    {
        int args = name.IndexOf('(');
        if (args >= 0) name = name[..args];
        name = name.Replace("..ctor", ".ctor").Replace("..cctor", ".cctor");
        int depth = 0, dots = 0;
        for (int i = name.Length - 1; i >= 0; --i)
        {
            if (name[i] is ']' or '>') ++depth;
            else if (name[i] is '[' or '<') --depth;
            else if (depth == 0 && name[i] == '.' && ++dots == 2) return name[(i + 1)..];
        }
        return name;
    }

    private string Format(long amount) => _metric != StackMetric.AllocatedBytes ? $"{amount:N0}" :
        amount < 1024 ? $"{amount} B" : amount < 1048576 ? $"{amount / 1024.0:F1} KB" : $"{amount / 1048576.0:F2} MB";

    private void Reset()
    {
        var n = ThreadRoot;
        long total = n.Total(_metric);
        // Skip a dominant entry path to expose the first meaningful split. Reset reveals its callers.
        while (total > 0 && n.Level > 0 && n.Children.FirstOrDefault(c => c.Total(_metric) > total * 0.92) is { } hot)
            n = hot;
        Zoom(n);
    }

    private void Zoom(StackNode node)
    {
        FocusNode = node;
        Refresh();
    }

    private void Describe(StackNode node)
    {
        long total = node.Total(_metric), all = ThreadRoot.Total(_metric);
        _function.Text = node.Name;
        ToolTip.SetTip(_function, node.Name);
        string scope = node.Level == 0 ? "All threads" : $"Thread {node.ThreadId}";
        _info.Text = $"Inclusive   {Format(total)}      ·      Self   {Format(node.Self(_metric))}      ·      " +
            $"{100.0 * total / Math.Max(1, all):F2}% of selection      ·      {scope}";
    }

    private void Refresh()
    {
        var row = FocusNode;
        _up.IsEnabled = row != ThreadRoot;
        _location.Text = row.Parent == null ? row.Name : $"{Method(row.Parent.Name)}   ›   {Method(row.Name)}";
        _share.Text = $"{Format(row.Total(_metric))}   /   {Format(ThreadRoot.Total(_metric))}";
        string query = _search.Text?.Trim() ?? "";
        bool Match(StackNode n) => n.Name.Contains(query, StringComparison.OrdinalIgnoreCase);
        _viewport.Content = row.Total(_metric) == 0
            ? new TextBlock { Text = "No samples for this thread and metric.", Margin = new(17), Foreground = Secondary }
            : new FlameView(this, row, _metric, query);
        _viewport.Offset = default;
        _hot.Children.Clear();
        var visible = Descendants(row).Where(n => n.Total(_metric) > 0 && Match(n) && n.Level > 1);
        foreach (var node in visible.Where(n => query.Length > 0 || n.Self(_metric) > 0)
                     .OrderByDescending(n => n.Self(_metric)).ThenByDescending(n => n.Total(_metric)).Take(48))
        {
            var name = Caption(Method(node.Name), Text);
            var amount = Caption(Format(node.Self(_metric)), Amber);
            amount.FontFamily = CodeFont;
            amount.HorizontalAlignment = HorizontalAlignment.Right;
            var pair = new Grid { ColumnDefinitions = new("*,78"), Children = { name, amount } };
            Grid.SetColumn(amount, 1);
            var button = new Button
            {
                Classes = { "flat" }, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Height = 28,
                Padding = new Thickness(8, 0), Content = pair, Tag = node,
            };
            ToolTip.SetTip(button, node.Name);
            button.PointerEntered += (_, _) => Describe(node);
            button.Click += (_, _) =>
            {
                Zoom(node.Parent == null || node == row ? node : node.Parent);
                Describe(node);
            };
            _hot.Children.Add(button);
        }
        if (_hot.Children.Count == 0) _hot.Children.Add(Caption("No matching call sites", Muted));
        _right.Offset = default;
        string mode = _metric switch
        {
            StackMetric.Managed => "Managed stack samples. Width shows sample count.",
            StackMetric.External => "Outside managed code. Includes native calls and waits.",
            _ => "Estimated allocation volume from GC ticks. Includes freed objects.",
        };
        _status.Text = $"{mode}    ·    Lost {Profile.LostEvents:N0}    ·    Missing stacks {Profile.NoStack:N0}    ·    " +
            $"Truncated {Profile.Truncated:N0}    ·    Dropped {Profile.Dropped:N0}";
        Describe(row);

        static IEnumerable<StackNode> Descendants(StackNode root)
        {
            var open = new Stack<StackNode>();
            open.Push(root);
            while (open.TryPop(out var n))
            {
                yield return n;
                foreach (var child in n.Children) open.Push(child);
            }
        }
    }

    private async void Export()
    {
        if (!_export.IsEnabled) return;
        _export.IsEnabled = false;
        try
        {
            using var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export managed call stacks", ShowOverwritePrompt = true, DefaultExtension = "json",
                SuggestedFileName = $"stacks-{DateTime.Now:yyyyMMdd-HHmmss}.json",
                FileTypeChoices = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }],
            });
            if (file?.TryGetLocalPath() is not { } path) return;
            _status.Text = "Saving call stacks…";
            await ExportAsync(path, overwrite: true);
            _status.Text = "Saved all thread stacks.";
        }
        catch (Exception error) { _status.Text = error.Message; }
        finally { _export.IsEnabled = true; }
    }

    internal Task ExportAsync(string path, bool overwrite)
    {
        if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Select a .json file.");
        var profile = Profile;
        return Task.Run(() => ProjectPaths.WriteAtomic(path, profile.Export, overwrite));
    }

    private sealed class FlameView : Control
    {
        private const int RowHeight = 22;
        private static readonly IBrush[] Colors = new[] { "#4B427A", "#3E6585", "#2B6966", "#825373",
            "#504F90", "#3D557B", "#715790", "#396579" }.Select(Brush.Parse).ToArray();
        private static readonly IBrush Match = Brush.Parse("#9C632D");
        private static readonly Typeface Face = new(EditorFont);
        private readonly record struct Box(StackNode Node, double Left, double Fraction, int Row, string Label, IBrush Fill);
        private readonly List<Box> _boxes = [];
        private readonly FlameGraphWindow _host;
        private StackNode? _hover;

        public FlameView(FlameGraphWindow host, StackNode root, StackMetric metric, string query)
        {
            _host = host;
            Tag = "Flame graph";
            ClipToBounds = true;
            double total = root.Total(metric);
            int levels = 0;
            LayoutNode(root, 0, 0);
            Height = levels * RowHeight + 12;
            ToolTip.SetTip(this, "Click to zoom into a stack. Right-click to go up one level.");

            void LayoutNode(StackNode node, double x, int level)
            {
                double width = node.Total(metric) / total;
                if (width < 0.0001) return;
                levels = Math.Max(levels, level + 1);
                string name = Method(node.Name);
                int hash = 0;
                foreach (char c in name) hash = unchecked(hash * 31 + c);
                bool match = query.Length > 0 && node.Name.Contains(query, StringComparison.OrdinalIgnoreCase);
                var fill = match ? Match : Colors[(int)((uint)hash % Colors.Length)];
                _boxes.Add(new(node, x, width, level, name, fill));
                foreach (var child in node.Children.OrderByDescending(c => c.Total(metric)))
                {
                    LayoutNode(child, x, level + 1);
                    x += child.Total(metric) / total;
                }
            }
        }

        private Rect BoundsOf(Box b) => new(6 + (Bounds.Width - 12) * b.Left, 6 + RowHeight * b.Row,
            Math.Max(0, (Bounds.Width - 12) * b.Fraction - 0.8), RowHeight - 1.4);

        private StackNode? Hit(Point p)
        {
            foreach (var box in _boxes)
                if (BoundsOf(box).Contains(p)) return box.Node;
            return null;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            var next = Hit(e.GetPosition(this));
            if (next == _hover) return;
            _hover = next;
            _host.Describe(next ?? _host.FocusNode);
            InvalidateVisual();
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            var mouse = e.GetCurrentPoint(this);
            if (mouse.Properties.IsRightButtonPressed && _host._up.IsEnabled) _host.Zoom(_host.FocusNode.Parent!);
            else if (mouse.Properties.IsLeftButtonPressed && Hit(mouse.Position) is { } node) _host.Zoom(node);
            e.Handled = true;
        }

        public override void Render(DrawingContext c)
        {
            foreach (var box in _boxes)
            {
                var rect = BoundsOf(box);
                if (rect.Width <= 0) continue;
                c.FillRectangle(box.Fill, rect, (float)Math.Min(2, rect.Width / 2));
                if (_hover == box.Node) c.DrawRectangle(null, new Pen(Highlight, 1.2), rect, 2, 2);
                if (rect.Width < 30) continue;
                var text = new FormattedText(box.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 11, Text)
                {
                    MaxTextWidth = rect.Width - 9, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
                };
                c.DrawText(text, new(rect.Left + 5, rect.Center.Y - text.Height / 2));
            }
        }
    }
}
