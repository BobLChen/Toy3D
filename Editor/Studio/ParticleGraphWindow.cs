using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Toy3D.Scenes;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;
using static Toy3D.Editor.Studio.StudioUI;

namespace Toy3D.Editor.Studio;

internal sealed class ParticleGraphWindow : Window
{
    private readonly StudioSession _studio;
    private readonly Guid _target;
    private readonly ParticleNode[] _original;
    private readonly ParticleGraphCanvas _canvas;
    private readonly ParticlePreview _preview;
    private readonly TextBlock _status = Note(""), _work = Note("");
    private readonly StackPanel _fields = new() { Spacing = 7, Margin = new Thickness(13, 10) };
    private readonly List<ParticleNode[]> _undo = [], _redo = [];
    private readonly Button _undoButton, _redoButton, _apply;
    internal ParticleNode[] Nodes { get; private set; }
    internal int Selected { get; private set; }

    public ParticleGraphWindow(StudioSession studio, ParticleEmitter emitter)
    {
        if (studio.Document.Playing) throw new InvalidOperationException("Stop preview before editing particles.");
        _studio = studio;
        _target = emitter.Id;
        _original = emitter.GetGraph();
        Nodes = _original.Length == 0 ? ParticleGraph.Halo() : _original;
        Selected = Nodes[0].Id;
        Title = $"Particle Graph    ·    {emitter.Node.Name}";
        Width = 1080;
        Height = 804;
        MinWidth = 910;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Surface;
        ShowInTaskbar = false;
        Classes.Add("toolDialog");
        _canvas = new(this) { Focusable = true, ClipToBounds = true };
        _preview = new(emitter) { Margin = new(13, 0) };
        var add = ActionButton("Add node", () => { }, "Plus");
        Menu(add, Enum.GetValues<ParticleOp>().Select(op => Item(op.ToString(), () => Add(op))));
        var preset = ActionButton("Presets", () => { }, "Tiles");
        Menu(preset, [Item("Halo", () => LoadPreset(ParticleGraph.Halo())),
            Item("Vortex", () => LoadPreset(ParticleGraph.Vortex())), Item("Empty", () => LoadPreset([]))]);
        _undoButton = ActionButton("Undo", () => Restore(_undo, _redo));
        _redoButton = ActionButton("Redo", () => Restore(_redo, _undo));
        var tools = Row(6, add, preset, _undoButton, _redoButton, ActionButton("Fit", _canvas.Fit, "Reset"));
        tools.VerticalAlignment = VerticalAlignment.Center;
        _apply = ActionButton("Apply graph", Apply, "Ready", true);
        _apply.Tag = "Apply particle graph";
        var actions = Row(7, ActionButton("Cancel", Close), _apply);
        DockPanel.SetDock(actions, Avalonia.Controls.Dock.Right);
        var bar = new Border
        {
            Padding = new Thickness(12, 9), Background = Header, BorderBrush = Rule, BorderThickness = new(0, 0, 0, 1),
            Child = new DockPanel { Children = { actions, tools } },
        };
        var pause = ActionButton("Pause", () => _preview.Paused = !_preview.Paused);
        pause.Click += (_, _) => pause.Content = _preview.Paused ? "Resume" : "Pause";
        var previewTools = Row(7, pause, ActionButton("Restart", () => _preview.Restart(Nodes)));
        previewTools.Margin = new(13, 0);
        var preview = new StackPanel
        {
            Spacing = 10, Children =
            {
                SectionBar("Motion preview", "Scene"), _preview, previewTools,
                new Border { Padding = new(14, 0), Child = _work }, _fields,
            },
        };
        var sidebar = new Border
        {
            BorderThickness = new Thickness(1, 0, 0, 0), BorderBrush = Edge, Background = Surface,
            [Grid.ColumnProperty] = 1, Child = new ScrollViewer { Content = preview },
        };
        var body = new Grid { ColumnDefinitions = new("*,269"), Children = { _canvas, sidebar }, [Grid.RowProperty] = 1 };
        var footer = new Border
        {
            [Grid.RowProperty] = 2, MinHeight = 34, Padding = new Thickness(14, 7), Background = Header,
            BorderBrush = Rule, BorderThickness = new Thickness(0, 1, 0, 0), Child = _status,
        };
        Content = new Grid { RowDefinitions = new("Auto,*,Auto"), Children = { bar, body, footer } };
        Opened += (_, _) => { Refresh(); _canvas.Fit(); };
        Closed += (_, _) => _preview.Dispose();
        KeyDown += (_, e) =>
        {
            if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.S && _apply.IsEnabled) Apply();
            else if (e.Source is TextBox) return;
            else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Z) Restore(_undo, _redo);
            else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Y) Restore(_redo, _undo);
            else if (e.Key == Key.Delete) Remove();
            else if (e.Key == Key.F) _canvas.Fit();
            else return;
            e.Handled = true;
        };
    }

    private void Apply()
    {
        try
        {
            _studio.Document.Edit(world =>
            {
                if (world.Find<ParticleEmitter>(_target) is not { } emitter || !emitter.GetGraph().SequenceEqual(_original))
                    throw new InvalidOperationException("Emitter changed. Reopen the current graph.");
                emitter.SetGraph(Nodes);
            });
            _studio.Refresh(true);
            Close();
        }
        catch (Exception error) { Error(error.Message); }
    }

    private void LoadPreset(ParticleNode[] nodes)
    {
        Change(nodes, nodes.FirstOrDefault()?.Id ?? 0);
        _canvas.Fit();
    }

    private void Change(ParticleNode[] next, int selected)
    {
        if (Nodes.SequenceEqual(next)) return;
        try { ParticleGraph.Validate(next); }
        catch (InvalidDataException error) { SelectNode(Selected); Error(error.Message); return; }
        _undo.Add(Nodes);
        if (_undo.Count > 128) _undo.RemoveAt(0);
        _redo.Clear();
        Nodes = next;
        Selected = selected;
        Refresh();
    }

    private void Restore(List<ParticleNode[]> source, List<ParticleNode[]> target)
    {
        if (source.Count == 0) return;
        target.Add(Nodes);
        Nodes = source[^1];
        source.RemoveAt(source.Count - 1);
        if (!Nodes.Any(n => n.Id == Selected)) Selected = Nodes.FirstOrDefault()?.Id ?? 0;
        Refresh();
    }

    internal void Replace(ParticleNode node) =>
        Change(Nodes.Select(n => n.Id == node.Id ? node : n).ToArray(), node.Id);

    private void Add(ParticleOp op)
    {
        int id = Enumerable.Range(1, ParticleGraph.Limit).FirstOrDefault(i => Nodes.All(n => n.Id != i));
        if (id == 0) { Error("The graph already contains 64 nodes."); return; }
        var c = _canvas.Center;
        var node = new ParticleNode(id, op, (float)c.X - 80, (float)c.Y - 44, Value: Vector4.One);
        Change([.. Nodes, node], id);
    }

    private void Remove()
    {
        if (Selected == 0) return;
        int Clear(int id) => id == Selected ? 0 : id;
        var next = Nodes.Where(n => n.Id != Selected)
            .Select(n => n with { A = Clear(n.A), B = Clear(n.B), Weight = Clear(n.Weight) }).ToArray();
        Change(next, next.FirstOrDefault()?.Id ?? 0);
    }

    private void Error(string message)
    {
        _status.Foreground = Red;
        _status.Text = message;
    }

    private void Refresh()
    {
        _undoButton.IsEnabled = _undo.Count > 0;
        _redoButton.IsEnabled = _redo.Count > 0;
        _apply.IsEnabled = !Nodes.SequenceEqual(_original);
        SelectNode(Selected);
        try
        {
            _preview.Restart(Nodes);
            _work.Text = $"{Nodes.Length} / 64 nodes    ·    {_preview.Spawn} spawn    ·    {_preview.UpdateCount} update\n" +
                "Point preview up to 512 particles. Use Play for collisions and materials.";
            _status.Foreground = Secondary;
            _status.Text = "Drag an output to an input. Right-click an input to disconnect. Scroll to zoom. Drag empty space to pan.";
        }
        catch (Exception error) { Error(error.Message); _apply.IsEnabled = false; }
    }

    internal void SelectNode(int id)
    {
        Selected = id;
        _canvas.InvalidateVisual();
        _fields.Children.Clear();
        if (Nodes.FirstOrDefault(n => n.Id == id) is not { } node)
        {
            _fields.Children.Add(Note("Add a node or choose a preset. Applying an empty graph restores the base emitter."));
            return;
        }
        _fields.Children.Add(SectionBar($"#{id:00}   {node.Operation}", "Bolt"));
        if (node.Operation == ParticleOp.Constant)
        {
            for (int i = 0; i < 4; ++i)
            {
                int component = i;
                string title = new[] { "X   /   R", "Y   /   G", "Z   /   B", "W  /   A" }[i];
                var input = Input(node.Value[i].ToString("G6", CultureInfo.InvariantCulture), text =>
                {
                    if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) || !(Math.Abs(value) <= 10000))
                    {
                        SelectNode(id);
                        Error("Use a finite value from −10000 to 10000.");
                        return;
                    }
                    var v = node.Value;
                    v[component] = value;
                    Replace(node with { Value = v });
                });
                input.Tag = $"Particle constant {i}";
                _fields.Children.Add(Field(title, input, 64));
            }
        }
        var sources = Nodes.Where(n => !n.Output && n.Id != id).ToArray();
        for (int p = 0; p < node.Ports; ++p)
        {
            int port = p;
            var input = Choice(["Open", .. sources.Select(n => $"#{n.Id:00}   {n.Operation}")],
                Array.FindIndex(sources, n => n.Id == node.Input(port)) + 1, i => Replace(node.Connect(port, i == 0 ? 0 : sources[i - 1].Id)));
            _fields.Children.Add(Field(node.Ports == 1 ? "Input" : new[] { "A", "B", "Weight" }[p], input, 64));
        }
        _fields.Children.Add(Note(node.Operation switch
        {
            ParticleOp.SpawnOffset => "Local position offset in meters at birth.",
            ParticleOp.Impulse => "Added to the launch velocity in local space.",
            ParticleOp.Force => "Additional world acceleration in m/s².",
            ParticleOp.Drag => "Exponential damping rate in 1/s. Reads X.",
            ParticleOp.Spin => "Additional angular speed in radians/s. Reads X.",
            ParticleOp.Tint => "Multiplies particle RGBA over its lifetime.",
            ParticleOp.Size => "Multiplies particle size by X over its lifetime.",
            ParticleOp.Mix => "Blend A to B using Weight X from zero to one.",
            ParticleOp.Normalize => "Unit vector along XYZ. Zero stays zero.",
            ParticleOp.Swirl => "Turn the XZ projection through 90 degrees.",
            ParticleOp.Phase => "Normalized lifetime from zero to one.",
            ParticleOp.Random => "A stable scalar per particle, broadcast to all four components.",
            ParticleOp.Smooth => "Cubic smoothstep between zero and one.",
            ParticleOp.Sine => "Sine of each component in radians.",
            _ => "Four components. A scalar input reads X.",
        }));
        _fields.Children.Add(ActionButton("Remove node", Remove));
    }
}
