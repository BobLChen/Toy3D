using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;
using static Toy3D.Editor.Studio.StudioUI;

namespace Toy3D.Editor.Studio;

internal sealed class TextureGraphWindow : Window
{
    private readonly StudioSession _studio;
    private readonly TextBox _path;
    private readonly byte[]? _original;
    private readonly TextureGraphCanvas _canvas;
    private readonly Image _preview = new() { Width = 212, Height = 212 };
    private readonly TextBlock _status = Note("");
    private readonly TextBlock _format = Note("");
    private readonly StackPanel _fields = new() { Spacing = 7, Margin = new Thickness(14, 11) };
    private readonly List<TextureGraph> _undo = [], _redo = [];
    private readonly Button _save, _undoButton, _redoButton;
    private readonly ComboBox _size;
    private static readonly int[] Sizes = [32, 64, 128, 256, 512, 1024];
    private readonly SemaphoreSlim _render = new(1, 1);
    private CancellationTokenSource? _pending;
    private WriteableBitmap? _bitmap;
    internal TextureGraph Graph { get; private set; }
    internal int Selected { get; private set; }
    internal Task Preview { get; private set; } = Task.CompletedTask;

    public TextureGraphWindow(StudioSession studio, string? path = null)
    {
        _studio = studio;
        if (studio.Document.Playing) throw new InvalidOperationException("Stop preview before editing a map.");
        if (path != null)
        {
            _original = ProjectPaths.ReadBytes(studio.Source(path), 128 * 1024);
            Graph = TextureGraph.Read(_original);
        }
        else
        {
            Graph = TextureGraph.Stripes();
            path = "Plate.texgraph";
            for (int i = 2; Exists(path); i++) path = $"Plate {i}.texgraph";
        }
        Selected = Graph.Output;
        Title = "Material Map    ·    Toy3D";
        Width = 1030;
        Height = 730;
        MinWidth = 816;
        MinHeight = 568;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Surface;
        ShowInTaskbar = false;
        Classes.Add("toolDialog");

        _canvas = new(this) { Focusable = true, ClipToBounds = true };
        _path = new TextBox
        {
            Text = path, Width = 220, MaxLength = 200, Classes = { "search" }, IsReadOnly = _original != null,
            PlaceholderText = "Name.texgraph", Tag = "Map path",
        };
        _path.TextChanged += (_, _) => { if (IsVisible) QueuePreview(); };
        var add = ActionButton("Add node", () => { }, "Plus");
        Menu(add, Enum.GetValues<MapOperation>().Select(op => Item(op.ToString(), () => Add(op))));
        _undoButton = ActionButton("Undo", () => Restore(_undo, _redo));
        _redoButton = ActionButton("Redo", () => Restore(_redo, _undo));
        _size = Choice(Sizes.Select(n => $"{n} × {n}").ToArray(), Array.IndexOf(Sizes, Graph.Size),
            i => Change(Graph with { Size = Sizes[i] }, Selected));
        _size.Width = 118;
        _save = ActionButton("Save map", Save, "Ready", true);
        _save.Tag = "Save map";
        var tools = Row(6, add, _undoButton, _redoButton, ActionButton("Fit", _canvas.Fit, "Reset"));
        tools.VerticalAlignment = VerticalAlignment.Center;
        var output = Row(8, _path, _size, _save);
        output.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(output, Avalonia.Controls.Dock.Right);
        var bar = new Border
        {
            Padding = new Thickness(12, 9), Background = Header, BorderBrush = Rule, BorderThickness = new(0, 0, 0, 1),
            Child = new DockPanel { Children = { output, tools } },
        };
        var preview = new StackPanel
        {
            Spacing = 10, Margin = new Thickness(0, 0, 0, 3),
            Children = { SectionBar("Output preview", "Tiles"), _preview, new Border { Padding = new(14, 0), Child = _format }, _fields },
        };
        var sidebar = new Border
        {
            BorderThickness = new Thickness(1, 0, 0, 0), BorderBrush = Edge, Background = Surface,
            [Grid.ColumnProperty] = 1, Child = new ScrollViewer { Content = preview },
        };
        var body = new Grid { ColumnDefinitions = new("*,258"), Children = { _canvas, sidebar }, [Grid.RowProperty] = 1 };
        var footer = new Border
        {
            [Grid.RowProperty] = 2, MinHeight = 34, Padding = new Thickness(14, 7), Background = Header,
            BorderBrush = Rule, BorderThickness = new Thickness(0, 1, 0, 0), Child = _status,
        };
        Content = new Grid { RowDefinitions = new("Auto,*,Auto"), Children = { bar, body, footer } };
        Opened += (_, _) => { _canvas.Fit(); Refresh(); };
        Closed += (_, _) =>
        {
            _pending?.Cancel();
            _preview.Source = null;
            _bitmap?.Dispose();
        };
        KeyDown += (_, e) =>
        {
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
        studio.Guard(() => _ = new TextureGraphWindow(studio, path).ShowDialog(StudioUI.Window(owner)));

    private bool Exists(string path) => _studio.Assets.Catalog.TryGet(path, out _) ||
        File.Exists(_studio.Source(path)) || File.Exists(_studio.Source(path + ".meta")) || File.Exists(_studio.Source(path + ".toyimport"));

    private string Relative()
    {
        string path = ProjectPaths.Normalize(_path.Text?.Trim() ?? "");
        if (!TextureGraph.IsSource(path)) throw new InvalidDataException("Use the .texgraph extension.");
        return path;
    }

    private void Save()
    {
        try
        {
            string relative = Relative(), source = _studio.Source(relative);
            if (_original == null && Exists(relative)) throw new IOException("Choose an unused map name.");
            if (_original != null && !_original.AsSpan().SequenceEqual(ProjectPaths.ReadBytes(source, 128 * 1024)))
                throw new IOException("This file changed on disk. Close the window and reopen the current version.");
            Graph.Validate();
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(Graph, ProjectPaths.Json);
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            ProjectPaths.WriteAtomic(source, bytes, overwrite: _original != null);
            try { _studio.Rebuild(); }
            catch
            {
                if (File.Exists(source) && bytes.AsSpan().SequenceEqual(ProjectPaths.ReadBytes(source, 128 * 1024)))
                {
                    if (_original != null) ProjectPaths.WriteAtomic(source, _original);
                    else File.Delete(source);
                }
                throw;
            }
            _studio.Inspect(_studio.Assets.Catalog[relative]);
            Close();
        }
        catch (Exception error) { Error(error.Message); }
    }

    private void Restore(List<TextureGraph> source, List<TextureGraph> target)
    {
        if (source.Count == 0) return;
        target.Add(Graph);
        Graph = source[^1];
        source.RemoveAt(source.Count - 1);
        if (!Graph.Nodes.Any(n => n.Id == Selected)) Selected = Graph.Output;
        Refresh();
    }

    private void Change(TextureGraph next, int selected)
    {
        if (next == Graph) return;
        try { next.Validate(); }
        catch (InvalidDataException error) { SelectNode(Selected); Error(error.Message); return; }
        _undo.Add(Graph);
        if (_undo.Count > 128) _undo.RemoveAt(0);
        _redo.Clear();
        Graph = next;
        Selected = selected;
        Refresh();
    }

    internal void Replace(MapNode node)
    {
        if (Graph.Nodes.Contains(node)) return;
        Change(Graph with { Nodes = Graph.Nodes.Select(n => n.Id == node.Id ? node : n).ToArray() }, node.Id);
    }

    private void Refresh()
    {
        _size.SelectedIndex = Array.IndexOf(Sizes, Graph.Size);
        _undoButton.IsEnabled = _undo.Count > 0;
        _redoButton.IsEnabled = _redo.Count > 0;
        SelectNode(Selected);
        QueuePreview();
    }

    private void Add(MapOperation op)
    {
        int id = Enumerable.Range(1, TextureGraph.Limit).FirstOrDefault(i => Graph.Nodes.All(n => n.Id != i));
        if (id == 0) { Error("The map already contains 64 nodes."); return; }
        var c = _canvas.Center;
        var node = new MapNode(id, op, (float)c.X - 80, (float)c.Y - 44, Scale: op == MapOperation.Image ? 1 : 6);
        Change(Graph with { Nodes = [.. Graph.Nodes, node] }, id);
    }

    private void Remove()
    {
        if (Selected == Graph.Output) { Error("Choose a different output before removing this node."); return; }
        MapNode Unlink(MapNode n) => n with { A = Clear(n.A), B = Clear(n.B), Mask = Clear(n.Mask) };
        int Clear(int id) => id == Selected ? 0 : id;
        Change(Graph with { Nodes = Graph.Nodes.Where(n => n.Id != Selected).Select(Unlink).ToArray() }, Graph.Output);
    }

    internal void SelectNode(int id)
    {
        Selected = id;
        var n = Graph.Nodes.Single(node => node.Id == id);
        _canvas.InvalidateVisual();
        _fields.Children.Clear();
        _fields.Children.Add(SectionBar($"#{id:00}   {n.Operation}", "Renderer"));
        if (n.Operation == MapOperation.Color)
            _fields.Children.Add(Field("Hex color", Input(n.Color, text => Replace(n with { Color = text }))));
        if (n.Operation == MapOperation.Image)
        {
            _fields.Children.Add(Field("Image", Input(n.Image, text => Replace(n with { Image = text }), "File.png")));
            if (_studio.Project != null && _path.Text is { } path)
            {
                string folder = Path.GetDirectoryName(path.Replace('/', Path.DirectorySeparatorChar))?.Replace('\\', '/') ?? "";
                string prefix = folder.Length == 0 ? "" : folder + "/";
                var source = _studio.Assets.Catalog.Entries
                    .Where(a => a.Kind == AssetKind.Texture && a.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                        !TextureGraph.IsSource(a.Path) && !a.Path.EndsWith(".hdr", StringComparison.OrdinalIgnoreCase) &&
                        !_studio.IsChild(a) && File.Exists(_studio.Source(a.Path)))
                    .Select(a => a.Path[prefix.Length..]).ToArray();
                if (source.Length != 0)
                    _fields.Children.Add(Field("Source", Choice(["Choose image", .. source], Array.IndexOf(source, n.Image) + 1,
                        i => Replace(n with { Image = i == 0 ? "" : source[i - 1] }))));
            }
            _fields.Children.Add(Note("Use a relative path beside this map or in a subfolder."));
        }
        if (n.Ports == 0 && n.Operation != MapOperation.Color)
        {
            Number("Frequency", n.Scale, value => n with { Scale = value });
            if (n.Operation is not (MapOperation.Noise or MapOperation.Rings))
                Number("Angle", n.Angle, value => n with { Angle = value });
        }
        if (n.Operation == MapOperation.Noise)
            _fields.Children.Add(Field("Seed", Input(n.Seed.ToString(CultureInfo.InvariantCulture), value =>
            {
                if (int.TryParse(value, out int seed)) Replace(n with { Seed = seed });
                else Error("Use an integer seed.");
            })));
        if (n.Operation is MapOperation.Stripes or MapOperation.Rings or MapOperation.Noise ||
            n.Operation == MapOperation.Blend && n.Mask == 0)
            Number("Amount", n.Amount, value => n with { Amount = value });
        for (int i = 0; i < n.Ports; ++i)
        {
            int port = i;
            var options = Graph.Nodes.Where(item => item.Id != id).ToArray();
            _fields.Children.Add(Field(i == 2 ? "Mask" : i == 1 ? "Input B" : "Input A",
                Choice(["None", .. options.Select(v => $"#{v.Id:00}   {v.Operation}")], Array.FindIndex(options, item => item.Id == n.Input(port)) + 1,
                    index => Replace(n.Connect(port, index == 0 ? 0 : options[index - 1].Id)))));
        }
        var use = ActionButton("Set output", () => Change(Graph with { Output = id }, id), "Ready");
        var remove = ActionButton("Remove", Remove);
        use.IsEnabled = remove.IsEnabled = Graph.Output != id;
        _fields.Children.Add(Row(4, use, remove));
        void Number(string title, float value, Func<float, MapNode> change)
        {
            _fields.Children.Add(Field(title, Input(value.ToString(CultureInfo.InvariantCulture), text =>
            {
                if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float number)) Replace(change(number));
                else Error("Enter a number using a decimal point.");
            })));
        }
    }

