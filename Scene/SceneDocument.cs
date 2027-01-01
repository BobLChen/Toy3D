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
        if (!commit) { Restore(before); Recycle(before.Content); return; }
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
        var item = from[^1];
        if (item.Expected != null)
        {
            byte[] result = _rebase!(item.Expected, item.Content, current.Content);
            Restore(item with { Content = result });
        }
        else Restore(item);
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
        if (Playing || Editing) throw new InvalidOperationException("End the current operation first.");
        ArgumentNullException.ThrowIfNull(transform);
        var before = EditWorld.Serialize();
        Restore(new(merged.ToArray(), _selection));
        _discarded = null;
        _rebase = transform;
        Remember(_undo, before);
        Remember(_redo, before);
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
        finally
        {
            _undo.Clear();
            _redo.Clear();
            _before = null;
            _discarded = null;
            _rebase = null;
            EditWorld.Dispose();
        }
    }
}
