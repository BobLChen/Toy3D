using Toy3D.Core;

namespace Toy3D.Scenes;

/// <summary>Owns the editable graph. Play runs on a separate graph with matching IDs.</summary>
public sealed class SceneDocument(SceneWorld scene, Toy3D.Assets.AssetManager? assets = null, Toy3D.Assets.ProjectPaths? project = null) : IDisposable
{
    // Each stack has one self-contained head. Older entries reuse the common ends of
    // their immediate successor, so discarding the oldest entry never breaks the chain.
    private sealed record Snapshot(byte[] Content, Guid[] Selection, byte[]? Expected = null)
    {
        private int Prefix { get; init; }
        private int Suffix { get; init; }
        public long Bytes => (long)Content.Length + (Expected?.Length ?? 0) + 16L * Selection.Length;

        public Snapshot Compact(byte[] newer)
        {
            int prefix = Content.AsSpan().CommonPrefixLength(newer);
            int suffix = 0;
            // Compare disjoint matching slices from the end, halving the search range on each step.
            for (int remaining = Math.Min(Content.Length, newer.Length) - prefix; remaining > 0; remaining >>= 1)
            {
                int count = (remaining + 1) >> 1;
                int end = suffix + count;
                if (Content.AsSpan(Content.Length - end, count).SequenceEqual(newer.AsSpan(newer.Length - end, count)))
                    suffix = end;
            }
            if (prefix + suffix < 128) return this;
            return this with { Content = Content[prefix..^suffix], Prefix = prefix, Suffix = suffix };
        }

        public Snapshot Expand(byte[] newer, bool exclusive)
        {
            if (Prefix + Suffix == 0) return this;
            // On an equal-length undo the matching ends are already in place.
            if (exclusive && Prefix + Content.Length + Suffix == newer.Length)
            {
                Content.CopyTo(newer, Prefix);
                return new(newer, Selection, Expected);
            }
            var content = GC.AllocateUninitializedArray<byte>(Prefix + Content.Length + Suffix);
            newer.AsSpan(0, Prefix).CopyTo(content);
            Content.CopyTo(content, Prefix);
            newer.AsSpan(^Suffix).CopyTo(content.AsSpan(Prefix + Content.Length));
            return new(content, Selection, Expected);
        }
    }

    private Func<ReadOnlyMemory<byte>, ReadOnlyMemory<byte>, ReadOnlyMemory<byte>, byte[]>? _rebase;
    private readonly List<Snapshot> _undo = [], _redo = [];
    private Snapshot? _before;
    private WeakReference<byte[]>? _discarded;
    private SceneWorld? _play;
    private EngineHost? _engine;
    private Guid[] _selection = [];
    private Guid[] _editSelection = [];
    private bool _changing, _disposed;

