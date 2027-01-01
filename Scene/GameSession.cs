using System.Buffers.Binary;
using System.Text.Json;
using System.Security.Cryptography;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Core.Serialization;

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
    private Task? _write;
    private enum Operation { Idle, Capture, Load }
    private Operation _operation;
    private int _writingSlot;
    private (SceneWorld World, AssetRecord Record)? _pending;
    private const int Header = 8 + 4 + 16 + 32, MaxState = 16 * 1024 * 1024;
    private static ReadOnlySpan<byte> Magic => "T3DSAVE\0"u8;

    public SceneWorld World { get; private set; }
    public DesktopSettings Settings { get; private set; }
    public string ScenePath => _scene.Path;
    public bool Switching => _operation == Operation.Load || _pending != null;
    public bool Saving => _operation == Operation.Capture || _write is { IsCompleted: false };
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
    void IEngineAccess.CheckAccess()
    {
        CheckBetweenOperations();
        World.CheckAccess();
    }

    private void CheckBetweenOperations()
    {
        if (_operation != Operation.Idle) throw new InvalidOperationException("A scene snapshot is in progress.");
    }

    // Script getters and activation hooks execute synchronously on the owner thread.
    // Reserve the session before reading any data so a nested request cannot replace a candidate.
    private Scope Begin(Operation operation)
    {
        if (_engine == null || Switching || _operation != Operation.Idle || operation == Operation.Capture && Saving)
            throw new InvalidOperationException("A scene operation cannot start now.");
        _engine.CheckOwner();
        _operation = operation;
        return new(this);
    }

    private readonly ref struct Scope(GameSession session)
    {
        public void Dispose() => session._operation = Operation.Idle;
    }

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
        CheckBetweenOperations();
        _engine = null;
        var pending = _pending;
        _pending = null;
        List<Exception> failures = [];
        if (_write is { IsCompleted: false } pendingWrite) CleanUp(pendingWrite.GetAwaiter().GetResult, failures);
        _write = null;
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

    public void Save(int slot) => CaptureSave(slot, true).Publish();

    /// <summary>Capture on the engine thread. The returned task completes after atomic publication on disk.</summary>
    public Task SaveAsync(int slot, bool overwrite = true)
    {
        var packet = CaptureSave(slot, overwrite);
        try { return _write = Task.Run(packet.Publish); }
        catch { packet.Dispose(); throw; }
    }

    private SavePacket CaptureSave(int slot, bool overwrite)
    {
        using var operation = Begin(Operation.Capture);
        string path = SavePath(slot);
        _writingSlot = slot;
        return new(path, _scene, World.CaptureSnapshot(MaxState), overwrite);
    }

    // No live engine or scene references may be read on the file worker.
    private sealed class SavePacket(string path, AssetRecord scene, ObjectSerializer.DocumentBuffer content, bool overwrite) : IDisposable
    {
        public void Publish()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                ProjectPaths.WriteAtomic(path, Write, overwrite);
            }
            finally { Dispose(); }
        }

        public void Dispose() => content.Dispose();

        private void Write(Stream stream)
        {
            Span<byte> header = stackalloc byte[Header];
            Magic.CopyTo(header);
            BinaryPrimitives.WriteInt32LittleEndian(header[8..], 2);
            scene.Id.TryWriteBytes(header[12..]);
            if (Convert.FromHexString(scene.Revision, header[28..], out _, out int written) != System.Buffers.OperationStatus.Done ||
                written != Header - 28) throw new InvalidDataException("Invalid scene revision.");

            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Append(header);
            content.WriteTo(Append);
            Span<byte> checksum = stackalloc byte[SHA256.HashSizeInBytes];
            digest.GetHashAndReset(checksum);
            stream.Write(checksum);
            if (stream is FileStream file) file.Flush(flushToDisk: true);

            void Append(ReadOnlySpan<byte> block)
            {
                digest.AppendData(block);
                stream.Write(block);
            }
        }
    }

    public void Load(int slot)
    {
        using var operation = Begin(Operation.Load);
        if (slot == _writingSlot && Saving) throw new InvalidOperationException("This save is being written.");
        using var input = new ObjectSerializer.DocumentInput(SavePath(slot), Header + MaxState + SHA256.HashSizeInBytes);
        var bytes = input.Bytes.Span;
        if (bytes.Length <= Header || !bytes[..8].SequenceEqual(Magic))
            throw new InvalidDataException("Invalid save header.");
        int format = BinaryPrimitives.ReadInt32LittleEndian(bytes[8..]);
        int size = bytes.Length - Header - (format == 2 ? SHA256.HashSizeInBytes : 0);
        if (format is not (1 or 2) || size is <= 0 or > MaxState)
            throw new InvalidDataException("Damaged or unsupported save.");
        if (format == 2)
        {
            Span<byte> checksum = stackalloc byte[SHA256.HashSizeInBytes];
            SHA256.HashData(bytes[..(Header + size)], checksum);
            if (!checksum.SequenceEqual(bytes[(Header + size)..])) throw new InvalidDataException("Damaged save payload.");
        }
        var record = _assets.Catalog[new Guid(bytes.Slice(12, 16))];
        if (record.Kind != AssetKind.Scene) throw new InvalidDataException("Expected a saved game scene.");
        string revision = Convert.ToHexString(bytes.Slice(28, 32));
        Queue(record, input.Bytes.Slice(Header, size), revision);
    }

    public void Restart() => OpenScene(_assets.Catalog[_startup].Path);

    public void OpenScene(string path)
    {
        using var operation = Begin(Operation.Load);
        var record = _assets.Catalog[path];
        if (record.Kind != AssetKind.Scene) throw new InvalidDataException("Expected a game scene.");
        using var lease = _assets.Acquire(record.Id);
        Queue(record, lease.Value);
    }

    private void Queue(AssetRecord record, ReadOnlyMemory<byte> contents, string? savedRevision = null)
    {
        var candidate = savedRevision == null || record.Revision.Equals(savedRevision, StringComparison.OrdinalIgnoreCase)
            ? SceneWorld.Deserialize(contents, World.Schema)
            : Upgrade(record, contents, savedRevision);
        _pending = (candidate, record);
        _engine!.Post(Commit);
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
        catch (Exception failure)
        {
            try { next.Dispose(); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
    }

    // Start the candidate before releasing the active simulation. Failed starts leave the old scene playable.
    private void Commit()
    {
        if (_pending is not { } pending || _engine is not { } engine) return;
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
            simulation.Start(engine);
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
            engine.Log(LogSeverity.Error, "Scene", failure.Message, failure);
            foreach (var handler in Delegate.EnumerateInvocationList(LoadFailed))
            {
                try { handler(failure); }
                catch (Exception observer) { engine.Log(LogSeverity.Error, "Scene", observer.Message, observer); }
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
        foreach (var error in failures) engine.Log(LogSeverity.Error, "Scene", error.Message, error);
        foreach (var handler in Delegate.EnumerateInvocationList(Changed))
        {
            try { handler(); }
            catch (Exception observer) { engine.Log(LogSeverity.Error, "Scene", observer.Message, observer); }
        }
    }
}
