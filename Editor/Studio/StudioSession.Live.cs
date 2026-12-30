using Avalonia.Threading;
using Toy3D.Assets.Build;
using Toy3D.Editor.ViewModels;

namespace Toy3D.Editor.Studio;

internal sealed partial class StudioSession
{
    private LiveScene? _live;
    private LiveScene.Revision? _shared, _incoming;
    private DispatcherTimer? _poll;
    private Task<LiveScene.Revision>? _pending;
    private byte[]? _draft;
    private string? _syncError;
    private bool _reviewing, _connecting;
    private Func<bool>? _canRefresh;
    public SceneMerge? LiveConflict { get; private set; }
    public long Revision => _shared?.Number ?? 0;
    public bool Sharing => _live != null;
    public string LiveLabel => _live == null ? "" : LiveConflict != null ? " · Conflict" :
        _syncError != null ? " · Offline" : Document.Playing ? " · Live paused" :
        _shared != null && !_shared.Content.Span.SequenceEqual(_draft) ? " · Live pending" : $" · Live {Revision}";
    public Guid LastSharedSelection => _shared?.Selection ?? Guid.Empty;

    public async Task ConnectAsync(string file, bool create, Func<bool> canRefresh)
    {
        if (_connecting || Sharing || Document.Playing || Document.Editing || FileName == null)
            throw new InvalidOperationException("Open a saved scene or prefab, stop playback and leave any current session first.");
        string path = Path.GetFullPath(file);
        if (Project != null && new[] { Project.Sources, Project.Imported, Project.Library }.Any(dir =>
            path.StartsWith(Path.GetFullPath(dir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Keep live sessions outside Assets, Imported and Library.");
        bool prefab = EditingPrefab;
        var original = _saved;
        var snapshot = World.Serialize();
        _connecting = true;
        LiveScene session;
        try
        {
            session = await Task.Run(() =>
            {
                if (!create) return LiveScene.Join(path, original, prefab);
                using var copy = Scenes.SceneWorld.Deserialize(snapshot);
                return LiveScene.Start(path, original, copy, prefab);
            });
        }
        finally { _connecting = false; }
        if (_disposed || Sharing || !ReferenceEquals(original, _saved)) return;
        _live = session;
        _shared = session.Initial;
        _draft = Document.EditWorld.Serialize();
        _canRefresh = canRefresh;
        _poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _poll.Tick += async (_, _) => await ExchangeAsync();
        _poll.Start();
        _host.Log($"Live  ·  {(create ? "Started" : "Joined")}  ·  {session.FileName}", LogLevel.Ready);
        _host.UpdateSceneName();
        await ExchangeAsync();
    }

    private bool Available => !_disposed && !Document.Playing && !Document.Editing && !_reviewing &&
        _canRefresh?.Invoke() == true;

    public async Task ExchangeAsync()
    {
        if (_live is not { } live || _shared is not { } common || _pending != null ||
            LiveConflict != null || !Available) return;
        var local = _draft!;
        var selected = Document.Selection.FirstOrDefault();
        try
        {
            // File I/O can stall on a network share. Acknowledgements apply to the submitted snapshot,
            // while a newer edit made during the wait stays in _draft for the next exchange.
            _pending = Task.Run(() => live.Exchange(common, local, selected));
            var next = await _pending;
            if (_disposed || _live != live) return;
            if (next == common)
            {
                if (_syncError != null) { _syncError = null; _host.UpdateSceneName(); }
                return;
            }
            if (next.Author == live.Author && next.Content.Span.SequenceEqual(local))
            {
                _syncError = null;
                _shared = next;
                _host.UpdateSceneName();
                return;
            }
            if (!Available) return;
            var merge = new SceneMerge(common.Content, _draft!, next.Content, live.Prefab, World.Schema);
            if (merge.Conflicts.Count > 0)
            {
                LiveConflict = merge;
                _incoming = next;
                _host.Log($"Live  ·  {merge.Conflicts.Count} conflict(s). Use Live → Review conflicts.", LogLevel.Error);
                _host.UpdateSceneName();
                return;
            }
            Receive(next, merge, null);
        }
        catch (Exception error)
        {
            if (!_disposed && _live == live && error.Message != _syncError)
            {
                _syncError = error.Message;
                Error(error);
                _host.UpdateSceneName();
            }
        }
        finally { _pending = null; }
    }

    private void Receive(LiveScene.Revision next, SceneMerge merge, MergeChoice[]? choices)
    {
        var merged = merge.Resolve(choices);
        if (!merged.AsSpan().SequenceEqual(_draft))
        {
            bool prefab = EditingPrefab;
            var schema = World.Schema;
            Document.Rebase(merged, (expected, previous, current) =>
            {
                var undo = new SceneMerge(expected, previous, current, prefab, schema);
                if (undo.Conflicts.Count > 0)
                    throw new InvalidOperationException("A peer changed this field. Undo would overwrite their edit.");
                return undo.Resolve();
            });
            _asset = null;
        }
        _shared = next with { Content = merge.Incoming };
        _syncError = null;
        _incoming = null;
        LiveConflict = null;
        _draft = merged;
        Dirty = !_saved.AsSpan().SequenceEqual(merged);
        Refresh();
    }

    public async Task ReviewLiveAsync(Avalonia.Controls.Window owner)
    {
        if (LiveConflict is not { } review || _incoming is not { } next || _live is not { } live || !Available)
            throw new InvalidOperationException("No pending conflicts to review in edit mode.");
        _reviewing = true;
        try
        {
            var choices = await new MergeWindow(Name, review, live: true).ShowDialog<MergeChoice[]?>(owner);
            if (choices == null || _disposed || live != _live) return;
            if (review != LiveConflict || Document.Playing || Document.Editing)
                throw new InvalidOperationException("Local edits changed during review. Review the latest version.");
            Receive(next, review, choices);
        }
        finally { _reviewing = false; }
        // A newer remote revision is merged before the reviewed result can be published.
        await ExchangeAsync();
    }

    private void LiveEdit(byte[] current)
    {
        if (_live == null) return;
        _draft = current;
        LiveConflict = null;
        _incoming = null;
    }

    public async Task LeaveAsync()
    {
        if (_live == null) return;
        _poll?.Stop();
        _poll = null;
        _live = null;
        _canRefresh = null;
        _draft = null;
        _shared = _incoming = null;
        LiveConflict = null;
        _syncError = null;
        if (!_disposed) _host.UpdateSceneName();
        if (_pending is { } work)
        {
            try { await work; }
            catch (Exception error) { if (!_disposed) Error(error); }
        }
    }
}