    private void Error(string message)
    {
        _status.Text = message;
        _status.Foreground = Red;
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
            var graph = Graph;
            await Task.Delay(75, token);
            var path = _studio.Source(Relative());
            var settings = File.Exists(path + ".meta") ? ProjectPaths.ReadJson<ImportSettings>(path + ".meta") : new(Guid.Empty);
            var usage = settings.Usage == TextureUsage.Auto ? TextureImporter.InferUsage(path) : settings.Usage;
            bool srgb = settings.Srgb && usage == TextureUsage.Color;
            const int size = 256;
            await _render.WaitAsync(token);
            byte[] pixels;
            try { pixels = await Task.Run(() => graph.Render(path, size, srgb, token), token); }
            finally { _render.Release(); }
            token.ThrowIfCancellationRequested();
            var bitmap = new WriteableBitmap(new(size, size), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Unpremul);
            using (var map = bitmap.Lock())
                for (int y = 0; y < size; ++y)
                    Marshal.Copy(pixels, y * size * 4, map.Address + map.RowBytes * y, size * 4);
            _preview.Source = bitmap;
            _bitmap?.Dispose();
            _bitmap = bitmap;
            _format.Text = $"{graph.Size} × {graph.Size}    ·    {usage}    ·    {(srgb ? "sRGB" : "Linear")}";
            _status.Foreground = Secondary;
            _status.Text = "Drag an output to an input. Right-click an input to disconnect. Drag the background to pan. Scroll to zoom.";
            _save.IsEnabled = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { if (!token.IsCancellationRequested) Error(error.Message); }
        finally
        {
            if (job == _pending) _pending = null;
            job.Dispose();
        }
    }
}
