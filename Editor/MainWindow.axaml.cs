using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
        DataContext = _workspace;
        if (Environment.GetCommandLineArgs().Contains("--smoke-test"))
            Opened += async (_, _) => await ExerciseAsync();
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

    private async Task ExerciseAsync()
    {
        try
        {
            await WaitForFrameAsync(0);
            await Task.Delay(350);
            var initialSize = _workspace.Resolution;
            var shader = this.GetVisualDescendants().OfType<Button>()
                .First(button => button.CommandParameter is "triangle.vert");
            shader.Command?.Execute(shader.CommandParameter);
            if (!_workspace.InspectingAsset || !_workspace.Source.Contains("gl_Position"))
                throw new InvalidOperationException("Vertex shader preview failed.");
            await Task.Delay(200);
            _workspace.SelectTriangle();
            var frame = _workspace.Frames;
            _workspace.Visible = false;
            await WaitForFrameAsync(frame);
            _workspace.Visible = true;
            _workspace.Rotation = 15;
            _workspace.ZoomOut();
            _workspace.Playing = true;
            await WaitForFrameAsync(_workspace.Frames + 24);
            Width = 1100;
            Height = 720;
            _workspace.AllocatorIndex = 3;
            await WaitForFrameAsync(_workspace.Frames + 24);
            if (_workspace.Resolution == initialSize)
                throw new InvalidOperationException("Scene size did not change with the window.");
            frame = _workspace.Frames;
            _workspace.ResetScene();
            await WaitForFrameAsync(frame);
            frame = _workspace.Frames;
            _workspace.ResetLayout();
            await WaitForFrameAsync(frame);
            await Task.Delay(250);
            Console.WriteLine($"[Editor] Smoke test passed. {_workspace.Frames} frames, {_workspace.Resolution}.");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Environment.ExitCode = 1;
        }
        finally { Close(); }
    }

    private async Task WaitForFrameAsync(long previous)
    {
        for (int i = 0; i < 200; i++)
        {
            if (_workspace.Error != null) throw new InvalidOperationException(_workspace.Error);
            if (_workspace.Frames > previous) return;
            await Task.Delay(50);
        }
        throw new TimeoutException("The Scene did not present a frame.");
    }
}
