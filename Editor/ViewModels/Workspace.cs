using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Controls;
using VulkanMemory;

namespace Toy3D.Editor.ViewModels;

public sealed partial class Workspace : ObservableObject
{
    private readonly Stopwatch _preview = new();
    private readonly WorkspaceFactory _factory;
    private readonly HashSet<IAsyncDisposable> _viewports = [];

    public Workspace()
    {
        _factory = new WorkspaceFactory(this);
        Layout = _factory.CreateLayout();
        _factory.InitLayout(Layout);
        Log("Loaded Triangle scene");
    }

    [ObservableProperty] public partial IRootDock Layout { get; private set; }
    [ObservableProperty] public partial bool Playing { get; set; }
    [ObservableProperty] public partial bool Visible { get; set; } = true;
    [ObservableProperty] public partial decimal X { get; set; }
    [ObservableProperty] public partial decimal Y { get; set; }
    [ObservableProperty] public partial decimal Scale { get; set; } = 1;
    [ObservableProperty] public partial decimal Rotation { get; set; }
    [ObservableProperty] public partial int AllocatorIndex { get; set; }
    [ObservableProperty] public partial int Zoom { get; set; } = 100;
    [ObservableProperty] public partial string Device { get; set; } = "Connecting to Vulkan…";
    [ObservableProperty] public partial string Resolution { get; set; } = "—";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }
    [ObservableProperty] public partial string? SelectedAsset { get; set; }
    [ObservableProperty] public partial string Source { get; private set; } = string.Empty;

    public string[] AllocatorNames { get; } = ["TLSF", "First Fit", "Linear", "Buddy"];
    public string[] Assets { get; } = ["triangle.vert", "triangle.frag", "vulkan-profiles.json"];
    public ObservableCollection<string> Messages { get; } = [];
    public long Frames { get; internal set; }
    public string ZoomLabel => $"{Zoom}%";
    public string PreviewLabel => Playing ? "Stop" : "Play";
    public bool InspectingAsset => SelectedAsset != null;
    public bool HasError => Error != null;

    internal BufferRanges.AllocationStrategy Allocator => AllocatorIndex switch
    {
        1 => BufferAlgorithms.FirstFit,
        2 => BufferAlgorithms.Linear,
        3 => BufferAlgorithms.Buddy,
        _ => BufferAlgorithms.Tlsf,
    };

    internal TriangleTransform Transform => new((float)X, (float)Y, (float)Scale * Zoom / 100f,
        (float)Rotation + (float)(_preview.Elapsed.TotalSeconds * 45 % 360));

    partial void OnPlayingChanged(bool value)
    {
        if (value) _preview.Restart();
        else _preview.Reset();
        OnPropertyChanged(nameof(PreviewLabel));
        Log(value ? "Preview started" : "Preview stopped");
    }

    partial void OnZoomChanged(int value) => OnPropertyChanged(nameof(ZoomLabel));

    partial void OnSelectedAssetChanged(string? value) => OnPropertyChanged(nameof(InspectingAsset));

    [RelayCommand]
    public void Inspect(string asset)
    {
        if (!Assets.Contains(asset)) return;
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "resources", asset);
            if (new FileInfo(path).Length > 1_048_576) throw new IOException("File exceeds preview limit.");
            Source = File.ReadAllText(path);
            SelectedAsset = asset;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"Cannot read {asset}: {ex.Message}");
        }
    }

    [RelayCommand] public void SelectTriangle() => SelectedAsset = null;
    [RelayCommand] public void TogglePreview() => Playing = !Playing;
    [RelayCommand] public void ZoomIn() => Zoom = Math.Min(Zoom + 10, 300);
    [RelayCommand] public void ZoomOut() => Zoom = Math.Max(Zoom - 10, 20);
    [RelayCommand] public void ResetView() => Zoom = 100;
    [RelayCommand] public void ClearConsole() => Messages.Clear();

    [RelayCommand]
    public void ResetTransform()
    {
        X = Y = Rotation = 0;
        Scale = 1;
    }

    [RelayCommand]
    public void ResetScene()
    {
        Playing = false;
        Visible = true;
        SelectTriangle();
        ResetView();
        ResetTransform();
        Log("Scene reset");
    }

    [RelayCommand]
    public void ResetLayout()
    {
        if (Layout.Close.CanExecute(null)) Layout.Close.Execute(null);
        var next = _factory.CreateLayout();
        _factory.InitLayout(next);
        Layout = next;
    }

    internal void Log(string message)
    {
        Messages.Insert(0, $"{DateTime.Now:HH:mm:ss}    {message}");
        if (Messages.Count > 200) Messages.RemoveAt(Messages.Count - 1);
        Console.WriteLine($"[Editor] {message}");
    }

    internal void Register(IAsyncDisposable viewport) => _viewports.Add(viewport);
    internal void Unregister(IAsyncDisposable viewport) => _viewports.Remove(viewport);

    internal async Task ShutdownAsync()
    {
        foreach (var viewport in _viewports.ToArray()) await viewport.DisposeAsync();
        if (Layout.Close.CanExecute(null)) Layout.Close.Execute(null);
    }
}
