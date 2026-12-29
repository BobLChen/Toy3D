using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Toy3D.Editor.Theme;
using Toy3D.Editor.ViewModels;

namespace Toy3D.Editor;

public sealed partial class MainWindow : Window
{
    private readonly Workspace _workspace = new();
    private readonly EditorToolHost _tools;
    private bool _shuttingDown;
    private bool _disposed;

    public MainWindow()
    {
        InitializeComponent();
        bool smokeTest = Environment.GetCommandLineArgs().Contains("--smoke-test");
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var preferences = smokeTest || local.Length == 0 ? null : Path.Combine(local, "Toy3D", "Editor");
        EditorTypography.Configure(FontSizeMenu, Application.Current!.Resources, preferences,
            message => _workspace.Log(message, LogLevel.Error));
        using var icon = new RenderTargetBitmap(new PixelSize(64, 64));
        using (var drawing = icon.CreateDrawingContext())
            drawing.DrawImage(Logo.Source!, new Rect(6, 3, 52, 58));
        Icon = new WindowIcon(icon);
        DataContext = _workspace;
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
        if (smokeTest)
            Opened += async (_, _) => await new EditorSmokeTest(this, _workspace).RunAsync();
    }

    private void ExitClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Close();

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_disposed || e.Cancel) return;
        e.Cancel = true;
        if (_shuttingDown) return;
        _shuttingDown = true;
        try
        {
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
