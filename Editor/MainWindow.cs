using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Dock.Avalonia.Controls;
using Toy3D.Editor.Theme;
using Toy3D.Editor.ViewModels;
using Toy3D.Editor.Views;
using static Toy3D.Editor.Theme.ControlStyles;
using static Toy3D.Editor.Theme.Palette;
using static Toy3D.Editor.Views.EditorUI;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;

namespace Toy3D.Editor;

public sealed partial class MainWindow : Window
{
    private readonly Workspace _workspace = new();
    private readonly EditorToolHost _tools;
    private readonly Grid _toolbar = new() { Background = Frame, Margin = new Thickness(3, 0, 3, 2) };
    private readonly Grid _status = new()
    {
        [Grid.RowProperty] = 2, ColumnDefinitions = new("Auto,Auto,Auto,*,Auto,Auto"),
        Background = Frame, Margin = new Thickness(5, 0, 5, 0),
    };
    private bool _shuttingDown;
    private bool _disposed;

    internal MenuItem FontSizeMenu { get; } = new() { Name = "FontSizeMenu", Header = "Font size" };
    internal MenuItem ToolsMenu { get; } = new() { Name = "ToolsMenu", Header = "_Tools" };
    internal Button ToolError { get; } = new()
    {
        Name = "ToolError", Classes = { "flat" }, IsVisible = false, Foreground = Red,
        Height = 19, Margin = new Thickness(0, 0, 8, 0), Content = "C# error · Show console",
        [DockPanel.DockProperty] = Avalonia.Controls.Dock.Right,
    };

    public MainWindow()
    {
        Title = "Main Scene — Toy3D Editor";
        Width = 1360;
        Height = 860;
        MinWidth = 960;
        MinHeight = 640;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Frame;
        Foreground = Text;
        DataContext = _workspace;
        bool smokeTest = Environment.GetCommandLineArgs().Contains("--smoke-test");
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var preferences = smokeTest || local.Length == 0 ? null : Path.Combine(local, "Toy3D", "Editor");
        EditorTypography.Configure(FontSizeMenu, Application.Current!.Resources, preferences,
            message => _workspace.Log(message, LogLevel.Error));
        var logo = (IImage)Application.Current.Resources["Brand"]!;
        using var icon = new RenderTargetBitmap(new PixelSize(64, 64));
        using (var drawing = icon.CreateDrawingContext())
            drawing.DrawImage(logo, new Rect(6, 3, 52, 58));
        Icon = new WindowIcon(icon);
        ConfigureCommands();
        ConfigureStudio();
        ConfigureStyles();
        CreateGUI();
        Content = new Grid
        {
            RowDefinitions = new("52,*,29"),
            Children =
            {
                _toolbar,
                new DockControl { Margin = new Thickness(6, 0), [Grid.RowProperty] = 1, [!DockControl.LayoutProperty] = Read(w => w.Layout) },
                _status,
            },
        };

        var directory = Directory.Exists(HotReload.ScriptSources.Root)
            ? Path.Combine(HotReload.ScriptSources.Root, "Editor")
            : Path.Combine(AppContext.BaseDirectory, "Scripts", "Editor");
        if (smokeTest && Environment.GetCommandLineArgs().Contains("--tools"))
        {
            var test = new EditorToolSmokeTest(this, _workspace);
            _tools = new EditorToolHost(this, _workspace, test.Prepare(directory));
            Opened += async (_, _) => await test.RunAsync();
            return;
        }

        _tools = new EditorToolHost(this, _workspace, directory);
        if (smokeTest && !StudioLaunch)
            Opened += async (_, _) => await new EditorSmokeTest(this, _workspace).RunAsync();
    }

