using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Threading;
using Dock.Model.Core;
using Dock.Model.Core.Events;
using Toy3D.Editor.ViewModels;
using Toy3D.HotReload;

namespace Toy3D.Editor;

internal sealed class EditorToolHost : IDisposable
{
    private const string CreateTitle = "New C# Window…";
    private const string FolderTitle = "Open Scripts Folder";

    private sealed record ToolInfo(Type Type, string Path, string Source)
    {
        public string Key => Type.FullName!;
        public string Title => Path.Split('/')[^1];
    }

    private readonly MainWindow _window;
    private readonly Workspace _workspace;
    private readonly string _directory;
    private readonly LiveAssembly? _assembly;
    private readonly Dictionary<string, EditorToolPanel> _open = [];
    private Dictionary<string, ToolInfo> _tools = [];
    private bool _initial = true;

    private WorkspaceFactory Factory => _workspace.DockFactory;

    internal EditorToolHost(MainWindow window, Workspace workspace, string directory)
    {
        _window = window;
        _workspace = workspace;
        _directory = directory;
        _window.ToolError.Click += (_, _) => Focus(Factory.Console);
        Factory.DockableClosed += Closed;
        _workspace.PropertyChanged += LayoutChanged;
        try
        {
            Directory.CreateDirectory(directory);
            BuildMenu();
            _assembly = new LiveAssembly(directory, "Editor tools", action => Dispatcher.UIThread.Post(action),
                Install, Report);
        }
        catch (Exception ex) { Report(ex.Message, true); }
    }

    private void Install(Assembly assembly, IReadOnlySet<string> changed)
    {
        var next = new Dictionary<string, ToolInfo>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { CreateTitle, FolderTitle };
        foreach (var type in assembly.GetTypes())
        {
            if (type.IsAbstract || !typeof(EditorWindow).IsAssignableFrom(type)) continue;
            var menu = type.GetCustomAttribute<MenuItemAttribute>()
                ?? throw new InvalidOperationException($"Add [MenuItem] to {type.Name}.");
            var path = string.Join('/', menu.Path.Split('/', StringSplitOptions.TrimEntries));
            if (path.StartsWith("Tools/", StringComparison.OrdinalIgnoreCase)) path = path[6..];
            if (path.Split('/').Any(string.IsNullOrWhiteSpace) || !paths.Add(path))
                throw new InvalidOperationException($"Empty or duplicate Tools menu path: {path}");
            if (type.ContainsGenericParameters || type.GetConstructor(Type.EmptyTypes) == null)
                throw new InvalidOperationException($"{type.Name} needs a public parameterless constructor.");
            var tool = new ToolInfo(type, path, menu.SourceFile);
            next.Add(tool.Key, tool);
        }
        foreach (var path in paths)
        {
            if (paths.Any(other => other.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"A tool and a submenu cannot share the path {path}.");
        }

        // Validate every replacement before taking any live control off screen.
        var previews = next.Values.Where(t => !_initial &&
            (!_tools.ContainsKey(t.Key) || changed.Contains(t.Source))).ToArray();
        var prepared = new Dictionary<string, EditorWindow>();
        try
        {
            foreach (var tool in next.Values.Where(t => _open.ContainsKey(t.Key)).Union(previews))
                prepared.Add(tool.Key, Build(tool));
        }
        catch
        {
            foreach (var view in prepared.Values) view.Disable();
            throw;
        }

        foreach (var key in _open.Keys.Except(next.Keys).ToArray())
        {
            var panel = _open[key];
            Factory.CloseDockable(panel);
            Release(panel);
        }
        _tools = next;
        BuildMenu();
        foreach (var (key, view) in prepared) Show(next[key], view);
        if (previews.Length > 0) Focus(_open[previews[^1].Key]);
    }

    private EditorWindow Build(ToolInfo tool)
    {
        EditorWindow? window = null;
        try
        {
            window = (EditorWindow)Activator.CreateInstance(tool.Type)!;
            window.Build(_workspace, _open.GetValueOrDefault(tool.Key)?.Window,
                message => Report($"{tool.Path}  ·  {message}", true));
            return window;
        }
        catch (Exception ex)
        {
            window?.Disable();
            throw new InvalidOperationException($"{tool.Path}  ·  {ex.GetBaseException().Message}", ex);
        }
    }

    private void Show(ToolInfo tool, EditorWindow view)
    {
        if (!_open.TryGetValue(tool.Key, out var panel))
        {
            panel = new EditorToolPanel(_workspace, tool.Key) { Title = tool.Title };
            _open.Add(tool.Key, panel);
            Factory.AddDockable((IDock)Factory.Console.Owner!, panel);
        }
        panel.Title = tool.Title;
        panel.Replace(view);
    }

    private void Focus(IDockable panel)
    {
        Factory.SetActiveDockable(panel);
        if (panel.Owner is IDock dock) Factory.SetFocusedDockable(dock, panel);
    }

    private void BuildMenu()
    {
        var root = _window.ToolsMenu;
        root.Items.Clear();
        var create = new MenuItem { Header = CreateTitle };
        create.Click += async (_, _) =>
        {
            try { await NewToolDialog.ShowAsync(_window, _directory); }
            catch (Exception ex) { Report(ex.Message, true); }
        };
        root.Items.Add(create);
        var folder = new MenuItem { Header = FolderTitle };
        folder.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(_directory) { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) { Report(ex.Message, true); }
        };
        root.Items.Add(folder);

        if (_tools.Count > 0) root.Items.Add(new Separator());
        var menus = new Dictionary<string, MenuItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var tool in _tools.Values.OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase))
        {
            var parent = root;
            var prefix = "";
            foreach (var part in tool.Path.Split('/'))
            {
                prefix += "/" + part;
                if (!menus.TryGetValue(prefix, out var item))
                {
                    item = new MenuItem { Header = part };
                    parent.Items.Add(item);
                    menus.Add(prefix, item);
                }
                parent = item;
            }

            parent.Click += (_, _) =>
            {
                try
                {
                    if (!_open.ContainsKey(tool.Key)) Show(tool, Build(tool));
                    Focus(_open[tool.Key]);
                }
                catch (Exception ex) { Report(ex.GetBaseException().Message, true); }
            };
        }
    }

    private void Report(string message, bool error)
    {
        _initial = false;
        _window.ToolError.IsVisible = error;
        ToolTip.SetTip(_window.ToolError, error ? message : null);
        _workspace.Log(message, error ? LogLevel.Error : LogLevel.Ready);
    }

    private void Closed(object? sender, DockableClosedEventArgs e)
    {
        if (e.Dockable is EditorToolPanel panel) Release(panel);
    }

    private void Release(EditorToolPanel panel)
    {
        if (_open.GetValueOrDefault(panel.Key) != panel) return;
        _open.Remove(panel.Key);
        panel.Replace(null);
    }

    private void LayoutChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Workspace.Layout)) Clear();
    }

    private void Clear()
    {
        foreach (var panel in _open.Values) panel.Replace(null);
        _open.Clear();
    }

    public void Dispose()
    {
        Factory.DockableClosed -= Closed;
        _workspace.PropertyChanged -= LayoutChanged;
        _window.ToolsMenu.Items.Clear();
        Clear();
        _tools.Clear();
        _assembly?.Dispose();
    }
}
