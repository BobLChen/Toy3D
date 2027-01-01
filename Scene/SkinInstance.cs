using System.Buffers;
using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core.Geometry;

namespace Toy3D.Scenes;

// One chain per FBX control point, shared by skin and morph binding. Store index + 1
// so zero denotes an empty chain. Sparse source IDs never determine allocation size.
internal sealed class ControlPointMap
{
    private readonly int[] _heads = [];
    private readonly Dictionary<uint, int>? _sparse;
    private readonly int[] _next;

    public int Count => _next.Length;

    public ControlPointMap(uint[] points)
    {
        _next = new int[points.Length];
        if (points.Length == 0) return;
        uint max = points.Max();
        if (max < 2L * points.Length && max < Array.MaxLength)
        {
            _heads = new int[max + 1];
            for (int i = points.Length - 1; i >= 0; i--)
            {
                _next[i] = _heads[points[i]];
                _heads[points[i]] = i + 1;
            }
        }
        else
        {
            _sparse = new();
            for (int i = points.Length - 1; i >= 0; i--)
            {
                _next[i] = _sparse.GetValueOrDefault(points[i]);
                _sparse[points[i]] = i + 1;
            }
        }
    }

    public int First(uint point) => point < _heads.Length ? _heads[point] - 1 :
        _sparse != null ? _sparse.GetValueOrDefault(point) - 1 : -1;
    public int Next(int vertex) => _next[vertex] - 1;
}

/// <summary>Linear blend skinning. FBX weights address control points, including every UV or normal split.</summary>
public sealed class SkinDeformer
{
    internal readonly record struct Weight(int Bone, float Value);
    internal int[] Offsets { get; }
    internal Weight[] Weights { get; }
    internal int MaximumWeights { get; }
    private readonly int _boneCount;

    public SkinDeformer(uint[] points, SkinCluster[] clusters) : this(new ControlPointMap(points), clusters) { }

    internal SkinDeformer(ControlPointMap vertices, SkinCluster[] clusters)
    {
        VertexCount = vertices.Count;
        _boneCount = clusters.Length;
        Offsets = new int[VertexCount + 1];
        if (clusters.Length == 0) { Weights = []; return; }

        int count = 0;
        var totals = new float[VertexCount];
        foreach (var cluster in clusters)
        {
            if (cluster.Weights.Length != cluster.ControlPoints.Length) throw new InvalidDataException("Bad skin cluster.");
            for (int i = 0; i < cluster.Weights.Length; i++)
            {
                float w = cluster.Weights[i];
                if (!float.IsFinite(w)) throw new InvalidDataException("Non-finite skin weight.");
                if (w <= 0) continue;
                for (int v = vertices.First(cluster.ControlPoints[i]); v >= 0; v = vertices.Next(v))
                {
                    if (++count > 8_000_000 || !float.IsFinite(totals[v] += w))
                        throw new InvalidDataException("Invalid skin weight data.");
                    Offsets[v]++;
                }
            }
        }

        // Compute exclusive ends, then fill backwards. The cursors become start offsets
        // and each vertex retains its original bone order without an intermediate influence list.
        for (int v = 0, end = 0; v < VertexCount; v++)
        {
            MaximumWeights = Math.Max(MaximumWeights, Offsets[v]);
            end += Offsets[v];
            Offsets[v] = end;
        }
        Offsets[VertexCount] = count;
        Weights = new Weight[count];
        for (int bone = clusters.Length - 1; bone >= 0; bone--)
        {
            var cluster = clusters[bone];
            for (int i = cluster.Weights.Length - 1; i >= 0; i--)
            {
                float w = cluster.Weights[i];
                if (w <= 0) continue;
                for (int v = vertices.First(cluster.ControlPoints[i]); v >= 0; v = vertices.Next(v))
                    Weights[--Offsets[v]] = new(bone, w / totals[v]);
            }
        }
    }

    public int VertexCount { get; }

    public void Apply(ReadOnlySpan<Vertex> source, ReadOnlySpan<Matrix4x4> matrices, Span<Vertex> output)
    {
        if (matrices.Length != _boneCount || source.Length != VertexCount || output.Length != VertexCount ||
            source.Overlaps(output)) throw new ArgumentException("Invalid skinning buffers.");
        Matrix4x4[]? rented = null;
        Span<Matrix4x4> normals = matrices.Length <= 64 ? stackalloc Matrix4x4[matrices.Length] :
            (rented = ArrayPool<Matrix4x4>.Shared.Rent(matrices.Length));
        try
        {
            for (int i = 0; i < matrices.Length; i++) normals[i] = Matrix4x4.Transpose(Transform3.Inverse(matrices[i]));
            Apply(source, matrices, normals, output);
        }
        finally
        {
            if (rented != null) ArrayPool<Matrix4x4>.Shared.Return(rented);
        }
    }