    private void ConfigureCommands()
    {
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.F5), Command = _workspace.TogglePreviewCommand });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.F6), Command = _workspace.TogglePauseCommand });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.F7), Command = _workspace.StepCommand });
        KeyBindings.Add(new KeyBinding { Gesture = KeyGesture.Parse("Ctrl+G"), Command = _workspace.ToggleGridCommand });
        KeyBindings.Add(new KeyBinding { Gesture = KeyGesture.Parse("Ctrl+0"), Command = _workspace.ResetViewCommand });
    }

    private void ConfigureStyles()
    {
        static Selector Play(Selector? s) => s.OfType<Button>().Class("play");
        Styles.Add(For(s => s.OfType<Menu>().Child().OfType<MenuItem>(),
            (MenuItem.ForegroundProperty, Secondary), (MenuItem.PaddingProperty, new Thickness(10, 6))));
        Styles.Add(For(Play, (Button.ForegroundProperty, Brush.Parse("#19162E")), (Button.BackgroundProperty, Highlight)));
        Styles.Add(For(s => Play(s).Class(":pointerover").Template().OfType<ContentPresenter>(),
            (ContentPresenter.BackgroundProperty, Brush.Parse("#CABFFF"))));
        Styles.Add(For(s => Play(s).Class("running"), (Button.BackgroundProperty, Red)));
        Styles.Add(For(s => Play(s).Class("running").Class(":pointerover").Template().OfType<ContentPresenter>(),
            (ContentPresenter.BackgroundProperty, Brush.Parse("#FF9EB2"))));
    }

    // Keep the live dock tree and the menu entries owned by the tool host and font settings.
    internal void CreateGUI()
    {
        if (FontSizeMenu.Parent is ItemsControl view) view.Items.Remove(FontSizeMenu);
        if (ToolsMenu.Parent is ItemsControl menu) menu.Items.Remove(ToolsMenu);
        if (ToolError.Parent is DockPanel status) status.Children.Remove(ToolError);
        _toolbar.Children.Clear();
        _status.Children.Clear();
        _toolbar.Children.AddRange(Toolbar());
        _status.Children.AddRange(StatusBar());
    }

    private Control[] Toolbar() =>
    [
        new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(11, 0),
            Children =
            {
                new Image { Name = "Logo", Source = (IImage)Application.Current!.Resources["Brand"]!, Width = 23, Height = 26 },
                new TextBlock
                {
                    Text = "Toy3D", Margin = new Thickness(9, 0, 10, 0), FontSize = 17, LetterSpacing = -0.5,
                    FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center,
                },
                new Border { Classes = { "divider" }, Height = 20 },
                MainMenu(),
            },
        },
        Playback(),
        LayoutActions(),
    ];

    private async Task ChooseSceneAsync(bool save)
    {
        var format = new FilePickerFileType("Toy3D scene") { Patterns = ["*.toy3d"] };
        try
        {
            using var file = save
                ? await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Save scene as", SuggestedFileName = "Triangle.toy3d", DefaultExtension = "toy3d",
                    FileTypeChoices = [format], ShowOverwritePrompt = true,
                })
                : (await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "Open scene", AllowMultiple = false, FileTypeFilter = [format],
                })).FirstOrDefault();
            if (file == null || _shuttingDown) return;
            var path = file.TryGetLocalPath() ?? throw new IOException("Choose a local file.");
            if (save) _workspace.SaveScene(path);
            else if (SceneLoading.IsTriangle(path)) _workspace.OpenScene(path);
            else OpenStudioScene(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            ArgumentException or InvalidOperationException or NotSupportedException)
        {
            _workspace.Log(error.Message, ViewModels.LogLevel.Error);
        }
    }

    private Menu MainMenu()
    {
        if (_workspace.Studio is { } session) return StudioMenu(session);
        var open = new MenuItem { Header = "Open scene…" };
        open.Click += async (_, _) => await ChooseSceneAsync(save: false);
        var save = new MenuItem { Header = "Save scene as…" };
        save.Click += async (_, _) => await ChooseSceneAsync(save: true);
        var exit = new MenuItem { Header = "Exit" };
        exit.Click += (_, _) => Close();
        return new Menu
        {
            VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent,
            Items =
            {
                new MenuItem
                {
                    Header = "_File",
                    Items = { NewProjectMenu(), OpenProjectMenu(), NewSceneMenu(), DemoMenu(), new Separator(), open, save, new MenuItem { Header = "Reset scene", Command = _workspace.ResetSceneCommand }, CancelBuildMenu(), new Separator(), exit },
                },
                new MenuItem
                {
                    Header = "_Object",
                    Items =
                    {
                        new MenuItem { Header = "Select Triangle", Command = _workspace.SelectTriangleCommand },
                        new MenuItem { Header = "Toggle visibility", Command = _workspace.ToggleVisibilityCommand },
                        new MenuItem { Header = "Reset transform", Command = _workspace.ResetTransformCommand },
                    },
                },
                new MenuItem
                {
                    Header = "_View",
                    Items =
                    {
                        FontSizeMenu, new Separator(),
                        new MenuItem { Header = "Toggle grid", Command = _workspace.ToggleGridCommand, InputGesture = KeyGesture.Parse("Ctrl+G") },
                        new MenuItem { Header = "Zoom in", Command = _workspace.ZoomInCommand },
                        new MenuItem { Header = "Zoom out", Command = _workspace.ZoomOutCommand },
                        new MenuItem { Header = "Actual size", Command = _workspace.ResetViewCommand, InputGesture = KeyGesture.Parse("Ctrl+0") },
                        new Separator(),
                        new MenuItem { Header = "Reset layout", Command = _workspace.ResetLayoutCommand },
                    },
                },
                ToolsMenu,
            },
        };
    }

    private Border Playback()
    {
        var play = new Button
        {
            Classes = { "flat", "play" }, Width = 76, Command = _workspace.TogglePreviewCommand,
            [ToolTip.TipProperty] = "Play or stop preview (F5)",
            Content = Row(6,
                new PathIcon
                {
                    Width = 9, Height = 10, [!IsVisibleProperty] = Not(w => w.Playing),
                    Data = Geometry.Parse("M0 1Q0 -0.5 1.5 0.4L10 5.2Q11.3 6 10 6.8L1.5 11.6Q0 12.5 0 11Z"),
                },
                new PathIcon
                {
                    Width = 8, Height = 8, Data = Geometry.Parse("M0 0H10V10H0Z"),
                    [!IsVisibleProperty] = Read(w => w.Playing),
                },
                new TextBlock { [!TextBlock.TextProperty] = Read(w => w.PreviewLabel), FontWeight = FontWeight.SemiBold }),
        };
        play.BindClass("running", Read(w => w.Playing), play);
        var pause = new Button
        {
            Classes = { "flat", "tool" }, Command = _workspace.TogglePauseCommand,
            [!IsEnabledProperty] = Read(w => w.Playing), [ToolTip.TipProperty] = "Pause or resume (F6)",
            Content = new PathIcon { Width = 8, Height = 10, Data = Geometry.Parse("M0 0H3V12H0Z M7 0H10V12H7Z") },
        };
        pause.BindClass("selected", Read(w => w.Paused), pause);
        var step = ToolButton("Step", _workspace.StepCommand, "Advance one frame (F7)");
        step.Bind(IsEnabledProperty, Read(w => w.Playing));
        return new Border
        {
            Classes = { "group" }, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Child = Row(4, play, pause, step),
        };
    }

    private StackPanel LayoutActions() => new()
    {
        Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
        Margin = new Thickness(0, 0, 9, 0),
        Children =
        {
            new Glyph { Kind = "Scene", Classes = { "small" }, Foreground = Highlight, Margin = new Thickness(0, 0, 6, 0) },
            new TextBlock { [!TextBlock.TextProperty] = Read(w => w.SceneName), Classes = { "label" }, Margin = new Thickness(0, 0, 6, 0) },
            new Border { Classes = { "divider" } },
            new Button
            {
                Classes = { "flat", "toolAction" }, Height = 29, Command = _workspace.ResetLayoutCommand, [ToolTip.TipProperty] = "Restore default panel layout",
                Content = Row(6, new Glyph { Kind = "Layout" }, new TextBlock { Text = "Reset layout" }),
            },
        },
    };

    private Control[] StatusBar() =>
    [
        new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 5, 0), Spacing = 8,
            Children =
            {
                new Ellipse { Width = 7, Height = 7, Fill = Green, [!IsVisibleProperty] = Not(w => w.HasError) },
                new Ellipse { Width = 6, Height = 6, Fill = Red, [!IsVisibleProperty] = Read(w => w.HasError) },
                Label("Vulkan 1.4"),
            },
        },
        new Border { [Grid.ColumnProperty] = 1, Classes = { "divider" }, Height = 13 },
        new Glyph
        {
            [Grid.ColumnProperty] = 2, Kind = "Gpu", Classes = { "small" },
            Foreground = Muted, Margin = new Thickness(5, 0, 7, 0),
        },
        new DockPanel
        {
            [Grid.ColumnProperty] = 3,
            Children =
            {
                ToolError,
                new TextBlock
                {
                    Classes = { "label" }, TextTrimming = TextTrimming.CharacterEllipsis,
                    [!TextBlock.TextProperty] = Read(w => w.Device),
                },
            },
        },
        new Glyph { [Grid.ColumnProperty] = 4, Kind = "Renderer", Classes = { "small" }, Foreground = Muted },
        new TextBlock
        {
            [Grid.ColumnProperty] = 5, [!TextBlock.TextProperty] = Read(w => w.Resolution),
            Classes = { "label" }, Margin = new Thickness(6, 0, 10, 0),
        },
    ];

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_disposed || e.Cancel) return;
        e.Cancel = true;
        if (_shuttingDown) return;
        _shuttingDown = true;
        if (!await CanLeave()) { _shuttingDown = false; return; }
        try
        {
            await CancelWindowsBuild();
            _tools.Dispose();
            await _workspace.ShutdownAsync();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Environment.ExitCode = 1;
        }
        _disposed = true;
        Dispatcher.UIThread.Post(Close);
    }
}
