using System.Diagnostics;
using System.Numerics;
using Avalonia.Threading;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Core.Geometry;
using Toy3D.Editor.ViewModels;
using Toy3D.Rendering;
using Toy3D.Scenes;
using Toy3D.Scripts;

namespace Toy3D.Editor.Studio;

/// <summary>Editor state lives outside the serialized scene and survives dock view rebuilds.</summary>
internal sealed partial class StudioSession : IAsyncDisposable
{
    private readonly Workspace _host;
    private readonly Stopwatch _clock = new();
    private readonly ProjectWatcher? _watcher;
    private readonly ProjectBuilder? _builder;
    private bool _disposed;
    private bool _game;
    private bool _beforePlay;
    private byte[] _saved;
    private Guid? _asset;
    public SceneDocument Document { get; }
    public SceneWorld World => Document.World;
    public ProjectPaths? Project => _builder?.Paths;
    public AssetManager Assets { get; }
    public SceneFrame Frame { get; }
    public Guid TimelineId { get; set; }
    public double TimelineCursor { get; set; }
    public FrameHistory Profile { get; } = new();
    public string? PendingCapture { get; private set; }
    public string? LastCapture { get; private set; }

    public string? FileName { get; private set; }
    public bool EditingPrefab => FileName != null && ProjectBuilder.KindOf(FileName) == AssetKind.Prefab;
    public string Name => FileName == null ? "Untitled" : Path.GetFileNameWithoutExtension(FileName);
    public bool Dirty { get; private set; }
    public bool Game => _game;
    public bool Local { get; set; }
    public bool Orthographic { get; set; }
    public HashSet<Guid> Collapsed { get; } = [];
    public string Search { get; set; } = "";
    public string Filter { get; set; } = "";
    public AssetRecord? Inspected => _asset is { } id ? Assets.Catalog.Entries.FirstOrDefault(a => a.Id == id) : null;
    public Vector3 Pivot { get; private set; }
    public float Distance { get; private set; } = 8;
    public float Yaw { get; private set; } = 0.53f;
    public float Pitch { get; private set; } = -0.38f;
    public event Action? Changed;

