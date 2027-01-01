using System.Numerics;
using System.Runtime.InteropServices;
using Toy3D.Assets;
using Toy3D.Core.Geometry;

namespace Toy3D.Rendering;

public sealed partial class SceneFrame
{
    private const int MaxPickParts = 1024;
    private readonly Dictionary<(MeshData Mesh, int Part), PickEntry> _pickIndices = [];
    /// <summary>Payload limit in bytes per view. Set to zero for direct triangle tests.</summary>
    public long PickIndexBudget
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            if (field == value) return;
            if (value == 0 || value < PickIndexBytes) ClearPickIndices();
            field = value;
            foreach (var view in _views) view.PickIndexBudget = value;
        }
    } = 32 * 1024 * 1024;

    /// <summary>Triangle offsets and BVH nodes in this view, excluding managed container overhead.</summary>
    public long PickIndexBytes { get; private set; }

    private struct PickEntry
    {
        public MeshPickIndex? Index;
        public long Generation;
    }

    private float PickMesh(MeshData mesh, int part, in Matrix4x4 model, in Ray3 ray, float closest)
    {
        int count = mesh.Parts[part].IndexCount / 3;
        if (count < 256 || MeshPickIndex.BytesFor(count) > PickIndexBudget)
            return MeshPickIndex.Scan(mesh, part, model, ray, closest);

        lock (_pickIndices)
        {
            var index = GetPickIndex(mesh, part, count);
            if (index != null) return index.Intersect(mesh, model, ray, closest);
        }
        return MeshPickIndex.Scan(mesh, part, model, ray, closest);
    }

    private MeshPickIndex? GetPickIndex(MeshData mesh, int part, int count)
    {
        var key = (mesh, part);
        if (_pickIndices.Count >= MaxPickParts && !_pickIndices.ContainsKey(key)) return null;
        // Most transient meshes (cloth, poses) are only visited once. Wait for
        // a repeat query before spending memory on this exact mesh revision.
        ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(_pickIndices, key, out bool found);
        if (!found || entry.Index != null) return entry.Index;
        long bytes = MeshPickIndex.BytesFor(count);
        if (bytes > PickIndexBudget - PickIndexBytes) return null;
        entry.Index = new(mesh, part);
        PickIndexBytes += bytes;
        return entry.Index;
    }

    private void TrimPickIndices()
    {
        if (_pickIndices.Count == 0) return;
        foreach (var group in _keys)
        {
            var key = (group.Mesh, group.Part);
            if (!_pickIndices.TryGetValue(key, out var entry) || entry.Generation == _generation) continue;
            entry.Generation = _generation;
            _pickIndices[key] = entry;
        }
        foreach (var (key, entry) in _pickIndices)
        {
            if (entry.Generation == _generation) continue;
            if (entry.Index != null) PickIndexBytes -= MeshPickIndex.BytesFor(key.Mesh.Parts[key.Part].IndexCount / 3);
            _pickIndices.Remove(key);
        }
    }

    private void ClearPickIndices()
    {
        _pickIndices.Clear();
        PickIndexBytes = 0;
    }
}
