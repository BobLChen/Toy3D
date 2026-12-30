using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;
using static Toy3D.Editor.Studio.StudioUI;

namespace Toy3D.Editor.Studio;

internal sealed class ShaderGraphWindow : Window
{
    private readonly StudioSession _studio;
    private readonly TextBox _path;
    private readonly byte[]? _original;
    private readonly ShaderGraphCanvas _canvas;
    private readonly SurfacePreview _preview;
    private readonly TextBlock _status = Note(""), _stats = Note("");
    private readonly Slider _time = new() { Minimum = 0, Maximum = 10, Value = 0.45, Tag = "Preview time" };
    private readonly StackPanel _fields = new() { Spacing = 7, Margin = new Thickness(14, 10) };
    private readonly List<SurfaceNode[]> _undo = [], _redo = [];
    private readonly Button _undoButton, _redoButton, _save;
    private CancellationTokenSource? _pending;
    private bool _sphere = true, _saving;
    internal SurfaceNode[] Nodes { get; private set; }
    internal int Selected { get; private set; }
    internal Task Preview { get; private set; } = Task.CompletedTask;
    internal Task Saved { get; private set; } = Task.CompletedTask;

    public ShaderGraphWindow(StudioSession studio, string? path = null)
    {
        if (studio.Document.Playing || studio.Project == null) throw new InvalidOperationException("Open a project and stop playback first.");
        _studio = studio;
        _preview = new(studio.Project) { Width = 224, Height = 224 };
        if (path != null)
        {
            _original = ProjectPaths.ReadBytes(studio.Source(path), 128 * 1024);
            Nodes = ShaderGraph.Read(_original).Nodes;
        }
        else
        {
            Nodes = ShaderGraph.Iridescent();
            path = "Glaze.shadergraph";
            for (int i = 2; Exists(path); i++) path = $"Glaze {i}.shadergraph";
        }
        Selected = Nodes.FirstOrDefault()?.Id ?? 0;
        Title = "Shader Graph    ·    Toy3D";
        Width = 1176;
        Height = 804;
        MinWidth = 966;
        MinHeight = 580;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Surface;
        ShowInTaskbar = false;
        Classes.Add("toolDialog");

        _canvas = new(this) { Focusable = true, ClipToBounds = true };
        _path = new TextBox
        {
            Text = path, Width = 218, MaxLength = 200, Classes = { "search" }, IsReadOnly = _original != null,
            PlaceholderText = "Name.shadergraph", Tag = "Shader graph path",
        };
        var add = ActionButton("Add node", () => { }, "Plus");
        MenuItem Category(string title, SurfaceOp first, SurfaceOp last) => new()
        {
            Header = title, ItemsSource = Enum.GetValues<SurfaceOp>().Where(op => op >= first && op <= last)
                .Select(op => Item(op.ToString(), () => Add(op))).ToArray(),
        };
        Menu(add, [Category("Inputs", SurfaceOp.Constant, SurfaceOp.SampleTexture),
            Category("Channels", SurfaceOp.X, SurfaceOp.W), Category("Functions", SurfaceOp.Sine, SurfaceOp.Length),
            Category("Math", SurfaceOp.Add, SurfaceOp.SmoothStep), Category("Surface", SurfaceOp.BaseColor, SurfaceOp.Normal)]);
        var presets = ActionButton("Presets", () => { }, "Tiles");
        Menu(presets, [Item("Iridescent", () => LoadPreset(ShaderGraph.Iridescent())),
            Item("Moving bands", () => LoadPreset(ShaderGraph.Bands())), Item("Empty", () => LoadPreset([]))]);
        _undoButton = ActionButton("Undo", () => Restore(_undo, _redo));
        _redoButton = ActionButton("Redo", () => Restore(_redo, _undo));
        _save = ActionButton("Save shader", Save, "Ready", true);
        _save.Tag = "Save shader";
        _save.IsEnabled = false;
        var tools = Row(6, add, presets, _undoButton, _redoButton, ActionButton("Fit", _canvas.Fit, "Reset"));
        tools.VerticalAlignment = VerticalAlignment.Center;
        var actions = Row(8, _path, _save);
        actions.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(actions, Avalonia.Controls.Dock.Right);
        var bar = new Border
        {
            Padding = new Thickness(12, 9), Background = Header, BorderBrush = Rule, BorderThickness = new(0, 0, 0, 1),
            Child = new DockPanel { Children = { actions, tools } },
        };
        var shape = Choice(["Sphere", "UV quad"], 0, i => { _sphere = i == 0; if (IsVisible) QueuePreview(); });
        shape.Tag = "Preview mesh";
        _time.ValueChanged += (_, _) => { if (IsVisible) QueuePreview(); };
        var controls = new StackPanel
        {
            Spacing = 6, Margin = new Thickness(14, 2),
            Children = { Field("Mesh", shape, 62), Field("Time", _time, 62), _stats },
        };
        var panel = new StackPanel
        {
            Spacing = 10, Children = { SectionBar("Vulkan preview", "Scene"), _preview, controls, _fields },
        };
        var sidebar = new Border
        {
            BorderThickness = new Thickness(1, 0, 0, 0), BorderBrush = Edge, Background = Surface,
            [Grid.ColumnProperty] = 1, Child = new ScrollViewer { Content = panel },
        };
        var body = new Grid { ColumnDefinitions = new("*,268"), Children = { _canvas, sidebar }, [Grid.RowProperty] = 1 };
        var footer = new Border
        {
            [Grid.RowProperty] = 2, MinHeight = 34, Padding = new Thickness(14, 7), Background = Header,
            BorderBrush = Rule, BorderThickness = new Thickness(0, 1, 0, 0), Child = _status,
        };
        Content = new Grid { RowDefinitions = new("Auto,*,Auto"), Children = { bar, body, footer } };
        Opened += (_, _) => { _canvas.Fit(); Refresh(); };
        Closing += (_, e) => e.Cancel = _saving;
        Closed += async (_, _) =>
        {
            _pending?.Cancel();
            try { await _preview.DisposeAsync(); }
            catch (Exception error) { _studio.Guard(() => throw new IOException("Could not release preview.", error)); }
        };
        KeyDown += (_, e) =>
        {
            if (_saving) return;
            if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.S && _save.IsEnabled) Save();
            else if (e.Source is TextBox) return;
            else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Z) Restore(_undo, _redo);
            else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Y) Restore(_redo, _undo);
            else if (e.Key == Key.Delete) Remove();
            else if (e.Key == Key.F) _canvas.Fit();
            else return;
            e.Handled = true;
        };
    }

    public static void Open(Control owner, StudioSession studio, string? path = null) =>
        studio.Guard(() => _ = new ShaderGraphWindow(studio, path).ShowDialog(StudioUI.Window(owner)));

    private bool Exists(string path) => _studio.Assets.Catalog.TryGet(path, out _) ||
        File.Exists(_studio.Source(path)) || File.Exists(_studio.Source(path + ".meta")) || File.Exists(_studio.Source(path + ".toyimport"));

    private void Save()
    {
        if (!_saving) Saved = SaveAsync();
    }

    private async Task SaveAsync()
    {
        try
        {
            string path = ProjectPaths.Normalize(_path.Text?.Trim() ?? "");
            if (!ShaderGraph.IsSource(path)) throw new InvalidDataException("Use the .shadergraph extension.");
            if (_original == null && Exists(path)) throw new IOException("Choose an unused shader name.");
            string file = _studio.Source(path);
            if (_original != null && !_original.AsSpan().SequenceEqual(ProjectPaths.ReadBytes(file, 128 * 1024)))
                throw new IOException("Shader changed on disk. Reopen the current version.");
            _saving = true;
            ((Control)Content!).IsEnabled = false;
            _status.Text = "Compiling mesh, deferred, forward, shadow and transparent variants…";
            var bytes = new ShaderGraph(1, Nodes).Save();
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            ProjectPaths.WriteAtomic(file, bytes, overwrite: _original != null);
            try { await _studio.RebuildAsync(); }
            catch
            {
                if (File.Exists(file) && bytes.AsSpan().SequenceEqual(ProjectPaths.ReadBytes(file, 128 * 1024)))
                {
                    if (_original != null) ProjectPaths.WriteAtomic(file, _original);
                    else File.Delete(file);
                }
                throw;
            }
            _studio.Inspect(_studio.Assets.Catalog[path]);
            _saving = false;
            Close();
        }
        catch (Exception error)
        {
            _saving = false;
            ((Control)Content!).IsEnabled = true;
            Error(error.Message);
        }
    }

    private void LoadPreset(SurfaceNode[] nodes)
    {
        Change(nodes, nodes.FirstOrDefault()?.Id ?? 0);
        _canvas.Fit();
    }

    private void Change(SurfaceNode[] next, int selected)
    {
        if (Nodes.SequenceEqual(next)) return;
        try { new ShaderGraph(1, next).Validate(); }
        catch (InvalidDataException error) { SelectNode(Selected); Error(error.Message); return; }
        _undo.Add(Nodes);
        if (_undo.Count > 128) _undo.RemoveAt(0);
        _redo.Clear();
        Nodes = next;
        Selected = selected;
        Refresh();
    }

    private void Restore(List<SurfaceNode[]> source, List<SurfaceNode[]> target)
    {
        if (source.Count == 0) return;
        target.Add(Nodes);
        Nodes = source[^1];
        source.RemoveAt(source.Count - 1);
        if (!Nodes.Any(n => n.Id == Selected)) Selected = Nodes.FirstOrDefault()?.Id ?? 0;
        Refresh();
    }

    internal void Replace(SurfaceNode node) => Change(Nodes.Select(n => n.Id == node.Id ? node : n).ToArray(), node.Id);

    private void Add(SurfaceOp op)
    {
        int id = Enumerable.Range(1, ShaderGraph.Limit).FirstOrDefault(i => Nodes.All(n => n.Id != i));
        if (id == 0) { Error("The graph already contains 64 nodes."); return; }
        var c = _canvas.Center;
        Change([.. Nodes, new(id, op, (float)c.X - 80, (float)c.Y - 44, Value: Vector4.One)], id);
    }

    private void Remove()
    {
        if (Selected == 0) return;
        int Clear(int id) => id == Selected ? 0 : id;
        var next = Nodes.Where(n => n.Id != Selected).Select(n => n with { A = Clear(n.A), B = Clear(n.B), C = Clear(n.C) }).ToArray();
        Change(next, next.FirstOrDefault()?.Id ?? 0);
    }

    private void Error(string message)
    {
        _status.Text = message;
        _status.Foreground = Red;
    }

    private void Refresh()
    {
        _undoButton.IsEnabled = _undo.Count > 0;
        _redoButton.IsEnabled = _redo.Count > 0;
        SelectNode(Selected);
        QueuePreview();
    }

    private void QueuePreview()
    {
        _pending?.Cancel();
        _save.IsEnabled = false;
        Preview = UpdatePreview(_pending = new());
    }

    private async Task UpdatePreview(CancellationTokenSource job)
    {
        var token = job.Token;
        try
        {
            float time = (float)_time.Value;
            _stats.Text = $"{Nodes.Length} / 64 nodes    ·    {time:F2} s";
            _status.Foreground = Secondary;
            _status.Text = "Updating Vulkan preview…";
            await Task.Delay(115, token);
            await _preview.RenderAsync(new(1, Nodes), time, _sphere, token);
            token.ThrowIfCancellationRequested();
            _save.IsEnabled = true;
            _status.Text = "Drag an output to an input. Right-click to disconnect. F fits the graph. Ctrl+S saves all five variants.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { if (!token.IsCancellationRequested) Error(error.Message); }
        finally
        {
            if (_pending == job) _pending = null;
            job.Dispose();
        }
    }

    internal void SelectNode(int id)
    {
        Selected = id;
        _canvas.InvalidateVisual();
        _fields.Children.Clear();
        if (Nodes.FirstOrDefault(n => n.Id == id) is not { } node)
        {
            _fields.Children.Add(Note("Add nodes or choose a preset. Open outputs use the mesh material."));
            return;
        }
        _fields.Children.Add(SectionBar($"#{id:00}   {node.Operation}", "Code"));
        if (node.Operation == SurfaceOp.Constant)
        {
            for (int i = 0; i < 4; ++i)
            {
                int channel = i;
                var input = Input(node.Value[i].ToString("G7", CultureInfo.InvariantCulture), text =>
                {
                    if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) || !(Math.Abs(value) <= 10000))
                    {
                        SelectNode(id);
                        Error("Use a finite value from −10000 to 10000.");
                        return;
                    }
                    var v = node.Value;
                    v[channel] = value;
                    Replace(node with { Value = v });
                });
                input.Tag = $"Surface constant {i}";
                _fields.Children.Add(Field(new[] { "X   /   R", "Y   /   G", "Z   /   B", "W  /   A" }[i], input, 62));
            }
        }
        var sources = Nodes.Where(n => !n.Output && n.Id != id).ToArray();
        for (int i = 0; i < node.Ports; ++i)
        {
            int port = i;
            var input = Choice(["Open", .. sources.Select(n => $"#{n.Id:00}   {n.Operation}")],
                Array.FindIndex(sources, n => n.Id == node.Input(port)) + 1, i => Replace(node.Connect(port, i == 0 ? 0 : sources[i - 1].Id)));
            _fields.Children.Add(Field(ShaderGraphCanvas.PortName(node, i), input, 62));
        }
        _fields.Children.Add(Note(node.Operation switch
        {
            SurfaceOp.BaseColor => "Multiplies texture and tint in linear RGB.",
            SurfaceOp.Alpha => "Scales opacity. Opaque fragments below 0.5 are discarded.",
            SurfaceOp.Constant => "Linear components. The swatch is shown in sRGB.",
            SurfaceOp.Normal => "World-space normal. Zero keeps the mesh normal.",
            SurfaceOp.Mix => "Blend A to B using Weight X from zero to one.",
            SurfaceOp.SampleTexture => "Samples the material map. Open UV uses mesh tiling.",
            SurfaceOp.MapUV => "Coordinates for the material map, from XY.",
            SurfaceOp.Fresnel => "One minus the cosine of the view angle.",
            SurfaceOp.Time => "Seconds. Drag Time above to preview.",
            SurfaceOp.Emission => "Multiplies the base color for self-lit surfaces.",
            SurfaceOp.Divide => "Component-wise division. Zero denominators yield zero.",
            _ => "Four linear components. Scalar ports use X.",
        }));
        _fields.Children.Add(ActionButton("Remove node", Remove));
    }
}
