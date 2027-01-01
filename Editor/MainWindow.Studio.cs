using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Editor.Studio;
using Toy3D.Editor.ViewModels;
using static Toy3D.Editor.Studio.StudioUI;

namespace Toy3D.Editor;

public sealed partial class MainWindow
{
    private static readonly string[] Arguments = Environment.GetCommandLineArgs().Skip(1).ToArray();
    private static bool StudioLaunch => Arguments.Any(arg => arg is "--demo" or "--project" or "--scene");
    private bool _changing;

    private void ConfigureStudio()
    {
        _workspace.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Workspace.SceneName))
                Title = $"{_workspace.SceneName}  —  {_workspace.Studio?.Project?.Settings.Name ?? "Toy3D"}  ·  Editor";
        };
        static string ControlName(Key key) => key switch
        {
            Key.LeftShift => "Key.ShiftLeft", Key.RightShift => "Key.ShiftRight",
            Key.LeftCtrl => "Key.ControlLeft", Key.RightCtrl => "Key.ControlRight",
            Key.LeftAlt => "Key.AltLeft", Key.RightAlt => "Key.AltRight",
            >= Key.D0 and <= Key.D9 => $"Key.Number{key - Key.D0}",
            _ => $"Key.{key}",
        };
        Deactivated += (_, _) => _workspace.Studio?.World.Input.Reset();
        // Arrow keys must reach the game before Avalonia converts them to focus navigation.
        AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (_workspace.Studio is not { Game: true, Document.Playing: true, Document.Paused: false } studio ||
                (e.Source as Visual)?.GetSelfAndVisualAncestors().Any(v => v is TextBox or ComboBox or Slider) == true) return;
            studio.World.Input.Set(ControlName(e.Key), 1);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        AddHandler(InputElement.KeyUpEvent, (_, e) =>
        {
            if (_workspace.Studio is { Document.Playing: true } studio) studio.World.Input.Set(ControlName(e.Key), 0);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        KeyDown += (_, e) =>
        {
            if (_workspace.Studio is not { } studio || e.Handled ||
                (e.Source as Visual)?.GetSelfAndVisualAncestors().Any(v => v is TextBox or ComboBox) == true) return;
            if (studio.Game && studio.Document.Playing && !studio.Document.Paused) return;
            if (e.KeyModifiers == KeyModifiers.Control)
            {
                switch (e.Key)
                {
                    case Key.S: SaveStudio(false); break;
                    case Key.Z: studio.Undo(); break;
                    case Key.Y: studio.Undo(true); break;
                    case Key.D: studio.Duplicate(); break;
                    case Key.A: studio.Document.Select(studio.World.Nodes.Select(n => n.Id)); studio.Inspect(null); break;
                    default: return;
                }
            }
            else if (e.KeyModifiers == KeyModifiers.None)
            {
                switch (e.Key)
                {
                    case Key.Delete: studio.Delete(); break;
                    case Key.F: studio.Focus(); break;
                    case Key.Q: _workspace.Tool = SceneTool.Select; break;
                    case Key.W: _workspace.Tool = SceneTool.Move; break;
                    case Key.E: _workspace.Tool = SceneTool.Rotate; break;
                    case Key.R: _workspace.Tool = SceneTool.Scale; break;
                    default: return;
                }
            }
            else return;
            e.Handled = true;
        };
        if (!StudioLaunch) return;
        Opened += async (_, _) =>
        {
            bool smoke = Arguments.Contains("--smoke-test");
            try
            {
                string? Value(string name) => Array.IndexOf(Arguments, name) is var i && i >= 0 ?
                    i + 1 < Arguments.Length ? Arguments[i + 1] : throw new ArgumentException($"Missing value for {name}.") : null;
                var file = Value("--scene");
                var root = Value("--project");
                var output = smoke ? Value("--test-output") : null;
                ProjectPaths? project = output != null ? StarterProject.Create(output) : root == null ? null : new(root);
                if (file != null) file = project != null ? ProjectPaths.Resolve(project.Sources, file) : Path.GetFullPath(file);
                await ChangeScene(project, file);
                if (smoke) await new SceneSmokeTest(this, _workspace).RunAsync(output != null);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                _workspace.Log(error.Message, LogLevel.Error);
                if (smoke) { Environment.ExitCode = 1; Close(); }
            }
        };
    }

    private MenuItem NewProjectMenu() => Item("New project…", () => ChooseProject(true));
    private MenuItem OpenProjectMenu() => Item("Open project…", () => ChooseProject(false));
    private MenuItem NewSceneMenu() => Item("New 3D scene", () => RunStudio(() => ChangeScene(_workspace.Studio?.Project, null, true)));
    private MenuItem DemoMenu() => Item("Open 3D sample", () => RunStudio(() => ChangeScene(null, null)));

    private Menu StudioMenu(StudioSession studio)
    {
        var create = new MenuItem { Header = "Create" };
        foreach (var kind in StudioHierarchy.Kinds) create.Items.Add(Item(kind, () => studio.Create(kind)));
        return new Menu
        {
            VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent,
            Items =
            {
                new MenuItem
                {
                    Header = "_File",
                    Items =
                    {
                        NewProjectMenu(), OpenProjectMenu(), NewSceneMenu(), DemoMenu(),
                        Item("Open scene…", () => RunStudio(OpenFile)), new Separator(),
                        Item(studio.EditingPrefab ? "Save prefab" : "Save scene", () => SaveStudio(false), "Ctrl+S"),
                        Item(studio.EditingPrefab ? "Save prefab as…" : "Save scene as…", () => SaveStudio(true)),
                        Item("Save selection as prefab…", () => RunStudio(() => Preset(true))),
                        Item("Save material as…", () => RunStudio(() => Preset(false))), new Separator(),
                        Item("Import assets…", ImportAssets), Item("Project settings", () => studio.Select(null)),
                        Item("Build Windows player…", () => RunStudio(() => BuildWindows(false))),
                        Item("Build Windows player (ReadyToRun)…", () => RunStudio(() => BuildWindows(true))),
                        CancelBuildMenu(),
                        Item("Triangle sample", () => RunStudio(() => ChangeScene(null, null, triangle: true))),
                        new Separator(), Item("Exit", Close),
                    },
                },
                new MenuItem
                {
                    Header = "_Edit",
                    Items =
                    {
                        Item("Undo", () => studio.Undo(), "Ctrl+Z"), Item("Redo", () => studio.Undo(true), "Ctrl+Y"),
                        new Separator(), create, Item("Duplicate", studio.Duplicate, "Ctrl+D"), Item("Delete", studio.Delete, "Delete"),
                        Item("Move to root", () => studio.Reparent(null)), Item("Frame selection", () => studio.Focus(), "F"),
                    },
                },
                new MenuItem
                {
                    Header = "_View",
                    Items =
                    {
                        FontSizeMenu, new Separator(),
                        Item("Scene", () => studio.SetGame(false)), Item("Game", () => studio.SetGame(true)),
                        Item("Toggle grid", _workspace.ToggleGrid, "Ctrl+G"), Item("Reset camera", _workspace.ResetView, "Ctrl+0"),
                        Item("Reset layout", _workspace.ResetLayout), Item("Scene settings", () => studio.Select(null)),
                        Item("Timeline", () => _workspace.DockFactory.SetActiveDockable(_workspace.DockFactory.Timeline!)),
                        Item("Profiler", () => _workspace.DockFactory.SetActiveDockable(_workspace.DockFactory.Profiler!)),
                    },
                },
                LiveMenu(studio),
                ToolsMenu,
            },
        };
    }

    private async void RunStudio(Func<Task> action)
    {
        try { await action(); }
        catch (Exception error) { _workspace.Log(error.GetBaseException().Message, LogLevel.Error); }
    }

    internal void ChooseProject(bool create) => RunStudio(async () =>
    {
        using var folder = (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = create ? "Choose an empty project folder" : "Open Toy3D project folder", AllowMultiple = false,
        })).FirstOrDefault();
        if (folder?.TryGetLocalPath() is not { } path || _shuttingDown) return;
        await ChangeScene(create ? StarterProject.Create(path) : new ProjectPaths(path), null);
    });

    internal void OpenStudioScene(string file) => RunStudio(() => ChangeScene(null, file));

    private async Task OpenFile()
    {
        using var file = (await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open scene or prefab", AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Toy3D scene or prefab") { Patterns = ["*.toy3d", "*.prefab"] }],
        })).FirstOrDefault();
        if (file?.TryGetLocalPath() is { } path && !_shuttingDown) await ChangeScene(null, path);
    }

    internal async Task ChangeScene(ProjectPaths? project, string? file, bool empty = false, bool triangle = false)
    {
        if (_changing || _shuttingDown) return;
        _changing = true;
        try
        {
            if (!await CanLeave()) return;
            if (file != null)
            {
                triangle = SceneLoading.IsTriangle(file);
                if (!triangle) project ??= SceneLoading.FindProject(file);
            }
            if (triangle)
            {
                if (file == null) _workspace.ResetScene();
                else _workspace.OpenScene(file);
            }
            var next = triangle ? null : new StudioSession(_workspace, project, file, empty);
            await _workspace.SwitchSceneAsync(next);
            CreateGUI();
        }
        finally { _changing = false; }
    }

    internal void ImportAssets() => RunStudio(async () =>
    {
        if (_workspace.Studio is not { Project: not null } studio) throw new InvalidOperationException("Open a project first.");
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import into Assets", AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Assets") { Patterns = ["*.fbx", "*.glb", "*.gltf",
                "*.png", "*.jpg", "*.jpeg", "*.tga", "*.bmp", "*.webp", "*.hdr", "*.texgraph",
                "*.wav", "*.anim", "*.shader", "*.shadergraph", "*.glsl", "*.inc", "*.prefab", "*.material"] }],
        });
        foreach (var file in files)
        {
            using (file)
                if (file.TryGetLocalPath() is { } path && !_shuttingDown) studio.Guard(() => studio.Import(path));
        }
    });

    private CancellationTokenSource? _buildCancellation;
    private Task _publication = Task.CompletedTask;
    private MenuItem? _cancelBuild;

    private MenuItem CancelBuildMenu()
    {
        _cancelBuild = Item("Cancel Windows build", () => RunStudio(CancelWindowsBuild));
        _cancelBuild.IsVisible = _buildCancellation != null;
        _cancelBuild.IsEnabled = _buildCancellation?.IsCancellationRequested != true;
        return _cancelBuild;
    }

    private async Task CancelWindowsBuild()
    {
        if (_buildCancellation is not { } cancellation) return;
        var pending = _publication;
        if (_cancelBuild != null) _cancelBuild.IsEnabled = false;
        try { await cancellation.CancelAsync(); }
        catch (AggregateException error) { _workspace.Log(error.GetBaseException().Message, LogLevel.Error); }
        await pending;
    }

    private StudioSession BuildProject()
    {
        if (_buildCancellation != null) throw new InvalidOperationException("A build is already in progress.");
        if (_workspace.Studio is not { Project: not null } studio) throw new InvalidOperationException("Open a project first.");
        if (studio.Document.Playing || studio.Document.Editing || studio.Dirty)
            throw new InvalidOperationException("Stop playback and save changes before building.");
        return studio;
    }

    private async Task BuildWindows(bool readyToRun)
    {
        var studio = BuildProject();
        using var folder = (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose a parent folder for a new Windows build", AllowMultiple = false,
        })).FirstOrDefault();
        if (folder?.TryGetLocalPath() is not { } path || _shuttingDown || studio != _workspace.Studio) return;
        await PublishWindows(Path.Combine(path, $"Windows-{DateTime.Now:yyyyMMdd-HHmmss}"), readyToRun);
    }

    internal Task PublishWindows(string destination, bool readyToRun)
    {
        var studio = BuildProject();
        return _publication = Publish();

        async Task Publish()
        {
            using var cancellation = new CancellationTokenSource();
            _buildCancellation = cancellation;
            if (_cancelBuild != null) _cancelBuild.IsVisible = _cancelBuild.IsEnabled = true;
            try
            {
                _workspace.Log(readyToRun ? "Building Windows x64 player with ReadyToRun…" : "Building Windows x64 player…");
                var game = await studio.BuildWindowsAsync(destination, readyToRun, cancellation.Token);
                if (!_shuttingDown) _workspace.Log($"Built {game}", LogLevel.Ready);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                if (!_shuttingDown) _workspace.Log("Windows build canceled.");
            }
            catch (Exception error) { _workspace.Log(error.GetBaseException().Message, LogLevel.Error); }
            finally
            {
                _buildCancellation = null;
                if (_cancelBuild != null) _cancelBuild.IsVisible = false;
            }
        }
    }

    private void SaveStudio(bool saveAs) => RunStudio(async () => { await SaveAsync(saveAs); });

    internal async Task<bool> SaveAsync(bool saveAs)
    {
        var studio = _workspace.Studio!;
        string? path = saveAs ? null : studio.FileName;
        path ??= await Destination(studio, studio.EditingPrefab ? "prefab" : "toy3d", studio.Name);
        if (path == null || studio != _workspace.Studio) return false;
        if (studio.Save(path) is not { } review) return true;
        var dialog = new MergeWindow(studio.Name, review);
        var choices = await dialog.ShowDialog<MergeChoice[]?>(this);
        if (choices == null || studio != _workspace.Studio) return false;
        return studio.Save(path, review, choices) == null;
    }

    private async Task Preset(bool prefab)
    {
        var studio = _workspace.Studio!;
        if (studio.Document.Selected.ToArray() is not [var node]) throw new InvalidOperationException("Select one object.");
        if (await Destination(studio, prefab ? "prefab" : "material", node.Name) is { } file) studio.SavePreset(file, prefab);
    }

    private async Task<string?> Destination(StudioSession studio, string extension, string name)
    {
        using var folder = studio.Project == null ? null : await StorageProvider.TryGetFolderFromPathAsync(studio.Project.Sources);
        using var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = $"Save {extension}", SuggestedStartLocation = folder,
            DefaultExtension = extension, SuggestedFileName = $"{Path.GetFileName(name)}.{extension}",
            ShowOverwritePrompt = true, FileTypeChoices = [new FilePickerFileType(extension) { Patterns = [$"*.{extension}"] }],
        });
        return file?.TryGetLocalPath();
    }

    private async Task<bool> CanLeave()
    {
        if (_workspace.Studio is not { Dirty: true } studio || Arguments.Contains("--smoke-test")) return true;
        var dialog = new Window
        {
            Title = "Unsaved changes", Width = 375, Height = 144, CanResize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Classes = { "toolDialog" },
        };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(18), Spacing = 16,
            Children =
            {
                new TextBlock { Text = $"Save changes to {studio.Name}?", TextWrapping = TextWrapping.Wrap },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 7,
                    Children =
                    {
                        ActionButton("Cancel", () => dialog.Close(0)), ActionButton("Discard", () => dialog.Close(1)),
                        ActionButton("Save", () => dialog.Close(2), primary: true),
                    },
                },
            },
        };
        try
        {
            int choice = await dialog.ShowDialog<int>(this);
            if (choice == 2 && _workspace.Playing) _workspace.Playing = false;
            return choice == 1 || choice == 2 && await SaveAsync(false);
        }
        catch (Exception e) { studio.Error(e); return false; }
    }
}