    // A merge function or component callback may call back into this document.
    // Finish publishing the scene and history together before accepting another change.
    private Transition Enter()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_changing) throw new InvalidOperationException("A document transition is already in progress.");
        EditWorld.CheckCanDispose();
        _changing = true;
        return new(this);
    }

    private readonly ref struct Transition(SceneDocument document)
    {
        public void Dispose() => document._changing = false;
    }

    public SceneWorld EditWorld { get; private set; } = scene;
    public SceneWorld World => _play ?? EditWorld;
    public IReadOnlyList<Guid> Selection => _selection;
    public IEnumerable<GameObject> Selected => _selection.Select(World.Find<GameObject>).OfType<GameObject>();
    public bool Playing => _play != null;
    public bool Editing => _before != null;
    /// <summary>Stored undo and redo payloads, including selection IDs, excluding the active transaction.</summary>
    public long HistoryBytes => _undo.Sum(s => s.Bytes) + _redo.Sum(s => s.Bytes);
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

    public void Select(IEnumerable<Guid> ids)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _selection = ids.Distinct().Where(id => World.Find<GameObject>(id) != null).ToArray();
    }

    public void BeginEdit()
    {
        using var transition = Enter();
        if (Playing || Editing) throw new InvalidOperationException("End the current operation first.");
        _before = Capture();
    }

    public void EndEdit(bool commit = true)
    {
        using var transition = Enter();
        var before = _before ?? throw new InvalidOperationException("No edit in progress.");
        _before = null;
        if (!commit)
        {
            using var retired = Swap(before.Content, before.Selection);
            Recycle(before.Content);
            return;
        }
        try
        {
            if (!EditWorld.ContentEquals(before.Content))
            {
                Push(_undo, before);
                _redo.Clear();
            }
            else Recycle(before.Content);
            Select(_selection);
        }
        catch (Exception failure)
        {
            try { Swap(before.Content, before.Selection).Dispose(); }
            catch (Exception rollback) { throw new AggregateException(failure, rollback); }
            throw;
        }
    }

    public void Edit(Action<SceneWorld> change)
    {
        BeginEdit();
        try { change(EditWorld); }
        catch (Exception failure)
        {
            try { EndEdit(false); }
            catch (Exception rollback) { throw new AggregateException(failure, rollback); }
            throw;
        }
        EndEdit();
    }

    public void Undo()
    {
        using var transition = Enter();
        if (CanUndo) Move(_undo, _redo);
    }

    public void Redo()
    {
        using var transition = Enter();
        if (CanRedo) Move(_redo, _undo);
    }

    private void Move(List<Snapshot> from, List<Snapshot> to)
    {
        var current = Capture();
        var item = from[^1];
        var result = item.Expected == null ? item.Content : _rebase!(item.Expected, item.Content, current.Content);
        using var retired = Swap(result, item.Selection);
        from.RemoveAt(from.Count - 1);
        // The base is the stored revision, even when a collaborator's changes were merged into the world.
        if (from.Count != 0)
        {
            var head = from[^1].Expand(item.Content, _rebase == null);
            if (item.Expected != null && head.Expected == null) head = head with { Expected = item.Content };
            from[^1] = head;
            Trim(from);
        }
        Push(to, current);
    }

    private Snapshot Capture()
    {
        byte[]? reusable = null;
        if (_discarded != null && _discarded.TryGetTarget(out reusable)) _discarded.SetTarget(null!);
        return new(EditWorld.Serialize(reusable), _selection);
    }

    private void Recycle(byte[] content)
    {
        // A merge callback may keep any memory it was given. Only reuse private
        // snapshots and never keep a discarded document alive merely for capacity.
        if (_rebase != null) return;
        if (_discarded == null) _discarded = new(content);
        else _discarded.SetTarget(content);
    }

    private void Push(List<Snapshot> stack, Snapshot snapshot)
    {
        if (stack.Count != 0)
        {
            var old = stack[^1];
            var compact = old.Compact(snapshot.Content);
            stack[^1] = compact;
            if (!ReferenceEquals(old, compact)) Recycle(old.Content);
        }
        stack.Add(snapshot);
        Trim(stack);
    }

    private static void Trim(List<Snapshot> stack)
    {
        long size = stack.Sum(s => s.Bytes);
        while (stack.Count > 64 || size > 64L * 1024 * 1024)
        {
            size -= stack[0].Bytes;
            stack.RemoveAt(0);
        }
    }

    // Retire the old world after committing history. Destruction callbacks may fail
    // even though every old object was detached and the new world is already live.
    private SceneWorld Swap(ReadOnlyMemory<byte> content, Guid[] selection)
    {
        var previous = EditWorld;
        previous.CheckCanDispose();
        EditWorld = SceneWorld.Deserialize(content, previous.Schema);
        Select(selection);
        return previous;
    }

    /// <summary>Rebase undo onto the disk revision so undoing our edits keeps other authors' changes.</summary>
    public void Integrate(ReadOnlyMemory<byte> merged, ReadOnlyMemory<byte> incoming)
    {
        using var transition = Enter();
        if (Playing || Editing) throw new InvalidOperationException("End the current operation first.");
        EditWorld.ThrowIfDisposed();
        var selection = _selection;
        using var retired = Swap(merged, selection);
        _undo.Clear();
        _redo.Clear();
        if (!merged.Span.SequenceEqual(incoming.Span)) Push(_undo, new(incoming.ToArray(), selection));
    }

    // Only the boundary between local edits and a remote revision needs a second snapshot.
    // Undo/redo replays one inverse edit on demand, without rewriting the full history on every update.
    private static void Remember(List<Snapshot> history, byte[] expected)
    {
        if (history.Count == 0 || history[^1].Expected != null) return;
        history[^1] = history[^1] with { Expected = expected };
        Trim(history);
    }

    public void Rebase(ReadOnlyMemory<byte> merged,
        Func<ReadOnlyMemory<byte>, ReadOnlyMemory<byte>, ReadOnlyMemory<byte>, byte[]> transform)
    {
        using var transition = Enter();
        if (Playing || Editing) throw new InvalidOperationException("End the current operation first.");
        ArgumentNullException.ThrowIfNull(transform);
        var before = EditWorld.Serialize();
        using var retired = Swap(merged, _selection);
        _discarded = null;
        _rebase = transform;
        Remember(_undo, before);
        Remember(_redo, before);
    }

    public void Play()
    {
        using var transition = Enter();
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
        catch (Exception failure)
        {
            try { StopPlay(); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
    }

    public void Tick(double seconds) => Advance(seconds);
    public void Step() => Advance(null);

    private void Advance(double? seconds)
    {
        if (_engine is not { } engine) return;
        using var transition = Enter();
        try
        {
            if (seconds is { } delta) engine.Tick(delta);
            else engine.Step();
        }
        catch (Exception failure) when (engine.State == EngineState.Stopped)
        {
            // Callback failures shut down the host. Rejected arguments leave it running.
            try { StopPlay(); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
    }

    public void Stop()
    {
        using var transition = Enter();
        StopPlay();
    }

    private void StopPlay()
    {
        if (_play == null) return;
        var world = _play;
        world.CheckAccess();
        Exception? error = null;
        try { _engine?.Dispose(); }
        catch (Exception failure) when (_engine?.State == EngineState.Stopped) { error = failure; }
        // A rejected stop (wrong thread or a running callback) leaves both owners intact.
        _engine = null;
        _play = null;
        _selection = _editSelection;
        _editSelection = [];
        try { world.Dispose(); }
        catch (Exception cleanup) when (error != null) { throw new AggregateException(error, cleanup); }
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
    }

    public void Dispose()
    {
        if (_disposed) return;
        using var transition = Enter();
        Exception? error = null;
        try { StopPlay(); }
        catch (Exception failure) when (!Playing) { error = failure; }
        _disposed = true;
        _undo.Clear();
        _redo.Clear();
        _selection = _editSelection = [];
        _before = null;
        _discarded = null;
        _rebase = null;
        try { EditWorld.Dispose(); }
        catch (Exception cleanup) when (error != null) { throw new AggregateException(error, cleanup); }
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
    }
}
