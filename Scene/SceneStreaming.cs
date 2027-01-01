using System.Numerics;
using System.Text.Json;
using Toy3D.Assets;
using Toy3D.Core.Objects;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

public enum CellState { Unloaded, Queued, Loading, Loaded, Failed }

/// <summary>Loads a prefab relative to this marker. Keep persistent gameplay outside its transient subtree.</summary>
[EngineType("StreamingCell")]
public sealed class StreamingCell : PresentationScript
{
    [EngineProperty] public Guid Prefab { get; set; }
    [EngineProperty] public GameObject? Observer { get; set; }
    [EngineProperty(Minimum = 0.01, Maximum = 1000000)] public float LoadDistance { get; set; } = 100;
    [EngineProperty(Minimum = 0, Maximum = 1000000)] public float UnloadMargin { get; set; } = 20;
    [EngineProperty] public bool Planar { get; set; } = true;
    public CellState State { get; internal set; }
    public GameObject? Instance { get; internal set; }
    public string? Error { get; internal set; }
    internal int StreamingIndex = -1;
    internal float DistanceSquared;
    internal Guid Requested;
    internal string? Revision;

    internal void Validate()
    {
        if (!(LoadDistance is >= 0.01f and <= 1000000 && UnloadMargin is >= 0 and <= 1000000))
            throw new InvalidDataException("Invalid streaming distances.");
    }

    public override void Start()
    {
        Validate();
        Node.Scene.Streaming.Attach(this);
    }

    public override void Stop() => Node.Scene.Streaming.Detach(this);

    public void Retry()
    {
        if (State == CellState.Failed) State = CellState.Unloaded;
        Error = null;
    }
}

/// <summary>Background I/O and decompression, bounded main-thread scene activation.</summary>
public sealed class SceneStreaming
{
    public const int MaxPending = 4;
    private readonly List<StreamingCell?> _cells = [];
    private int _detached;
    private readonly List<StreamingCell> _queue = new(MaxPending);
    private readonly List<StreamingCell> _evictions = [];
    private readonly List<Request> _pending = [];
    private readonly HashSet<GameObject> _roots = [];
    public int Count => _cells.Count - _detached;
    public int Loaded => _roots.Count;
    public int Pending => _pending.Count;

    internal void Attach(StreamingCell cell)
    {
        if (cell.StreamingIndex >= 0) return;
        cell.StreamingIndex = _cells.Count;
        _cells.Add(cell);
    }

    internal void Detach(StreamingCell cell, bool defer = false)
    {
        int index = cell.StreamingIndex;
        if (index < 0) return;
        _cells[index] = null;
        cell.StreamingIndex = -1;
        _detached++;
        Unload(cell, defer);
    }

    private void Compact()
    {
        int write = 0;
        for (int read = 0; read < _cells.Count; read++)
        {
            if (_cells[read] is not { } cell) continue;
            cell.StreamingIndex = write;
            _cells[write++] = cell;
        }
        _cells.RemoveRange(write, _detached);
        _detached = 0;
    }

    // At most four requests can start, even if every pending read finishes.
    // Keep the nearest candidates in registration order for equal distances.
    private void QueueNearest(StreamingCell cell)
    {
        int index = _queue.Count;
        while (index > 0 && cell.DistanceSquared < _queue[index - 1].DistanceSquared) index--;
        if (index == MaxPending) return;
        if (_queue.Count == MaxPending) _queue.RemoveAt(MaxPending - 1);
        _queue.Insert(index, cell);
    }

    private sealed class Request(StreamingCell cell, AssetManager assets)
    {
        public readonly StreamingCell Cell = cell;
        public readonly Guid Prefab = cell.Prefab;
        public readonly string? Revision = cell.Revision;
        public readonly Task<AssetLease<byte[]>> Read = assets.AcquireAsync(cell.Prefab);
        public bool Cancelled;
        public SceneWorld? Template;

        internal void PassTemplate(List<Request> pending, byte[] bytes)
        {
            // Only a ready request already holding the same asset may inherit the
            // validated scene. No extra asset lease or idle template cache.
            foreach (var next in pending)
            {
                if (next.Cancelled || next.Template != null || next.Prefab != Prefab || next.Revision != Revision ||
                    !next.Read.IsCompletedSuccessfully || !ReferenceEquals(next.Read.Result.Value, bytes)) continue;
                next.Template = Template;
                Template = null;
                break;
            }
        }
    }

    private void Unload(StreamingCell cell, bool defer = false)
    {
        if (cell.State == CellState.Loading)
            foreach (var read in _pending)
                if (read.Cell == cell) read.Cancelled = true;
        if (cell.Instance is { } root)
        {
            if (defer && root.IsAlive) _evictions.Add(cell);
            else
            {
                if (root.IsAlive) cell.Node.Scene.Delete(root);
                _roots.Remove(root);
                cell.Instance = null;
            }
        }
        cell.State = CellState.Unloaded;
        cell.Error = null;
    }

    // A user callback must see every preceding unload. A marker placed inside
    // a live instance can itself disappear when its ancestor is unloaded.
    internal bool FlushBefore(ScriptComponent next)
    {
        if (_evictions.Count == 0) return false;
        if (next is not StreamingCell) return true;
        for (var node = next.Node; node != null; node = node.Parent)
            if (_roots.Contains(node)) return true;
        return false;
    }

