using System.Buffers.Binary;
using System.Text.Json;
using System.Security.Cryptography;
using Toy3D.Assets;
using Toy3D.Core;

namespace Toy3D.Scenes;

public sealed record DesktopSettings(int Width = 1600, int Height = 900, int FrameLimit = 60,
    bool Fullscreen = false, float Volume = 1, string Language = "en", string AudioOutput = "",
    SpeakerLayout Speakers = SpeakerLayout.Stereo, bool Headphones = false)
{
    internal void Validate()
    {
        if (Width is < 640 or > 8192 || Height is < 360 or > 8192 || FrameLimit is < 24 or > 500 ||
            !(Volume is >= 0 and <= 1) || Language is not ("en" or "zh") ||
            !Enum.IsDefined(Speakers) || Headphones && Speakers != SpeakerLayout.Stereo ||
            AudioOutput == null || AudioOutput.Length > 96 || AudioOutput.Any(char.IsControl))
            throw new InvalidDataException("Invalid desktop preferences.");
    }
}

/// <summary>One local game across scene changes. The caller owns the initial world and asset manager.</summary>
public sealed class GameSession : IEngineModule, IEngineAccess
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
    private const int Header = 8 + 4 + 16 + 32, MaxState = 16 * 1024 * 1024;
    private static ReadOnlySpan<byte> Magic => "T3DSAVE\0"u8;

    public SceneWorld World { get; private set; }
    public DesktopSettings Settings { get; private set; }
    public string ScenePath => _scene.Path;
    public bool Switching => _pending != null;
    public event Action? Changed;
    public event Action<Exception>? LoadFailed;

    public static string ProfileDirectory(Guid startup, string? profileRoot = null) =>
        ProjectPaths.Resolve(profileRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            $"Toy3D/{startup:N}");

    public GameSession(SceneWorld initial, AssetManager assets, ProjectPaths project, string? profileRoot = null)
    {
        _assets = assets;
        _startup = assets.Catalog[project.Settings.StartupScene ?? throw new InvalidDataException("Missing startup scene.")].Id;
        _scene = assets.Catalog[_startup];
        _folder = ProfileDirectory(_startup, profileRoot);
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
        World.Audio.SelectOutput(settings.AudioOutput, settings.Speakers, settings.Headphones);
    }

    void IEngineModule.ValidateStart(EngineHost engine) => RequireIdle();
    void IEngineAccess.CheckAccess() => World.CheckAccess();

    private void RequireIdle()
    {
        if (_engine != null || World.Session != null) throw new InvalidOperationException("This session is already playing.");
        World.RequireIdle();
    }

    public void Start(EngineHost engine)
    {
        RequireIdle();
        _engine = engine;
        World.Session = this;
        World.Audio.Master = Settings.Volume;
        World.Audio.SelectOutput(Settings.AudioOutput, Settings.Speakers, Settings.Headphones);
        _simulation.Start(engine);
    }

    public void FixedUpdate(in FrameTime time) => _simulation.FixedUpdate(time);
    public void Update(in FrameTime time) => _simulation.Update(time);

    public void Stop()
    {
        _engine = null;
        var pending = _pending;
        _pending = null;
        List<Exception> failures = [];
        if (pending is { } queued) CleanUp(queued.World.Dispose, failures);
        CleanUp(_simulation.Stop, failures);
        World.Session = null;
        if (World != _initial) CleanUp(World.Dispose, failures);
        if (failures.Count > 0) throw new AggregateException("Game session shutdown failed.", failures);
    }

    private static void CleanUp(Action action, List<Exception> failures)
    {
        try { action(); }
        catch (Exception error) { failures.Add(error); }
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
        if (state.Length > MaxState) throw new InvalidDataException("Save state exceeds 16 MB.");
        byte[] packet = new byte[Header + state.Length + SHA256.HashSizeInBytes];
        Magic.CopyTo(packet);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(8), 2);
        _scene.Id.TryWriteBytes(packet.AsSpan(12));
        Convert.FromHexString(_scene.Revision).CopyTo(packet, 28);
        state.CopyTo(packet, Header);
        SHA256.HashData(packet.AsSpan(0, Header + state.Length), packet.AsSpan(Header + state.Length));
        Directory.CreateDirectory(_folder);
        ProjectPaths.WriteAtomic(path, packet);
    }

    public void Load(int slot)
    {
        var bytes = ProjectPaths.ReadBytes(SavePath(slot), Header + MaxState + SHA256.HashSizeInBytes);
        if (bytes.Length <= Header || !bytes.AsSpan(0, 8).SequenceEqual(Magic))
            throw new InvalidDataException("Invalid save header.");
        int format = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8));
        int size = bytes.Length - Header - (format == 2 ? SHA256.HashSizeInBytes : 0);
        if (format is not (1 or 2) || size is <= 0 or > MaxState)
            throw new InvalidDataException("Damaged or unsupported save.");
        if (format == 2 && !SHA256.HashData(bytes.AsSpan(0, Header + size)).AsSpan().SequenceEqual(bytes.AsSpan(Header + size)))
            throw new InvalidDataException("Damaged save payload.");
        var record = _assets.Catalog[new Guid(bytes.AsSpan(12, 16))];
        if (record.Kind != AssetKind.Scene) throw new InvalidDataException("Expected a saved game scene.");
        string revision = Convert.ToHexString(bytes.AsSpan(28, 32));
        Queue(record, bytes.AsMemory(Header, size), revision);
    }

    public void Restart() => OpenScene(_assets.Catalog[_startup].Path);

    public void OpenScene(string path)
    {
        var record = _assets.Catalog[path];
        if (record.Kind != AssetKind.Scene) throw new InvalidDataException("Expected a game scene.");
        using var lease = _assets.Acquire(record.Id);
        Queue(record, lease.Value);
    }

    private void Queue(AssetRecord record, ReadOnlyMemory<byte> contents, string? savedRevision = null)
    {
        if (_engine == null || Switching) throw new InvalidOperationException("A scene cannot be queued now.");
        var candidate = savedRevision == null || record.Revision.Equals(savedRevision, StringComparison.OrdinalIgnoreCase)
            ? SceneWorld.Deserialize(contents, World.Schema)
            : Upgrade(record, contents, savedRevision);
        _pending = (candidate, record);
        _engine.Post(Commit);
    }

    private SceneWorld Upgrade(AssetRecord record, ReadOnlyMemory<byte> contents, string revision)
    {
        using var current = _assets.Acquire(record.Id);
        var next = SceneWorld.Deserialize(current.Value, World.Schema);
        try
        {
            // Only the shipped scene can opt into a migration. Keep its assets, scripts and new objects.
            if (!next.Settings.CompatibleSaves.Contains(revision, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("The saved scene belongs to an incompatible content revision.");
            using var previous = SceneWorld.Deserialize(contents, World.Schema);
            if (previous.Settings.Id != next.Settings.Id) throw new InvalidDataException("Unexpected saved scene identity.");
            int matched = 0;
            foreach (var node in next.Nodes)
                if (node.Get<SaveTransfer>() is { Enabled: true } transfer && previous.Find<GameObject>(node.Id) is { } source)
                {
                    transfer.Restore(source);
                    matched++;
                }
            if (matched == 0) throw new InvalidDataException("No saved progress matched the current scene.");
            next.Validate();
            return next;
        }
        catch { next.Dispose(); throw; }
    }

    // Start the candidate before releasing the active simulation. Failed starts leave the old scene playable.
    private void Commit()
    {
        if (_pending is not { } pending || _engine == null) return;
        var next = pending.World;
        var simulation = new SceneSimulation(next, _assets);
        var restoreInput = _input.CaptureRollback();
        List<Exception> failures = [];
        try
        {
            next.Session = this;
            next.Input = _input;
            next.Audio.Master = Settings.Volume;
            next.Audio.SelectOutput(Settings.AudioOutput, Settings.Speakers, Settings.Headphones);
            next.Audio.OutputEnabled = World.Audio.OutputEnabled;
            simulation.Start(_engine);
        }
        catch (Exception error)
        {
            failures.Add(error);
            CleanUp(simulation.Stop, failures);
            next.Session = null;
            CleanUp(next.Dispose, failures);
            // Stop resets the shared action map. Roll it back only after all candidate callbacks finish.
            restoreInput();
            _pending = null;
            var failure = failures.Count == 1 ? error : new AggregateException("Scene startup and cleanup failed.", failures);
            _engine.Log(LogSeverity.Error, "Scene", failure.Message, failure);
            foreach (var handler in Delegate.EnumerateInvocationList(LoadFailed))
            {
                try { handler(failure); }
                catch (Exception observer) { _engine.Log(LogSeverity.Error, "Scene", observer.Message, observer); }
            }
            return;
        }
        var previous = World;
        previous.Session = null;
        CleanUp(_simulation.Stop, failures);
        if (previous != _initial) CleanUp(previous.Dispose, failures);
        _simulation = simulation;
        World = next;
        _scene = pending.Record;
        _pending = null;
        foreach (var error in failures) _engine.Log(LogSeverity.Error, "Scene", error.Message, error);
        Changed?.Invoke();
    }
}
