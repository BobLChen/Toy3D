using System.Buffers.Binary;
using System.Security.Cryptography;
using Toy3D.Assets;
using Toy3D.Core.Geometry;

namespace Toy3D.Scenes;

public sealed partial class Multiplayer
{
    public const int MaxSpawned = 128;
    private const int SpawnStride = 6 + Stride, MaxSpawnBytes = MaxSpawned * SpawnStride;
    private readonly record struct Instance(ushort Prefab, NetworkTransform Transform);
    private enum SpawnResult { Applied, Invalid, Deferred }
    private readonly record struct Incoming(uint Id, ushort Prefab, State State, bool First);
    private readonly Dictionary<uint, Instance> _spawned = [];
    private readonly HashSet<uint> _received = [];
    private Guid[] _prefabs = [];
    private uint _sequence;
    private ushort? _failedPrefab;
    public int SpawnedCount => _spawned.Count;

    /// <summary>Full snapshots skipped because local prefab storage was unavailable.</summary>
    public long DeferredSnapshots { get; private set; }
    /// <summary>Last local replica I/O error, cleared when a complete snapshot is applied.</summary>
    public string? ReplicaLoadError { get; private set; }

    internal void Start(SceneWorld world)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (world != _world || world.Network != null || _schema.Length != 0)
            throw new InvalidOperationException("Network session already started or bound to another scene.");
        _schema = Schema(world.Assets, out _prefabs);
        world.Network = this;
    }

    private byte[] Schema(AssetManager? assets, out Guid[] prefabs)
    {
        // Only the matching local catalogue can authorize an object type. No paths or object data arrive from a peer.
        var entries = assets?.Catalog.Entries.Where(a => a.Kind == AssetKind.Prefab).OrderBy(a => a.Id).ToArray() ?? [];
        if (entries.Length > ushort.MaxValue) throw new InvalidDataException("Too many network prefab types.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(_layout);
        prefabs = new Guid[entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            prefabs[i] = entries[i].Id;
            hash.AppendData(entries[i].Id.ToByteArray());
            hash.AppendData(Convert.FromHexString(entries[i].Revision));
        }
        return hash.GetHashAndReset();
    }

    /// <summary>Replicates a prefab hierarchy by its root. Server only. Runtime IDs are unique within the session.</summary>
    public GameObject Spawn(Guid prefab, Transform3 pose)
    {
        RequireHost();
        if (!ValidPose(pose.Position, pose.Rotation, pose.Scale))
            throw new ArgumentException("Invalid network pose.", nameof(pose));
        int index = Array.BinarySearch(_prefabs, prefab);
        if (index < 0) throw new InvalidDataException("Unknown network prefab.");
        Prune();
        if (_spawned.Count >= MaxSpawned) throw new InvalidOperationException("Network instance limit reached.");
        var item = Create(checked(++_sequence), (ushort)index);
        item.Node.Transform.Local = pose;
        return item.Node;
    }

    public GameObject? FindSpawn(uint id) => _spawned.TryGetValue(id, out var instance) && instance.Transform.IsAlive
        ? instance.Transform.Node : null;

    public void Despawn(GameObject root)
    {
        RequireHost();
        if (root.Get<NetworkTransform>() is not { SpawnId: > 0 } item || FindSpawn(item.SpawnId) != root)
            throw new ArgumentException("Expected a network instance root.", nameof(root));
        _world.Delete(root);
        _spawned.Remove(item.SpawnId);
    }

    private void RequireHost()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!Server || _world.Network != this) throw new InvalidOperationException("Only an active server can spawn objects.");
    }

    private NetworkTransform Create(uint id, ushort type, SceneWorld.PrefabBatch? batch = null)
    {
        var root = batch?.Instantiate(_prefabs[type]) ?? _world.Instantiate(_prefabs[type]);
        try
        {
            var item = root.Get<NetworkTransform>() ?? _world.Add<NetworkTransform>(root);
            if (!item.Enabled || item.PlayerSlot != 0 || item.SmoothingSeconds is not (>= 0 and <= 1))
                throw new InvalidDataException("Spawned roots need a valid unowned network transform.");
            item.SpawnId = id;
            _spawned.Add(id, new(type, item));
            return item;
        }
        catch { _world.Delete(root); throw; }
    }

    private void Prune()
    {
        foreach (var (id, instance) in _spawned)
            if (!instance.Transform.IsAlive) _spawned.Remove(id);
    }

    private void WriteSpawns(Span<byte> data)
    {
        foreach (var (id, instance) in _spawned)
        {
            if (instance.Transform.Node.Parent != null) throw new InvalidOperationException("Spawned roots cannot be reparented.");
            BinaryPrimitives.WriteUInt32LittleEndian(data, id);
            BinaryPrimitives.WriteUInt16LittleEndian(data[4..], instance.Prefab);
            WriteTransform(data[6..], instance.Transform);
            data = data[SpawnStride..];
        }
    }

    private SpawnResult ReadSpawns(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty && _spawned.Count == 0) return SpawnResult.Applied;
        // Validate the entire bounded list before making changes. A full list also handles late joins and skipped sends.
        Span<Incoming> incoming = stackalloc Incoming[data.Length / SpawnStride];
        _received.Clear();
        int additions = 0;
        ushort? retry = null;
        for (int i = 0; i < incoming.Length; i++, data = data[SpawnStride..])
        {
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(data);
            ushort type = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
            bool first = !_spawned.TryGetValue(id, out var prior);
            if (id == 0 || type >= _prefabs.Length || !_received.Add(id) ||
                !first && prior.Prefab != type || !ReadTransform(data[6..], out var state))
                return SpawnResult.Invalid;
            if (first)
            {
                additions++;
                if (type == _failedPrefab) retry = type;
            }
            incoming[i] = new(id, type, state, first);
        }

        // Keep the previous replicas live until every addition is ready. Only the new roots
        // belong to this attempt. The next snapshot describes the complete set again.
        Span<uint> added = stackalloc uint[additions];
        int count = 0;
        ushort? loading = retry;
        try
        {
            // Check the missing input first on retries. Hold its bytes through the
            // normal load so even a zero-budget cache need not open it twice.
            using var probe = retry is { } missing ? _world.Assets!.Acquire(_prefabs[missing]) : null;
            using var batch = additions > 1 ? new SceneWorld.PrefabBatch(_world) : null;
            foreach (ref readonly var spawn in incoming)
            {
                if (!spawn.First) continue;
                loading = spawn.Prefab;
                Create(spawn.Id, spawn.Prefab, batch);
                added[count++] = spawn.Id;
            }
        }
        catch (Exception failure)
        {
            try { RemoveSpawns(added[..count]); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            if (failure is not (IOException or UnauthorizedAccessException)) throw;
            _failedPrefab = loading;
            ReplicaLoadError = failure.Message;
            DeferredSnapshots++;
            return SpawnResult.Deferred;
        }

        RemoveMissingSpawns();
        foreach (ref readonly var spawn in incoming)
        {
            var item = _spawned[spawn.Id].Transform;
            (item.Target, item.TargetActive, item.Collector) = spawn.State;
            Apply(item, spawn.First);
        }
        return SpawnResult.Applied;
    }

    private void RemoveMissingSpawns()
    {
        Span<uint> missing = stackalloc uint[_spawned.Count];
        int count = 0;
        foreach (var id in _spawned.Keys)
            if (!_received.Contains(id)) missing[count++] = id;
        RemoveSpawns(missing[..count]);
    }

    private void RemoveSpawns(ReadOnlySpan<uint> ids)
    {
        if (ids.IsEmpty) return;
        var removed = new List<GameObject>(ids.Length);
        foreach (var id in ids)
        {
            var root = _spawned[id].Transform.Node;
            if (root.IsAlive) removed.Add(root);
        }
        if (removed.Count == 1) _world.Delete(removed[0]);
        else if (removed.Count > 1) _world.DeleteMany(removed);
        foreach (var id in ids) _spawned.Remove(id);
    }

    internal void Stop()
    {
        _world.Network = null;
        _inputs.Clear();
        foreach (var motor in _controls.Values) motor.RemoteInput = null;
        _received.Clear();
        RemoveMissingSpawns();
    }
}
