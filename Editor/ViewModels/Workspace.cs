using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Numerics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Controls;
using Toy3D.Core.Reflection;
using Toy3D.Shaders;
using Toy3D.Editor.Studio;
using VulkanMemory;

namespace Toy3D.Editor.ViewModels;

public enum SceneTool { Select, Move, Rotate, Scale }
public enum LogLevel { Info, Ready, Error }
public sealed record LogEntry(string Time, string Message, LogLevel Level);

public sealed partial class ProjectAsset(string name, string icon) : ObservableObject
{
    public string Name { get; } = name;
    public string Icon { get; } = icon;
    [ObservableProperty] public partial bool Selected { get; set; }
}

public sealed partial class Workspace : ObservableObject
{
    private readonly Stopwatch _preview = new();
    private int _steps;
    private readonly WorkspaceFactory _factory;
    private readonly TriangleDocument _document = new();
    internal EngineTypeInfo TriangleSchema => _document.Schema;
    internal ShaderVariant TriangleVariant => _document.Variant;
    internal StudioSession? Studio { get; private set; }
    public string SceneName => Studio is { } studio ? studio.Name + (studio.Dirty ? " *" : "") + studio.LiveLabel : "Main Scene";
    public int ViewRevision { get; private set; }
    [ObservableProperty] public partial string Metrics { get; set; } = "";

    internal void RedrawScene()
    {
        ViewRevision++;
        OnPropertyChanged(nameof(ViewRevision));
    }

    internal async Task SwitchSceneAsync(StudioSession? next)
    {
        Playing = false;
        var previous = Studio;
        if (previous != null) previous.Changed -= UpdateSceneName;
        foreach (var viewport in _viewports.ToArray()) await viewport.DisposeAsync();
        if (previous != null) await previous.DisposeAsync();
        Studio = next;
        if (next != null) next.Changed += UpdateSceneName;
        Tool = next == null ? SceneTool.Select : SceneTool.Move;
        Metrics = "";
        Error = null;
        UpdateSceneName();
        ResetLayout();
        Log($"Opened {SceneName}", LogLevel.Ready);
    }

    internal void UpdateSceneName() => OnPropertyChanged(nameof(SceneName));

    internal WorkspaceFactory DockFactory => _factory;
    private readonly HashSet<IAsyncDisposable> _viewports = [];

    public Workspace()
    {
        _factory = new WorkspaceFactory(this);
        Layout = _factory.CreateLayout();
        _factory.InitLayout(Layout);
        Log("Loaded Triangle scene");
        StartScripts();
    }

