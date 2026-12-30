using System.Numerics;
using Toy3D.Assets;
using Toy3D.Scenes;

namespace Toy3D.Rendering;

public readonly record struct MeshStreamStatus(int Active, int ResidentAssets, int Pending, int Failed, bool Queued)
{
    public bool Loading => Pending > 0 || Queued;
}

/// <summary>Only the frame builder touches scene objects. Workers decode immutable catalog revisions.</summary>
internal sealed class MeshStreaming(AssetManager assets)
{
    private const int MaxRequests = 8;
    private sealed class Request
    {
        public readonly CancellationTokenSource Stop = new();
        public Task<IDisposable>? Work;
        public IDisposable? Lease;
        public bool Used;
    }

    private readonly record struct Key(Guid Id, AssetKind Kind);
    private readonly Dictionary<Key, Request> _requests = [];
    private readonly List<Guid> _present = [];
    public long Revision { get; private set; }
    private Coast? _world;
    private Vector2 _eye;
    private int _cellSize, _busy, _active;
    private float _distance;
    private long _prefetch;
    private bool _partition, _deferred, _streaming;

    public void Begin(CoastFrame? frame, Vector3 eye)
    {
        _busy = _active = 0;
        _deferred = false;
        foreach (var (id, request) in _requests)
        {
            request.Used = false;
            if (request.Work == null) continue;
            if (!request.Work.IsCompleted) { _busy++; continue; }
            Finish(id, request);
            if (request.Stop.IsCancellationRequested) Remove(id, request);
        }
        if (frame != null)
        {
            _streaming = frame.On(RenderFeature.WorldStreaming);
            if (_world != frame.World || _streaming) _eye = new(eye.X, eye.Z);
            _partition = frame.On(RenderFeature.WorldPartition);
            _cellSize = Math.Clamp(frame.World.MeshCellSize, 1, 1024);
            _distance = Math.Clamp(frame.World.MeshDistance, 1, 32000);
            _prefetch = Math.Clamp(frame.World.MeshPrefetchMB, 0, 4096) * 1024L * 1024;
        }
        _world = frame?.World;
    }

    private Vector2 Cell(Vector3 pivot) => new(MathF.Floor(pivot.X / _cellSize), MathF.Floor(pivot.Z / _cellSize));

    public bool Include(Guid node, Vector3 pivot, MeshFilter filter, MeshRenderer renderer, bool rays)
    {
        var min = _partition ? Cell(pivot) * _cellSize : new Vector2(pivot.X, pivot.Z);
        var nearest = _partition ? Vector2.Clamp(_eye, min, min + new Vector2(_cellSize)) : min;
        float distance = Vector2.DistanceSquared(nearest, _eye);
        float extent = _distance + _cellSize;
        if (!float.IsFinite(distance) || distance > extent * extent) return false;
        bool active = distance <= _distance * _distance;
        var material = renderer.Material;
        var color = renderer.TextureOverride ?? material?.Texture ?? default;
        bool ready = Texture(color, active);
        if (filter.Shape == Primitive.Imported)
        {
            if (Get(filter.Mesh, AssetKind.Model, active) is not AssetLease<MeshData> mesh) ready = false;
            else if (renderer.UseModelMaterials && color == Guid.Empty && renderer.TextureOverride == null)
            {
                // Use only the selected parts. A model can reference many unrelated textures.
                var parts = mesh.Value.Parts;
                if (filter.Submesh == -1)
                    foreach (var part in parts) ready &= Texture(part.Texture, active);
                else if ((uint)filter.Submesh < parts.Length) ready &= Texture(parts[filter.Submesh].Texture, active);
            }
        }
        if (rays && material is { Transparent: false })
        {
            ready &= Texture(material.HeightMap, active);
            ready &= Texture(material.OpacityMap, active);
            ready &= Texture(material.NormalMap, active);
        }
        if (!ready || !active) return false;
        if (_active == _present.Count)
        {
            _present.Add(node);
            Revision++;
        }
        else if (_present[_active] != node)
        {
            _present[_active] = node;
            Revision++;
        }
        _active++;
        return true;
    }

