using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Toy3D.Rendering;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;
using static Toy3D.Editor.Studio.StudioUI;

namespace Toy3D.Editor.Studio;

internal sealed class RenderGraphWindow : Avalonia.Controls.Window
{
    private readonly RenderGraphProfile[] _graphs;
    private readonly StackPanel _passes = new() { Margin = new(7, 2), Spacing = 2 };
    private readonly StackPanel _detail = new() { Margin = new(14, 9), Spacing = 6 };
    private readonly TextBlock _format = Caption("", Secondary);
    private readonly TextBlock _summary = Caption("", Secondary);
    private readonly ScrollViewer _grid = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly ScrollViewer _properties = new();
    private readonly Button _previous, _next;
    private int _camera;
    internal int Pass { get; private set; }
    private RenderGraphInfo Plan => _graphs[_camera].Graph;
    private static readonly IBrush Read = Brush.Parse("#74BDF4");

    internal RenderGraphWindow(FrameHistory.Sample sample)
    {
        _graphs = sample.Graphs;
        Title = "Render Graph    ·    Toy3D";
        Width = 1110;
        Height = 668;
        MinWidth = 860;
        MinHeight = 544;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Surface;
        ShowInTaskbar = false;
        Classes.Add("toolDialog");

        var cameras = Choice(_graphs.Select((g, i) => i > 0 ? $"View {i}" :
            g.Graph.Composite ? "Composite" : "Main view").ToArray(), 0, Bind);
        cameras.IsEnabled = _graphs.Length > 1;
        cameras.Width = 120;
        _previous = ActionButton("‹", () => Select(Pass - 1));
        _next = ActionButton("›", () => Select(Pass + 1));
        var controls = Row(6, _format, cameras, _previous, _next);
        controls.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(controls, Avalonia.Controls.Dock.Right);
        var totals = Row(17, Caption($"Frame #{sample.Id}", Text, true),
            Caption($"CPU {sample.Cpu:F2} ms", Highlight), Caption(sample.Gpu is { } gpu ? $"GPU {gpu:F2} ms" : "GPU —", Green),
            Caption($"{sample.Draws:N0} draws", Secondary));
        var toolbar = Strip(new DockPanel { Children = { controls, totals } });
        var events = new Grid
        {
            RowDefinitions = new("37,*,36"), Background = Inset,
            Children =
            {
                new Border { Margin = new(12, 0), Child = PassRow("Execution order", "CPU ms", "GPU ms", Muted) },
                new ScrollViewer { [Grid.RowProperty] = 1, Content = _passes },
                new Border { [Grid.RowProperty] = 2, Margin = new(14, 0), Child = _summary },
            },
        };
        var legend = Row(14, Caption("Resource lifetime", Text, true), KeyLabel(Highlight, "Write"),
            KeyLabel(Read, "Read"), KeyLabel(Amber, "Load + store"));
        legend.Margin = new(14, 0);
        _grid.ScrollChanged += (_, _) =>
        {
            if (_grid.Content is Lifetimes matrix)
            {
                matrix.Offset = _grid.Offset;
                matrix.InvalidateVisual();
            }
        };
        _properties.Content = _detail;
        var right = new Grid
        {
            [Grid.ColumnProperty] = 1, RowDefinitions = new("37,*,1,220"),
            Children = { legend, _grid, new Border { [Grid.RowProperty] = 2, Background = Edge }, _properties },
        };
        Grid.SetRow(_grid, 1);
        Grid.SetRow(_properties, 3);
        var content = new Grid
        {
            [Grid.RowProperty] = 1, ColumnDefinitions = new("326,*"),
            Children = { events, right },
        };
        var foot = Strip(Caption("Select a column or use ← → to step through passes.    S0, S1… identify reusable slots.    — denotes external resources.", Muted));
        Grid.SetRow(foot, 2);
        Content = new Grid { Background = Surface, RowDefinitions = new("48,*,34"), Children = { toolbar, content, foot } };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (cameras.IsDropDownOpen) return;
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.Left) Select(Pass - 1);
            else if (e.Key == Key.Right) Select(Pass + 1);
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        Opened += (_, _) => Select(Pass);
        Bind(0);
    }

    private static Border Strip(Control child) => new()
    {
        Background = Header, BorderBrush = Rule, BorderThickness = new(0, 1), Padding = new(14, 0), Child = child,
    };

    private static StackPanel KeyLabel(IBrush color, string label) => Row(6,
        new Border { Width = 9, Height = 9, Background = color, CornerRadius = new(2) }, Caption(label, Secondary));

    private static TextBlock Caption(string text, IBrush color, bool strong = false) => new()
    {
        Text = text, Classes = { "label" }, Foreground = color, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = strong ? FontWeight.SemiBold : FontWeight.Normal,
    };

    private static Grid PassRow(string title, string cpu, string gpu, IBrush? color = null)
    {
        var row = new Grid { ColumnDefinitions = new("*,66,66") };
        row.Children.Add(Caption(title, color ?? Text));
        foreach (var value in new[] { (cpu, Highlight), (gpu, Green) })
        {
            var text = Caption(value.Item1, color ?? value.Item2);
            text.FontFamily = CodeFont;
            text.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(text, row.Children.Count);
            row.Children.Add(text);
        }
        return row;
    }

    private void Bind(int camera)
    {
        _camera = camera;
        var plan = Plan;
        string path = plan.Composite ? "Split" : plan.History ? "History" : plan.Path.ToString();
        _format.Text = $"{path}   ·   {plan.Width} × {plan.Height}   ·   {plan.Format}    ";
        _passes.Children.Clear();
        var samples = _graphs[camera].Timings.Span;
        int slow = 0;
        double peak = -1;
        for (int i = 0; i < samples.Length; i++)
        {
            var t = samples[i];
            double ms = t.GpuMilliseconds ?? t.CpuMilliseconds;
            if (ms > peak) { slow = i; peak = ms; }
            var button = new Button
            {
                Content = PassRow($"{i + 1:00}    {t.Name}", $"{t.CpuMilliseconds:F3}", t.GpuMilliseconds?.ToString("F3") ?? "—"),
                Tag = i, Classes = { "flat" }, Height = 31, Padding = new(7, 0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Stretch,
                [ToolTip.TipProperty] = t.Name,
            };
            button.Click += (_, _) => Select((int)button.Tag);
            _passes.Children.Add(button);
        }
        var matrix = new Lifetimes(plan.Passes, Select);
        _grid.Content = matrix;
        _grid.Offset = default;
        _summary.Text = $"{samples.Length} passes   ·   {matrix.ResourceCount} resources   ·   {matrix.Slots} slots";
        Select(slow);
    }

    private void Select(int index)
    {
        if ((uint)index >= Plan.Passes.Count) return;
        Pass = index;
        _previous.IsEnabled = index > 0;
        _next.IsEnabled = index + 1 < Plan.Passes.Count;
        for (int i = 0; i < _passes.Children.Count; i++)
            ((Button)_passes.Children[i]).Background = i == index ? Selected : Brushes.Transparent;
        _passes.Children[index].BringIntoView();
        var matrix = (Lifetimes)_grid.Content!;
        matrix.Active = index;
        matrix.InvalidateVisual();
        double x = matrix.Start(index);
        double width = _grid.Viewport.Width;
        if (width > matrix.Start(0) &&
            (x < _grid.Offset.X + matrix.Start(0) || matrix.Start(index + 1) > _grid.Offset.X + width))
            _grid.Offset = new(Math.Max(0, x - (width + matrix.Start(0)) / 2), _grid.Offset.Y);

        var step = Plan.Passes[index];
        var timing = _graphs[_camera].Timings.Span[index];
        _detail.Children.Clear();
        _properties.Offset = default;
        _detail.Children.Add(Caption($"{index + 1:00}    {step.Name}     ·     {timing.ThreadAllocatedBytes:N0} B allocated on recording thread", Text, true));
        var dependencies = new WrapPanel();
        dependencies.Children.Add(Caption(step.Dependencies.Count == 0 ? "No upstream passes" : "Depends on    ", Muted));
        foreach (int other in step.Dependencies)
        {
            var link = ActionButton($"{other + 1:00}   {Plan.Passes[other].Name}", () => Select(other));
            link.Foreground = Highlight;
            link.Tag = $"Dependency {other}";
            dependencies.Children.Add(link);
        }
        _detail.Children.Add(dependencies);
        foreach (var use in step.Uses)
        {
            var change = step.Transitions.FirstOrDefault(t => t.Name == use.Name);
            var row = new Grid { ColumnDefinitions = new("180,*,18,*") };
            var resource = Caption(use.Name, Secondary);
            ToolTip.SetTip(resource, use.Name);
            row.Children.Add(resource);
            row.Children.Add(Caption(change.Name == null ? "Unchanged" : change.From.ToString(), Muted));
            row.Children.Add(Caption("→", Muted));
            row.Children.Add(Caption(use.State.ToString(), AccessColor(use.State)));
            for (int i = 1; i < row.Children.Count; ++i) Grid.SetColumn(row.Children[i], i);
            _detail.Children.Add(row);
        }
        if (step.Techniques.Count > 0)
            _detail.Children.Add(Note("Supported techniques    " + string.Join("   ·   ", step.Techniques)));
    }

    private static IBrush AccessColor(ResourceState state) => state switch
    {
        ResourceState.ColorLoad => Amber,
        ResourceState.TransferDestination or ResourceState.Color or ResourceState.Depth or ResourceState.StorageWrite => Highlight,
        _ => Read,
    };

    private sealed class Lifetimes : Control
    {
        private const int Left = 207, Top = 30, HeightPerRow = 28;
        private readonly int _count;
        private readonly List<(string Name, int Slot, List<(int Pass, ResourceState State)> Uses)> _rows = [];
        public int ResourceCount => _rows.Count;
        public int Slots { get; }
        public int Active { get; set; }
        public Vector Offset { get; set; }
        private int Minimum => _count < 100 ? 21 : 28;
        private double Step => Math.Clamp((Bounds.Width - Left - 14) / _count, Minimum, 94);
        public double Start(int index) => Left + Step * index;

        public Lifetimes(IReadOnlyList<RenderPassPlan> passes, Action<int> select)
        {
            Tag = "Lifetimes";
            _count = passes.Count;
            Dictionary<string, int> lookup = [];
            for (int i = 0; i < _count; ++i)
            foreach (var use in passes[i].Uses)
            {
                if (!lookup.TryGetValue(use.Name, out int row))
                {
                    row = _rows.Count;
                    lookup.Add(use.Name, row);
                    var first = passes[i].Transitions.FirstOrDefault(t => t.Name == use.Name);
                    _rows.Add((use.Name, first.Name == null ? -1 : first.Slot, []));
                }
                _rows[row].Uses.Add((i, use.State));
            }
            Slots = _rows.Where(r => r.Slot >= 0).Select(r => r.Slot).Distinct().Count();
            MinWidth = Left + _count * Minimum + 14;
            MinHeight = Top + _rows.Count * HeightPerRow + 12;
            PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
                double x = e.GetPosition(this).X;
                if (x < Left + Offset.X) return;
                int column = (int)Math.Floor((x - Left) / Step);
                if ((uint)column < _count) { select(column); e.Handled = true; }
            };
        }

        public override void Render(DrawingContext context)
        {
            var pen = new Pen(Rule);
            double bottom = Top + HeightPerRow * _rows.Count;
            context.DrawRectangle(Selected, null, new(Start(Active) + 1, 0, Step - 2, bottom), 4, 4);
            void Write(string content, double x, double y, IBrush brush) =>
                context.DrawText(new FormattedText(content, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(CodeFont), 11, brush), new(x, y));
            for (int i = 0; i < _count; i++)
                context.DrawLine(pen, new(Start(i), Top), new(Start(i), bottom));
            double y = Top;
            var line = new Pen(Secondary, 1.5);
            foreach (var (_, _, uses) in _rows)
            {
                context.DrawLine(pen, new(Left, y), new(Start(_count), y));
                if (uses.Count > 1)
                    context.DrawLine(line, new(Start(uses[0].Pass) + Step / 2, y + 14), new(Start(uses[^1].Pass) + Step / 2, y + 14));
                foreach (var (pass, state) in uses)
                    context.DrawRectangle(AccessColor(state), null, new(Start(pass) + 4, y + 8, Step - 8, 12), 3, 3);
                y += HeightPerRow;
            }

            // Draw pinned headers in content space, offset by the same amount as the scroll presenter.
            context.FillRectangle(Surface, new(0, Offset.Y, Bounds.Width, Top));
            context.DrawRectangle(Selected, null, new(Start(Active) + 1, Offset.Y, Step - 2, Top), 4, 4);
            for (int i = 0; i < _count; i++)
                Write($"{i + 1:00}", Start(i) + (Step - (i >= 99 ? 19 : 13)) / 2, Offset.Y + 8, i == Active ? Text : Muted);
            double left = Offset.X;
            context.FillRectangle(Surface, new(left, 0, Left, Bounds.Height));
            y = Top;
            foreach (var (name, slot, uses) in _rows)
            {
                context.DrawLine(pen, new(left + 12, y), new(left + Left, y));
                bool active = uses.Any(u => u.Pass == Active);
                Write(name.Length <= 21 ? name : name[..20] + "…", left + 14, y + 7, active ? Text : Muted);
                Write(slot < 0 ? "—" : $"S{slot}", left + 165, y + 7, slot < 0 ? Muted : Green);
                y += HeightPerRow;
            }
            context.FillRectangle(Surface, new(left, Offset.Y, Left, Top));
            Write("RESOURCE", left + 14, Offset.Y + 8, Muted);
            Write("SLOT", left + 163, Offset.Y + 8, Muted);
            context.DrawLine(pen, new(left + 12, Offset.Y + Top), new(Start(_count), Offset.Y + Top));
        }
    }
}