    [ObservableProperty] public partial IRootDock Layout { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Animating))]
    public partial bool Playing { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Animating))]
    public partial bool Paused { get; private set; }
    [ObservableProperty] public partial bool ShowGrid { get; set; } = true;
    [ObservableProperty] public partial bool HierarchyOpen { get; private set; } = true;
    [ObservableProperty] public partial bool ResourcesOpen { get; private set; } = true;
    [ObservableProperty] public partial SceneTool Tool { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MatchesFilter))]
    public partial string? Filter { get; set; }
    public bool Visible
    {
        get => _document.Triangle.Visible;
        set => SetProperty(Visible, value, _document.Triangle, static (item, next) => item.Visible = next);
    }
    public decimal X
    {
        get => _document.Triangle.X;
        set => SetProperty(X, value, _document.Triangle, static (item, next) => item.X = next);
    }
    public decimal Y
    {
        get => _document.Triangle.Y;
        set => SetProperty(Y, value, _document.Triangle, static (item, next) => item.Y = next);
    }
    public decimal Scale
    {
        get => _document.Triangle.Scale;
        set => SetProperty(Scale, value, _document.Triangle, static (item, next) => item.Scale = next);
    }
    public decimal Rotation
    {
        get => _document.Triangle.Rotation;
        set => SetProperty(Rotation, value, _document.Triangle, static (item, next) => item.Rotation = next);
    }
    [ObservableProperty] public partial int AllocatorIndex { get; set; }
    [ObservableProperty] public partial int Zoom { get; set; } = 100;
    [ObservableProperty] public partial string Device { get; set; } = "Connecting to Vulkan…";
    [ObservableProperty] public partial string Resolution { get; set; } = "—";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }
    [ObservableProperty] public partial string? SelectedAsset { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasShader), nameof(ShowingShader))]
    public partial ShaderInterface? InspectedShader { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowingShader), nameof(ShaderViewLabel))]
    public partial bool ShaderSourceVisible { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(LineNumbers))]
    public partial string Source { get; private set; } = string.Empty;

    public string[] AllocatorNames { get; } = ["TLSF", "First Fit", "Linear", "Buddy"];
    public ProjectAsset[] Assets { get; } = ReadAssets();

    private static ProjectAsset[] ReadAssets()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "resources");
        if (!Directory.Exists(directory)) return [];
        var assets = new List<ProjectAsset>();
        foreach (var (extension, icon) in new[] { ("shader", "Code"), ("glsl", "Code"), ("inc", "Code") })
            foreach (var path in Directory.EnumerateFiles(directory, "*." + extension).Order(StringComparer.Ordinal))
                assets.Add(new(Path.GetFileName(path), icon));
        assets.Add(new("vulkan-profiles.json", "Json"));
        return assets.ToArray();
    }

    public SceneTool[] Tools { get; } = Enum.GetValues<SceneTool>();
    public ObservableCollection<LogEntry> Messages { get; } = [];
    public long Frames { get; internal set; }
    public bool MatchesFilter => "Main Scene Triangle".Contains(Filter?.Trim() ?? "", StringComparison.OrdinalIgnoreCase);
    public bool Animating => Playing && !Paused;
    public string ZoomLabel => $"{Zoom}%";
    public string PreviewLabel => Playing ? "Stop" : "Play";
    public string LineNumbers => string.Join('\n', Enumerable.Range(1, Source.AsSpan().TrimEnd().Count('\n') + 1));
    public bool InspectingAsset => SelectedAsset != null;
    public bool HasShader => InspectedShader != null;
    public bool ShowingShader => HasShader && !ShaderSourceVisible;
    public string ShaderViewLabel => ShaderSourceVisible ? "Properties" : "Source";
    public bool HasError => Error != null;

    internal BufferRanges.AllocationStrategy Allocator => AllocatorIndex switch
    {
        1 => BufferAlgorithms.FirstFit,
        2 => BufferAlgorithms.Linear,
        3 => BufferAlgorithms.Buddy,
        _ => BufferAlgorithms.Tlsf,
    };

    internal TriangleTransform Transform => _scene.Evaluate(
        _document.Triangle.Transform(Zoom / 100f),
        _preview.Elapsed.TotalSeconds + _steps / 60.0, Playing);

    partial void OnPlayingChanged(bool value)
    {
        if (Studio is { } session)
        {
            if (value && session.Document.Playing) return;
            try { session.Play(value); }
            catch (Exception error)
            {
                session.Error(error);
                if (value != session.Document.Playing)
                {
                    Playing = !value;
                    return;
                }
            }
        }
        _steps = 0;
        Paused = false;
        if (value) _preview.Restart();
        else _preview.Reset();
        OnPropertyChanged(nameof(PreviewLabel));
        Log(value ? "Preview started" : "Preview stopped");
    }

    partial void OnZoomChanged(int value) => OnPropertyChanged(nameof(ZoomLabel));

    partial void OnSelectedAssetChanged(string? value)
    {
        foreach (var asset in Assets) asset.Selected = value == asset.Name;
        OnPropertyChanged(nameof(InspectingAsset));
    }

    [RelayCommand]
    public void TogglePause()
    {
        if (!Playing) return;
        Paused = !Paused;
        Studio?.Pause(Paused);
        if (Paused) _preview.Stop();
        else _preview.Start();
        Log(Paused ? "Preview paused" : "Preview resumed");
    }

    [RelayCommand]
    public void Step()
    {
        if (!Playing) return;
        if (!Paused) TogglePause();
        if (Studio is { } session) { session.Guard(session.Step); return; }
        _steps++;
        OnPropertyChanged(nameof(Transform));
    }

    [RelayCommand]
    public void Inspect(string asset)
    {
        if (!Assets.Any(file => file.Name == asset)) return;
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "resources", asset);
            if (new FileInfo(path).Length > 1_048_576) throw new IOException("File exceeds preview limit.");
            Source = File.ReadAllText(path);
            InspectedShader = null;
            ShaderSourceVisible = false;
            SelectedAsset = asset;
            if (Path.GetExtension(asset) == ".shader")
            {
                var variant = asset == "triangle.shader" ? TriangleVariant : ShaderVariant.Load(Path.ChangeExtension(path, null));
                InspectedShader = variant.Interface;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Log($"Cannot read {asset}: {ex.Message}", LogLevel.Error);
        }
    }

    internal void SelectKeyword(ShaderKeywordSet set, string keyword)
    {
        if (InspectedShader is not { } shader || SelectedAsset is not { } asset ||
            !shader.Definition.KeywordSets.Contains(set) || !set.Keywords.Contains(keyword)) return;
        var enabled = shader.Definition.EnabledKeywords;
        if ((enabled.FirstOrDefault(set.Keywords.Contains) ?? ShaderKeywordSet.Off) == keyword) return;
        var keywords = enabled.Except(set.Keywords).ToList();
        if (keyword != ShaderKeywordSet.Off) keywords.Add(keyword);
        try
        {
            var stem = Path.Combine(AppContext.BaseDirectory, "resources", Path.GetFileNameWithoutExtension(asset));
            var selected = asset == "triangle.shader" ? _document.SelectKeywords(keywords) : ShaderVariant.Load(stem, keywords);
            InspectedShader = selected.Interface;
            if (asset == "triangle.shader") OnPropertyChanged(nameof(TriangleVariant));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Log($"Cannot select keyword '{keyword}': {ex.Message}", LogLevel.Error);
        }
    }

    [RelayCommand] public void ToggleShaderSource() => ShaderSourceVisible = !ShaderSourceVisible;

    [RelayCommand]
    public void SelectTriangle()
    {
        InspectedShader = null;
        SelectedAsset = null;
        HierarchyOpen = true;
        ClearFilter();
    }
    [RelayCommand] public void TogglePreview() => Playing = !Playing;
    [RelayCommand] public void ToggleVisibility() => Visible = !Visible;
    [RelayCommand] public void ToggleGrid() => ShowGrid = !ShowGrid;
    [RelayCommand] public void ToggleHierarchy() => HierarchyOpen = !HierarchyOpen;
    [RelayCommand] public void ToggleResources() => ResourcesOpen = !ResourcesOpen;
    [RelayCommand] public void ClearFilter() => Filter = null;
    [RelayCommand] public void ZoomIn()
    {
        if (Studio != null) Studio.Zoom(1);
        else Zoom = Math.Min(Zoom + 10, 300);
    }
    [RelayCommand] public void ZoomOut()
    {
        if (Studio != null) Studio.Zoom(-1);
        else Zoom = Math.Max(Zoom - 10, 20);
    }
    [RelayCommand] public void ResetView()
    {
        if (Studio != null) Studio.Focus(reset: true);
        else Zoom = 100;
    }
    [RelayCommand] public void ClearConsole() => Messages.Clear();

    public void Nudge(decimal x = 0, decimal y = 0, decimal degrees = 0)
    {
        if (Studio is { } studio)
        {
            studio.Edit(_ =>
            {
                var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, float.DegreesToRadians((float)degrees));
                foreach (var node in studio.Roots())
                {
                    node.Transform.Position += new Vector3((float)x, (float)y, 0);
                    node.Transform.Rotation = Quaternion.Normalize(node.Transform.Rotation * rotation);
                }
            });
            return;
        }
        X = Math.Clamp(X + x, -2, 2);
        Y = Math.Clamp(Y + y, -2, 2);
        if (degrees != 0) Rotation = (Rotation + degrees) % 360;
    }

    [RelayCommand]
    public void ResetTransform()
    {
        if (Studio is { } studio)
        {
            studio.Edit(_ =>
            {
                foreach (var node in studio.Roots()) node.Transform.Local = Core.Geometry.Transform3.Identity;
            });
            return;
        }
        X = Y = Rotation = 0;
        Scale = 1;
    }

    internal void SaveScene(string path)
    {
        _document.Save(path);
        Log($"Saved {Path.GetFileName(path)}", LogLevel.Ready);
    }

    internal void OpenScene(string path)
    {
        _document.Load(path);
        Playing = false;
        SelectTriangle();
        OnPropertyChanged(nameof(X));
        OnPropertyChanged(nameof(Y));
        OnPropertyChanged(nameof(Rotation));
        OnPropertyChanged(nameof(Scale));
        OnPropertyChanged(nameof(Visible));
        OnPropertyChanged(nameof(TriangleVariant));
        Log($"Opened {Path.GetFileName(path)}", LogLevel.Ready);
    }

    [RelayCommand]
    public void ResetScene()
    {
        Playing = false;
        Visible = true;
        SelectTriangle();
        if (!TriangleVariant.IsDefault)
        {
            _document.SelectKeywords();
            OnPropertyChanged(nameof(TriangleVariant));
        }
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

    internal void Log(string message, LogLevel level = LogLevel.Info)
    {
        Messages.Insert(0, new LogEntry(DateTime.Now.ToString("HH:mm:ss"), message, level));
        if (Messages.Count > 200) Messages.RemoveAt(Messages.Count - 1);
        Console.WriteLine($"[Editor] {message}");
    }

    internal void Register(IAsyncDisposable viewport) => _viewports.Add(viewport);
    internal void Unregister(IAsyncDisposable viewport) => _viewports.Remove(viewport);

    internal async Task ShutdownAsync()
    {
        StopScripts();
        foreach (var viewport in _viewports.ToArray()) await viewport.DisposeAsync();
        if (Studio != null) await Studio.DisposeAsync();
        _document.Dispose();
        if (Layout.Close.CanExecute(null)) Layout.Close.Execute(null);
    }
}