    public StudioSession(Workspace host, ProjectPaths? project, string? file, bool empty = false)
    {
        _host = host;
        if (project != null)
        {
            _builder = new(project);
            _builder.Build();
            if (file == null && !empty && project.Settings.StartupScene is { } relative)
                file = ProjectPaths.Resolve(project.Sources, relative);
        }
        FileName = file;
        Assets = new(project);
        Frame = new(Assets, ProjectRenderPipeline.Asset);
        try
        {
            var scene = file != null ? SceneWorld.Load(file) : SceneWorld.Demo();
            Document = new(scene, Assets, project);
            if (EditingPrefab) SceneMerge.CheckRoot(scene);
            if (empty)
            {
                scene.DeleteMany(scene.Nodes.Where(n => n.Get<MeshFilter>() != null));
                foreach (var material in scene.Materials.ToArray()) scene.DeleteMaterial(material);
            }
            if (!empty && (scene.Settings.PathTracing || scene.Nodes.Any(n => n.Get<Coast>() is { Enabled: true })) &&
                scene.Settings.MainCamera is { } camera)
            {
                _game = true;
                var world = camera.Node.World;
                var forward = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, world));
                Distance = camera.FocusDistance;
                Pivot = world.Translation + forward * Distance;
                Yaw = MathF.Atan2(-forward.X, -forward.Z);
                Pitch = MathF.Asin(Math.Clamp(forward.Y, -1, 1));
            }
            else Document.Select(scene.Nodes.Where(n => n.Get<MeshRenderer>() != null).Take(1).Select(n => n.Id));
            _saved = scene.Serialize();
            if (_builder != null)
                _watcher = new(_builder,
                    result => Dispatcher.UIThread.Post(() =>
                    {
                        if (_disposed || SameCatalog(result.Catalog, Assets.Catalog)) return;
                        Guard(() => Reload(result));
                    }),
                    error => Dispatcher.UIThread.Post(() => { if (!_disposed) Error(error); }));
        }
        catch
        {
            Document?.Dispose();
            Frame.Dispose();
            Assets.Dispose();
            throw;
        }
    }

    private static bool SameCatalog(AssetCatalog left, AssetCatalog right) =>
        left.Entries.Select(a => (a.Id, a.Path, a.Revision)).SequenceEqual(right.Entries.Select(a => (a.Id, a.Path, a.Revision)));

    public void Guard(Action operation)
    {
        if (_disposed) return;
        try { operation(); }
        catch (Exception error)
        {
            if (Document.Editing) Document.EndEdit(false);
            Error(error);
            Refresh();
        }
    }

    public void Error(Exception error) => _host.Log(error.GetBaseException().Message, LogLevel.Error);

    public void Refresh(bool changed = false)
    {
        if (changed)
        {
            var current = Document.EditWorld.Serialize();
            Dirty = !_saved.AsSpan().SequenceEqual(current);
            LiveEdit(current);
        }
        Changed?.Invoke();
        Redraw();
    }

    public void RequestCapture(string path)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (PendingCapture != null) throw new InvalidOperationException("A viewport capture is pending.");
        PendingCapture = Toy3D.Vulkan.RenderDocCapture.CheckDestination(path);
        Redraw();
    }

    public void Render(SceneRenderer scene, int width, int height)
    {
        if (PendingCapture is { } path)
        {
            PendingCapture = null;
            long before = scene.FramesPresented;
            try
            {
                scene.CaptureFrame(Frame, width, height, path);
                LastCapture = path;
                _host.Log($"RenderDoc  ·  {scene.FramesPresented}  ·  {path}", LogLevel.Ready);
            }
            catch (Exception error) when (error is IOException or NotSupportedException or UnauthorizedAccessException or InvalidOperationException)
            {
                Error(error);
                // Keep presenting after a file or layer error. Never signal the shared semaphore twice.
                if (scene.FramesPresented == before) scene.Render(Frame, width, height);
            }
        }
        else scene.Render(Frame, width, height);
    }

    public void Redraw() => _host.RedrawScene();

    public void Edit(Action<SceneWorld> operation)
    {
        Guard(() =>
        {
            if (Document.Playing) throw new InvalidOperationException("Stop playback to edit the scene.");
            Document.Edit(operation);
            _asset = null;
            Refresh(true);
        });
    }

    public void Undo(bool redo = false) => Guard(() =>
    {
        if (redo) Document.Redo(); else Document.Undo();
        _asset = null;
        Refresh(true);
    });

    public void Select(Guid? id, bool toggle = false)
    {
        if (Document.Editing) return;
        _asset = null;
        if (id == null) Document.Select([]);
        else if (toggle && Document.Selection.Contains(id.Value)) Document.Select(Document.Selection.Except([id.Value]));
        else Document.Select(toggle ? Document.Selection.Append(id.Value) : [id.Value]);
        Refresh();
    }

    public void Inspect(AssetRecord? asset)
    {
        _asset = asset?.Id;
        Refresh();
    }

    public GameObject[] Roots()
    {
        var nodes = Document.Selected.ToHashSet();
        return nodes.Where(n =>
        {
            for (var p = n.Parent; p != null; p = p.Parent)
                if (nodes.Contains(p)) return false;
            return true;
        }).ToArray();
    }

    public void Create(string kind) => Edit(world =>
    {
        var node = Enum.TryParse<Primitive>(kind, out var shape) ? world.CreateMesh(shape) : world.Create(kind);
        if (kind == "Camera")
        {
            node.Transform.Local = Transform3.FromMatrix(CameraWorld);
            var camera = world.Add<Camera>(node);
            world.Settings.MainCamera ??= camera;
        }
        if (kind == "Directional Light") world.Add<DirectionalLight>(node);
        Document.Select([node.Id]);
    });

    public void Duplicate() => Edit(world =>
    {
        var ids = Roots().Select(n => world.Duplicate(n).Id).ToArray();
        Document.Select(ids);
    });

    public void Delete() => Edit(world => world.DeleteMany(Document.Selected));

    public void Reparent(Guid? parent) => Edit(world =>
    {
        var next = parent == null ? null : world.Find<GameObject>(parent.Value) ?? throw new InvalidDataException("Missing parent.");
        foreach (var node in Roots()) world.Reparent(node, next);
        if (next != null) Collapsed.Remove(next.Id);
    });

    public void SetGame(bool value)
    {
        if (!value) World.Input.Reset();
        _game = value;
        Refresh();
    }

    public void Play(bool value)
    {
        if (value)
        {
            _beforePlay = Game;
            Document.Play();
            _clock.Restart();
            _game = true;
        }
        else
        {
            try { if (Document.Playing) Document.Stop(); }
            catch (Exception error) when (!Document.Playing) { Error(error); }
            _clock.Reset();
            _game = _beforePlay;
        }
        Refresh();
    }

    public void Pause(bool value)
    {
        if (value) World.Input.Reset();
        Document.Paused = value;
        _clock.Restart();
        Redraw();
    }

    public void Step()
    {
        Advance(null);
        if (Document.Playing) Refresh();
    }

    private void Advance(double? seconds)
    {
        try
        {
            if (seconds is { } delta) Document.Tick(delta);
            else Document.Step();
        }
        catch (Exception error) when (!Document.Playing)
        {
            // The host already stopped. Reset the toolbar, clock and camera before drawing the edit world.
            Error(error);
            _host.Playing = false;
        }
    }

    public void Build(float aspect)
    {
        if (Document.Playing && !Document.Paused)
        {
            double seconds = _clock.Elapsed.TotalSeconds;
            _clock.Restart();
            Advance(Math.Min(0.25, seconds));
        }
        if (Profile.Recording) Profile.AfterTick();
        Frame.TransparentBackground = !Game;
        Frame.Build(World, aspect, Game ? null : View(aspect));
    }

    private Quaternion Orientation => Quaternion.CreateFromYawPitchRoll(Yaw, Pitch, 0);
    private Matrix4x4 CameraWorld => Matrix4x4.CreateFromQuaternion(Orientation) *
        Matrix4x4.CreateTranslation(Pivot + Vector3.Transform(Vector3.UnitZ * Distance, Orientation));

    public CameraView View(float aspect) => new(CameraWorld, aspect, 0.01f, 5000,
        Orthographic ? Distance : float.DegreesToRadians(55), Orthographic);

    public void Navigate(float dx, float dy, bool pan)
    {
        if (pan) Pivot += Vector3.Transform(new Vector3(-dx, dy, 0) * (Distance * 0.0016f), Orientation);
        else
        {
            Yaw -= dx * 0.007f;
            Pitch = Math.Clamp(Pitch - dy * 0.007f, -1.55f, 1.55f);
        }
        Redraw();
    }

    public void Zoom(double delta)
    {
        Distance = Math.Clamp(Distance * MathF.Exp((float)-delta * 0.13f), 0.1f, 1000);
        Redraw();
    }

    public void Focus(bool reset = false)
    {
        var selected = Document.Selected.ToArray();
        if (reset || selected.Length == 0)
        {
            Pivot = Vector3.Zero;
            Yaw = 0.53f;
            Pitch = -0.38f;
            Distance = 8;
        }
        else
        {
            Pivot = selected.Aggregate(Vector3.Zero, (p, n) => p + n.World.Translation) / selected.Length;
            Distance = Math.Clamp(selected.Max(n => Vector3.Distance(Pivot, n.World.Translation) +
                n.Transform.Scale.Length() * 0.65f) * 2.5f, 0.5f, 1000);
        }
        _game = false;
        Refresh();
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        await LeaveAsync();
        if (_watcher != null) await _watcher.DisposeAsync();
        Frame.Dispose();
        Assets.Dispose();
        Document.Dispose();
    }
}
