using System.Buffers.Binary;
using System.Text.Json;
using Toy3D.Assets;
using Toy3D.Core;

namespace Toy3D.Scenes;

public sealed record DesktopSettings(int Width = 1600, int Height = 900, int FrameLimit = 60,
    bool Fullscreen = false, float Volume = 1, string Language = "en")
{
    internal void Validate()
    {
        if (Width is < 640 or > 8192 || Height is < 360 or > 8192 || FrameLimit is < 24 or > 500 ||
            !(Volume is >= 0 and <= 1) || Language is not ("en" or "zh"))
            throw new InvalidDataException("Invalid desktop preferences.");
    }
}

/// <summary>One local game across scene changes. The caller owns the initial world and asset manager.</summary>
public sealed class GameSession : IEngineModule
{
    private readonly SceneWorld _initial;
    private readonly AssetManager _assets;
    private readonly string _folder;
    private readonly Guid _startup;
    private readonly InputActions _input;
    private SceneSimulation _simulation;
    private EngineHost? _engine;
    private AssetRecord _scene;
    private (SceneWorld World, AssetRecord Record)? _pending;
    private const int Header = 8 + 4 + 16 + 32;
    private static ReadOnlySpan<byte> Magic => "T3DSAVE\0"u8;

    public SceneWorld World { get; private set; }
    public DesktopSettings Settings { get; private set; }
    public string ScenePath => _scene.Path;
    public bool Switching => _pending != null;
    public event Action? Changed;
    public event Action<Exception>? LoadFailed;

    public GameSession(SceneWorld initial, AssetManager assets, ProjectPaths project, string? profileRoot = null)
    {
        _assets = assets;
        _startup = assets.Catalog[project.Settings.StartupScene ?? throw new InvalidDataException("Missing startup scene.")].Id;
        _scene = assets.Catalog[_startup];
        _folder = ProjectPaths.Resolve(profileRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            $"Toy3D/{_startup:N}");
        _initial = World = initial;
        _input = initial.Input;
        _simulation = new(initial, assets);
        try
        {
            string path = ProjectPaths.Resolve(_folder, "Desktop.json");
            Settings = File.Exists(path) ? ProjectPaths.ReadJson<DesktopSettings>(path) : new();
            Settings.Validate();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Settings = new();
        }
    }

    public void Configure(DesktopSettings settings)
    {
        settings.Validate();
        Directory.CreateDirectory(_folder);
        ProjectPaths.WriteAtomic(ProjectPaths.Resolve(_folder, "Desktop.json"),
            JsonSerializer.SerializeToUtf8Bytes(settings, ProjectPaths.Json));
        Settings = settings;
        World.Audio.Master = settings.Volume;
    }

    public void Start(EngineHost engine)
    {
        _engine = engine;
        World.Session = this;
        World.Audio.Master = Settings.Volume;
        _simulation.Start(engine);
    }

    public void FixedUpdate(in FrameTime time) => _simulation.FixedUpdate(time);
    public void Update(in FrameTime time) => _simulation.Update(time);

    public void Stop()
    {
        _engine = null;
        _pending?.World.Dispose();
        _pending = null;
        try { _simulation.Stop(); }
        finally
        {
            World.Session = null;
            if (World != _initial) World.Dispose();
        }
    }

    private string SavePath(int slot)
    {
        if (slot is < 1 or > 9) throw new ArgumentOutOfRangeException(nameof(slot));
        return ProjectPaths.Resolve(_folder, $"Slot-{slot}.save");
    }

    public bool HasSave(int slot) => File.Exists(SavePath(slot));

    public void Save(int slot)
    {
        if (_engine == null || Switching) throw new InvalidOperationException("Wait for the scene to start.");
        string path = SavePath(slot);
        var state = World.Serialize();
        byte[] packet = new byte[Header + state.Length];
        Magic.CopyTo(packet);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(8), 1);
        _scene.Id.TryWriteBytes(packet.AsSpan(12));
        Convert.FromHexString(_scene.Revision).CopyTo(packet, 28);
        state.CopyTo(packet, Header);
        Directory.CreateDirectory(_folder);
        ProjectPaths.WriteAtomic(path, packet);
    }

    public void Load(int slot)
    {
        var bytes = ProjectPaths.ReadBytes(SavePath(slot), Header + 16 * 1024 * 1024);
        if (bytes.Length <= Header || !bytes.AsSpan(0, 8).SequenceEqual(Magic) ||
            BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8)) != 1)
            throw new InvalidDataException("Damaged or unsupported save.");
        var record = _assets.Catalog[new Guid(bytes.AsSpan(12, 16))];
        if (record.Kind != AssetKind.Scene || !bytes.AsSpan(28, 32).SequenceEqual(Convert.FromHexString(record.Revision)))
            throw new InvalidDataException("The saved scene belongs to a different content revision.");
        Queue(record, bytes.AsMemory(Header));
    }

    public void Restart() => OpenScene(_assets.Catalog[_startup].Path);

    public void OpenScene(string path)
    {
        var record = _assets.Catalog[path];
        if (record.Kind != AssetKind.Scene) throw new InvalidDataException("Expected a game scene.");
        using var lease = _assets.Acquire(record.Id);
        Queue(record, lease.Value);
    }

    private void Queue(AssetRecord record, ReadOnlyMemory<byte> contents)
    {
        if (_engine == null || Switching) throw new InvalidOperationException("A scene cannot be queued now.");
        var candidate = SceneWorld.Deserialize(contents, World.Schema);
        _pending = (candidate, record);
        _engine.Post(Commit);
    }

    // Start the candidate before releasing the active simulation. Failed starts leave the old scene playable.
    private void Commit()
    {
        if (_pending is not { } pending || _engine == null) return;
        var next = pending.World;
        var simulation = new SceneSimulation(next, _assets);
        next.Session = this;
        next.Input = _input;
        next.Audio.Master = Settings.Volume;
        next.Audio.OutputEnabled = World.Audio.OutputEnabled;
        try { simulation.Start(_engine); }
        catch (Exception error)
        {
            try { simulation.Stop(); }
            finally
            {
                next.Dispose();
                _pending = null;
            }
            LoadFailed?.Invoke(error);
            _engine.Log(LogSeverity.Error, "Scene", error.Message, error);
            return;
        }
        var previous = World;
        previous.Session = null;
        try { _simulation.Stop(); }
        catch (Exception error) { _engine.Log(LogSeverity.Error, "Scene", error.Message, error); }
        if (previous != _initial) previous.Dispose();
        _simulation = simulation;
        World = next;
        _scene = pending.Record;
        _pending = null;
        Changed?.Invoke();
    }
}
