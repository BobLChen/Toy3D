using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Toy3D.Editor.ViewModels;

namespace Toy3D.Editor;

public sealed partial class MainWindow : Window
{
    private readonly Workspace _workspace = new();
    private bool _shuttingDown;
    private bool _disposed;

    public MainWindow()
    {
        InitializeComponent();
        using var icon = new RenderTargetBitmap(new PixelSize(64, 64));
        using (var drawing = icon.CreateDrawingContext())
            drawing.DrawImage(Logo.Source!, new Rect(6, 3, 52, 58));
        Icon = new WindowIcon(icon);
        DataContext = _workspace;
        if (Environment.GetCommandLineArgs().Contains("--smoke-test"))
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
        try { await _workspace.ShutdownAsync(); }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Environment.ExitCode = 1;
        }
        _disposed = true;
        Dispatcher.UIThread.Post(Close);
    }
}
