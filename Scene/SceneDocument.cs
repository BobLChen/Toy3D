using Toy3D.Core;

namespace Toy3D.Scenes;

/// <summary>Owns the editable graph. Play runs on a separate graph with matching IDs.</summary>
public sealed class SceneDocument(SceneWorld scene, Toy3D.Assets.AssetManager? assets = null, Toy3D.Assets.ProjectPaths? project = null) : IDisposable
{
    private sealed record Snapshot(byte[] Content, Guid[] Selection);
    private readonly List<Snapshot> _undo = [], _redo = [];
    private Snapshot? _before;
    private SceneWorld? _play;
    private EngineHost? _engine;
    private Guid[] _selection = [];
    private Guid[] _editSelection = [];

    public SceneWorld EditWorld { get; private set; } = scene;
    public SceneWorld World => _play ?? EditWorld;
    public IReadOnlyList<Guid> Selection => _selection;
    public IEnumerable<GameObject> Selected => _selection.Select(World.Find<GameObject>).OfType<GameObject>();
    public bool Playing => _play != null;
    public bool Editing => _before != null;
    public bool CanUndo => !Playing && !Editing && _undo.Count != 0;
    public bool CanRedo => !Playing && !Editing && _redo.Count != 0;
    public bool Paused
    {
        get => _engine?.Paused == true;
        set
        {
            (_engine ?? throw new InvalidOperationException("Not playing.")).Paused = value;
            World.Audio.SetPaused(value);
        }
    }

    public void Select(IEnumerable<Guid> ids) =>
        _selection = ids.Distinct().Where(id => World.Find<GameObject>(id) != null).ToArray();

    public void BeginEdit()
    {
        if (Playing || Editing) throw new InvalidOperationException("End the current operation first.");
        _before = Capture();
    }

    public void EndEdit(bool commit = true)
    {
        var before = _before ?? throw new InvalidOperationException("No edit in progress.");
        _before = null;
        if (!commit) { Restore(before); return; }
        try
        {
            if (!before.Content.AsSpan().SequenceEqual(EditWorld.Serialize()))
            {
                Push(_undo, before);
                _redo.Clear();
            }
            Select(_selection);
        }
        catch { Restore(before); throw; }
    }

    public void Edit(Action<SceneWorld> change)
    {
        BeginEdit();
        try { change(EditWorld); }
        catch { EndEdit(false); throw; }
        EndEdit();
    }

    public void Undo()
    {
        if (CanUndo) Move(_undo, _redo);
    }

    public void Redo()
    {
        if (CanRedo) Move(_redo, _undo);
    }

    private void Move(List<Snapshot> from, List<Snapshot> to)
    {
        var current = Capture();
        Restore(from[^1]);
        from.RemoveAt(from.Count - 1);
        Push(to, current);
    }

    private Snapshot Capture() => new(EditWorld.Serialize(), _selection);

    private static void Push(List<Snapshot> stack, Snapshot snapshot)
    {
        stack.Add(snapshot);
        while (stack.Count > 64 || stack.Sum(s => (long)s.Content.Length) > 64L * 1024 * 1024)
            stack.RemoveAt(0);
    }

    private void Restore(Snapshot snapshot)
    {
        var previous = EditWorld;
        EditWorld = SceneWorld.Deserialize(snapshot.Content, previous.Schema);
        Select(snapshot.Selection);
        previous.Dispose();
    }

    /// <summary>Rebase undo onto the disk revision so undoing our edits keeps other authors' changes.</summary>
    public void Integrate(ReadOnlyMemory<byte> merged, ReadOnlyMemory<byte> incoming)
    {
        if (Playing || Editing) throw new InvalidOperationException("End the current operation first.");
        var previous = EditWorld;
        var next = SceneWorld.Deserialize(merged, previous.Schema);
        _undo.Clear();
        _redo.Clear();
        if (!merged.Span.SequenceEqual(incoming.Span)) Push(_undo, new(incoming.ToArray(), _selection));
        EditWorld = next;
        Select(_selection);
        previous.Dispose();
    }

    public void Play()
    {
        if (Playing || Editing) throw new InvalidOperationException("End the current operation first.");
        _editSelection = _selection;
        _play = SceneWorld.Deserialize(EditWorld.Serialize(), EditWorld.Schema);
        _engine = new();
        _engine.Add(new SceneSimulation(_play, assets));
        try
        {
            if (project != null) _play.Input.Load(project);
            _play.Audio.OutputEnabled = true;
            _engine.Start();
        }
        catch { Stop(); throw; }
    }

    public void Tick(double seconds) => _engine?.Tick(seconds);
    public void Step() => _engine?.Step();

    public void Stop()
    {
        if (!Playing) return;
        var world = _play!;
        try { _engine?.Dispose(); }
        finally
        {
            _engine = null;
            _play = null;
            _selection = _editSelection;
            world.Dispose();
        }
    }

    public void Dispose()
    {
        try { Stop(); }
        finally { EditWorld.Dispose(); }
    }
}