    internal void Evict(SceneWorld world)
    {
        if (_evictions.Count == 0) return;
        // Resolve every marker against the same scene, then sweep references and
        // transient materials once, before activating any replacement instances.
        try
        {
            if (_evictions.Count == 1) world.Delete(_evictions[0].Instance!);
            else world.DeleteMany(_evictions.Select(static cell => cell.Instance!));
        }
        finally
        {
            // A destruction callback can fail after the subtree has been removed.
            foreach (var cell in _evictions)
            {
                if (cell.Instance is not { IsAlive: false } root) continue;
                _roots.Remove(root);
                cell.Instance = null;
            }
            _evictions.Clear();
        }
    }

    internal void Update(SceneWorld world)
    {
        _queue.Clear();
        if (_detached != 0) Compact();
        var assets = world.Assets;
        foreach (var slot in _cells)
        {
            var cell = slot!;
            var observer = cell.Observer ?? world.ActiveCamera?.Node;
            if (!cell.IsAlive || !cell.Enabled || !cell.Node.ActiveInHierarchy || cell.Prefab == Guid.Empty ||
                observer is not { ActiveInHierarchy: true })
            {
                if (cell.State != CellState.Unloaded) Unload(cell, defer: true);
                continue;
            }
            var delta = observer.World.Translation - cell.Node.World.Translation;
            if (cell.Planar) delta.Y = 0;
            cell.DistanceSquared = delta.LengthSquared();
            float radius = cell.LoadDistance + (cell.State == CellState.Unloaded ? 0 : cell.UnloadMargin);
            if (cell.DistanceSquared > radius * radius)
            {
                if (cell.State != CellState.Unloaded) Unload(cell, defer: true);
                continue;
            }
            AssetRecord? record = null;
            assets?.Catalog.TryGet(cell.Prefab, out record);
            if (cell.Requested != cell.Prefab || cell.Revision != record?.Revision || cell.Instance is { IsAlive: false })
            {
                Unload(cell, defer: true);
                cell.Requested = cell.Prefab;
                cell.Revision = record?.Revision;
            }
            if (cell.State is not (CellState.Unloaded or CellState.Queued)) continue;
            if (record is not { Kind: AssetKind.Prefab, Length: <= 16 * 1024 * 1024 })
            {
                cell.State = CellState.Failed;
                cell.Error = "Expected a prefab up to 16 MB.";
                continue;
            }
            // Crossing the boundary can make a pending read useful again.
            // Reuse it only for the same immutable prefab revision.
            foreach (var request in _pending)
            {
                if (request.Cell != cell || request.Prefab != cell.Prefab || request.Revision != cell.Revision) continue;
                request.Cancelled = false;
                cell.State = CellState.Loading;
                break;
            }
            if (cell.State != CellState.Loading)
            {
                cell.State = CellState.Queued;
                QueueNearest(cell);
            }
        }

        Evict(world);
        // Cancelled jobs retain their slots until they actually stop, including during rapid teleports.
        bool activated = false;
        for (int i = 0; i < _pending.Count;)
        {
            var request = _pending[i];
            var cell = request.Cell;
            if (!request.Read.IsCompleted || activated && !request.Cancelled) { i++; continue; }
            _pending.RemoveAt(i);
            bool cancelled = request.Cancelled;
            try
            {
                using var lease = request.Read.GetAwaiter().GetResult();
                if (cancelled) continue;
                activated = true;
                request.Template ??= world.ReadCell(lease.Value);
                cell.Instance = world.InstantiateCell(request.Template, cell.Node);
                request.PassTemplate(_pending, lease.Value);
                _roots.Add(cell.Instance);
                cell.State = CellState.Loaded;
            }
            catch (Exception error) when (error is OperationCanceledException or UnauthorizedAccessException or
                IOException or InvalidDataException or ArgumentException or InvalidOperationException or JsonException or
                FormatException or KeyNotFoundException or OverflowException)
            {
                if (cancelled) continue;
                cell.Error = error.Message;
                cell.State = CellState.Failed;
            }
            finally { request.Template?.Dispose(); }
        }
        if (_queue.Count == 0 || Pending == MaxPending) return;
        foreach (var cell in _queue)
        {
            _pending.Add(new(cell, assets!));
            cell.State = CellState.Loading;
            if (Pending == MaxPending) break;
        }
    }

    internal HashSet<EngineObject>? TemporaryObjects(SceneWorld world)
    {
        if (_roots.Count == 0) return null;
        var omitted = new HashSet<EngineObject>();
        var keep = new HashSet<Material>();
        foreach (var node in world.Nodes)
        {
            var root = node;
            while (root != null && !_roots.Contains(root)) root = root.Parent;
            var material = node.Get<MeshRenderer>()?.Material;
            if (root == null)
            {
                if (material != null) keep.Add(material);
                continue;
            }
            omitted.Add(node);
            omitted.UnionWith(node.Components);
            if (material != null) omitted.Add(material);
        }
        omitted.ExceptWith(keep);
        return omitted;
    }

    internal void Stop()
    {
        foreach (var request in _pending)
        {
            request.Template?.Dispose();
            _ = Discard(request);
        }
        _pending.Clear();
        _queue.Clear();
        _evictions.Clear();
        foreach (var cell in _cells)
            if (cell != null) cell.StreamingIndex = -1;
        _cells.Clear();
        _detached = 0;
        _roots.Clear();

        static async Task Discard(Request request)
        {
            try { (await request.Read.ConfigureAwait(false)).Dispose(); }
            catch (Exception) { /* Observe errors from abandoned reads after the scene has stopped. */ }
        }
    }
}