    internal void Apply(ReadOnlySpan<Vertex> source, ReadOnlySpan<Matrix4x4> matrices,
        ReadOnlySpan<Matrix4x4> normals, Span<Vertex> output)
    {
        if (matrices.Length != _boneCount || normals.Length < _boneCount || source.Length != VertexCount ||
            output.Length != VertexCount || source.Overlaps(output)) throw new ArgumentException("Invalid skinning buffers.");
        for (int v = 0; v < source.Length; v++)
        {
            var rest = source[v];
            var position = rest.Position;
            var normal = rest.Normal;
            for (int i = Offsets[v]; i < Offsets[v + 1]; i++)
            {
                var w = Weights[i];
                position += w.Value * (Vector3.Transform(rest.Position, matrices[w.Bone]) - rest.Position);
                normal += w.Value * (Vector3.TransformNormal(rest.Normal, normals[w.Bone]) - rest.Normal);
            }
            if (normal.LengthSquared() > 1e-12f) normal = Vector3.Normalize(normal);
            output[v] = new(position, normal, rest.UV);
        }
    }
}

internal sealed partial class SkinInstance : IDisposable
{
    private readonly MeshFilter _filter;
    private readonly AssetLease<MeshData> _mesh;
    private readonly GameObject[] _bones;
    private readonly Matrix4x4[] _inverse, _palette;
    private readonly ulong[] _dirtyNormals;
    private readonly SkinDeformer _deformer;
    private readonly Vertex[] _morphed;
    private Vertex[]? _vertices;
    private MeshData? _cpu;
    private readonly MorphBinding[] _morphs;
    private long _paletteRevision;

    private SkinInstance(AssetManager assets, MeshFilter filter, SkinCluster[] clusters, Func<int, GameObject?> bone,
        SkinDeformer deformer, MorphCurve[] curves, Dictionary<int, MorphChannel> channels)
    {
        _filter = filter;
        _bones = new GameObject[clusters.Length];
        _inverse = new Matrix4x4[clusters.Length];
        for (int i = 0; i < clusters.Length; i++)
        {
            _bones[i] = bone(clusters[i].BoneElement)!;
            _inverse[i] = clusters[i].InverseBind;
        }
        _palette = new Matrix4x4[2 * _bones.Length];
        _dirtyNormals = new ulong[(_bones.Length + 63) / 64];
        _morphs = new MorphBinding[curves.Length];
        _morphed = _morphs.Length > 0 ? new Vertex[deformer.VertexCount] : [];
        for (int i = 0; i < curves.Length; i++) _morphs[i] = new(channels[curves[i].Element], curves[i]);
        _deformer = deformer;
        _mesh = assets.AcquireMesh(filter.Mesh);
    }

    public void Update()
    {
        if (!_filter.IsAlive || !_filter.Enabled || !_filter.Node.ActiveInHierarchy) return;
        bool sourceChanged = _filter.Skin != this;
        bool changed = sourceChanged || _paletteRevision == 0;
        long revision = _filter.Node.Scene.TransformRevision;
        if (changed || revision != _paletteRevision)
        {
            long previous = _paletteRevision;
            // A failed transform evaluation must force a complete retry before
            // the CPU mesh or raster stream can reuse a partially updated palette.
            _paletteRevision = 0;
            bool all = changed || _filter.Node.WorldChangedSince(previous);
            Matrix4x4? local = null;
            for (int i = 0; i < _bones.Length; i++)
            {
                var bone = _bones[i];
                if (!bone.IsAlive) { if (_filter.Skin == this) _filter.Skin = null; return; }
                if (!all && !bone.WorldChangedSince(previous)) continue;
                local ??= Transform3.Inverse(_filter.Node.World);
                var m = _inverse[i] * bone.World * local.Value;
                if (previous != 0 && _palette[i] == m) continue;
                _dirtyNormals[i / 64] |= 1UL << (i & 63);
                changed = true;
                _palette[i] = m;
            }
            _paletteRevision = revision;
        }
        foreach (var morph in _morphs) sourceChanged |= morph.Changed;
        if (!changed && !sourceChanged) return;
        if (sourceChanged)
        {
            if (_morphs.Length > 0)
            {
                _mesh.Value.Vertices.CopyTo(_morphed, 0);
                foreach (var morph in _morphs) morph.Apply(_morphed);
            }
            SourceRevision++;
        }
        PoseRevision++;
        _cpu = null;
        _filter.Skin = this;
    }

    // CPU picking and raster uploads consume the same inverse transpose.
    // A morph-only change never dirties a bone. Retry the group if inversion fails.
    private void PrepareNormals()
    {
        for (int i = 0; i < _dirtyNormals.Length; i++)
        {
            ulong bits = _dirtyNormals[i];
            if (bits == 0) continue;
            do
            {
                int bone = i * 64 + BitOperations.TrailingZeroCount(bits);
                _palette[_bones.Length + bone] = Matrix4x4.Transpose(Transform3.Inverse(_palette[bone]));
                bits &= bits - 1;
            } while (bits != 0);
            _dirtyNormals[i] = 0;
        }
    }

    internal MeshData CpuMesh
    {
        get
        {
            if (_cpu != null) return _cpu;
            var source = _mesh.Value;
            _vertices ??= new Vertex[_deformer.VertexCount];
            PrepareNormals();
            _deformer.Apply(Input, _palette.AsSpan(0, _bones.Length), _palette.AsSpan(_bones.Length), _vertices);
            return _cpu = new(_vertices, source.Indices, source.Parts, source.Images);
        }
    }

    public void Dispose()
    {
        if (_filter.Skin == this) _filter.Skin = null;
        _mesh.Dispose();
    }
}