    private bool Texture(Guid id, bool active) =>
        id == Guid.Empty || Get(id, AssetKind.Texture, active) is AssetLease<TextureData>;

    private IDisposable? Get(Guid id, AssetKind kind, bool active)
    {
        var key = new Key(id, kind);
        _requests.TryGetValue(key, out var request);
        if (request is { Used: true }) return request.Lease;
        if (!active)
        {
            // Limit the outer ring by uncompressed catalog bytes. Visible assets take priority.
            if (_prefetch == 0 || !assets.Catalog.TryGet(id, out var record) || record.Length > _prefetch) return null;
            _prefetch -= record.Length;
        }
        if (request == null)
        {
            // Reserve slots for visible cells even when prefetching is earlier in scene order.
            if (_busy >= (active ? MaxRequests : MaxRequests / 2))
            {
                _deferred = true;
                return null;
            }
            request = new Request();
            request.Work = Load(id, kind, request.Stop.Token);
            _requests.Add(key, request);
            _busy++;
        }
        request.Used = true;
        return request.Lease;
    }

    private async Task<IDisposable> Load(Guid id, AssetKind kind, CancellationToken token)
    {
        if (assets.Catalog[id].Kind != kind) throw new InvalidDataException($"Expected a {kind} asset.");
        if (kind == AssetKind.Model)
            return await assets.AcquireAsync(id, MeshData.Decode, token).ConfigureAwait(false);
        return await assets.AcquireAsync(id, TextureData.Decode, token).ConfigureAwait(false);
    }

    private static void Finish(Key key, Request request)
    {
        try { request.Lease = request.Work!.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) when (request.Stop.IsCancellationRequested) { }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or OverflowException or ArgumentException)
        {
            // Keep a failed request until it leaves range or the catalog changes. Never retry on every frame.
            Console.Error.WriteLine($"[Streaming] {key.Kind} {key.Id} unavailable ({error.GetType().Name}).");
        }
        request.Work = null;
    }

    public MeshStreamStatus End()
    {
        int resident = 0, pending = 0, failed = 0;
        foreach (var (id, request) in _requests)
        {
            if (request.Work != null)
            {
                if (!request.Used) request.Stop.Cancel();
                pending++;
            }
            else if (!request.Used) Remove(id, request);
            else if (request.Lease != null) resident++;
            else failed++;
        }
        if (_active < _present.Count)
        {
            _present.RemoveRange(_active, _present.Count - _active);
            Revision++;
        }
        return new(_active, resident, pending, failed, _deferred);
    }

    private void Remove(Key id, Request request)
    {
        request.Lease?.Dispose();
        request.Stop.Dispose();
        _requests.Remove(id);
    }

    public void Reset()
    {
        foreach (var request in _requests.Values) request.Stop.Cancel();
        foreach (var (id, request) in _requests)
        {
            if (request.Work != null) Finish(id, request);
            Remove(id, request);
        }
        if (_present.Count > 0) Revision++;
        _present.Clear();
        _world = null;
    }

    public Vector3 Diagnostic(Vector3 pivot, bool streamed)
    {
        if (!streamed) return new(0.18f, 0.36f, 0.68f);
        if (_world!.DebugFeature == RenderFeature.WorldStreaming)
            return _streaming ? new(0.07f, 0.78f, 0.53f) : new(0.46f);
        if (!_partition) return new(0.3f, 0.53f, 0.73f);
        var cell = Cell(pivot);
        uint h = CoastTerrain.Hash((int)cell.X, (int)cell.Y, _world.Seed);
        return new Vector3(0.16f) + new Vector3(h & 255, h >> 8 & 255, h >> 16 & 255) * (0.8f / 255);
    }
}
