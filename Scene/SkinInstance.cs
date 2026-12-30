using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core.Geometry;

namespace Toy3D.Scenes;

/// <summary>Linear blend skinning. FBX weights address control points, including every UV or normal split.</summary>
public sealed class SkinDeformer
{
    private readonly record struct Influence(int Bone, int Vertex, float Weight);
    private readonly Influence[] _influences;
    private readonly Matrix4x4[] _normals;

    public SkinDeformer(uint[] points, SkinCluster[] clusters)
    {
        var vertices = Enumerable.Range(0, points.Length).ToLookup(i => points[i]);
        var totals = new float[points.Length];
        var weights = new List<Influence>();
        for (int bone = 0; bone < clusters.Length; bone++)
        {
            var cluster = clusters[bone];
            if (cluster.Weights.Length != cluster.ControlPoints.Length) throw new InvalidDataException("Bad skin cluster.");
            for (int i = 0; i < cluster.Weights.Length; i++)
            {
                float w = cluster.Weights[i];
                if (w <= 0) continue;
                foreach (var vertex in vertices[cluster.ControlPoints[i]])
                {
                    if (weights.Count >= 8_000_000 || !float.IsFinite(totals[vertex] += w))
                        throw new InvalidDataException("Invalid skin weight data.");
                    weights.Add(new(bone, vertex, w));
                }
            }
        }
        _influences = weights.ToArray();
        for (int i = 0; i < _influences.Length; i++)
        {
            var item = _influences[i];
            _influences[i] = item with { Weight = item.Weight / totals[item.Vertex] };
        }
        _normals = new Matrix4x4[clusters.Length];
        VertexCount = points.Length;
    }

    public int VertexCount { get; }

    public void Apply(ReadOnlySpan<Vertex> source, ReadOnlySpan<Matrix4x4> matrices, Span<Vertex> output)
    {
        if (matrices.Length != _normals.Length || source.Length != VertexCount || output.Length != VertexCount ||
            source.Overlaps(output)) throw new ArgumentException("Invalid skinning buffers.");
        for (int i = 0; i < matrices.Length; i++) _normals[i] = Matrix4x4.Transpose(Transform3.Inverse(matrices[i]));
        source.CopyTo(output);
        foreach (var w in _influences)
        {
            var rest = source[w.Vertex];
            ref var vertex = ref output[w.Vertex];
            vertex = new(vertex.Position + w.Weight * (Vector3.Transform(rest.Position, matrices[w.Bone]) - rest.Position),
                vertex.Normal + w.Weight * (Vector3.TransformNormal(rest.Normal, _normals[w.Bone]) - rest.Normal), rest.UV);
        }
        for (int i = 0; i < output.Length; i++)
            if (output[i].Normal.LengthSquared() > 1e-12f)
                output[i] = output[i] with { Normal = Vector3.Normalize(output[i].Normal) };
    }
}

internal sealed class SkinInstance : IDisposable
{
    private readonly MeshFilter _filter;
    private readonly AssetLease<MeshData> _mesh;
    private readonly GameObject[] _bones;
    private readonly Matrix4x4[] _inverse, _palette;
    private readonly SkinDeformer _deformer;
    private readonly Vertex[] _vertices, _morphed;
    private readonly MorphBinding[] _morphs;

    private SkinInstance(AssetManager assets, MeshFilter filter, SkinCluster[] clusters, Dictionary<int, GameObject> nodes,
        ModelSceneData data, List<int>? elements, Dictionary<int, ModelMorphChannel> definitions,
        Dictionary<int, MorphChannel> channels, ref int budget)
    {
        _filter = filter;
        var points = assets.ReadFields(filter.Mesh, AssetKind.Model, MeshData.LoadControlPoints);
        _bones = clusters.Select(c => nodes[c.BoneElement]).ToArray();
        _inverse = clusters.Select(c => c.InverseBind).ToArray();
        _palette = new Matrix4x4[_bones.Length];
        _vertices = new Vertex[points.Length];
        _morphs = new MorphBinding[elements?.Count ?? 0];
        _morphed = _morphs.Length > 0 ? new Vertex[points.Length] : [];
        if (elements != null)
        {
            var indices = Enumerable.Range(0, points.Length).ToLookup(i => points[i]);
            for (int i = 0; i < elements.Count; i++)
            {
                int id = elements[i];
                _morphs[i] = new(channels[id], definitions[id], indices, data, assets, ref budget);
            }
        }
        _deformer = new(points, clusters);
        _mesh = assets.AcquireMesh(filter.Mesh);
    }

    public static void Bind(AssetManager assets, Guid model, Dictionary<int, GameObject> nodes, List<MeshFilter> filters,
        List<SkinInstance> result, Dictionary<int, MorphChannel> channels)
    {
        var data = assets.ReadFields(model, AssetKind.ModelScene, f => ModelSceneData.Load(f));
        var sources = data.Connections.ToLookup(c => c.To, c => c.From);
        var clusters = new Dictionary<Guid, SkinCluster[]>();
        foreach (var mesh in data.Connections)
        {
            if (data.Elements[mesh.From].Type != ModelElementType.SkinDeformer ||
                data.Elements[mesh.To].Type != ModelElementType.Mesh) continue;
            var weights = sources[mesh.From].Select(i => data.Elements[i]).Where(e => e.Type == ModelElementType.SkinCluster)
                .Select(e => assets.ReadFields(e.Asset, AssetKind.Skin, SkinCluster.Load))
                .Where(c => nodes.ContainsKey(c.BoneElement)).ToArray();
            if (weights.Length != 0) clusters[data.Elements[mesh.To].Asset] = weights;
        }
        var definitions = data.Morphs.ToDictionary(c => c.Element);
        var byMesh = new Dictionary<Guid, List<int>>();
        foreach (var link in data.Connections)
        {
            if (data.Elements[link.From].Type != ModelElementType.BlendDeformer ||
                data.Elements[link.To].Type != ModelElementType.Mesh) continue;
            var id = data.Elements[link.To].Asset;
            foreach (int element in sources[link.From])
            {
                if (!definitions.TryGetValue(element, out var channel)) continue;
                if (!byMesh.TryGetValue(id, out var list)) byMesh.Add(id, list = []);
                list.Add(element);
                channels.TryAdd(element, new(element, data.Elements[element].Name, channel.Default));
            }
        }
        int budget = 8_000_000;
        foreach (var filter in filters)
        {
            clusters.TryGetValue(filter.Mesh, out var weights);
            byMesh.TryGetValue(filter.Mesh, out var elements);
            if (weights == null && elements == null) continue;
            result.Add(new(assets, filter, weights ?? [], nodes, data, elements, definitions, channels, ref budget));
        }
    }

    public void Update()
    {
        if (!_filter.IsAlive || !_filter.Enabled || !_filter.Node.ActiveInHierarchy) return;
        var local = Transform3.Inverse(_filter.Node.World);
        bool changed = _filter.Deformed == null;
        for (int i = 0; i < _bones.Length; i++)
        {
            if (!_bones[i].IsAlive) { _filter.Deformed = null; return; }
            var m = _inverse[i] * _bones[i].World * local;
            changed |= _palette[i] != m;
            _palette[i] = m;
        }
        foreach (var morph in _morphs) changed |= morph.Changed;
        if (!changed) return;
        var source = _mesh.Value;
        var input = source.Vertices;
        if (_morphs.Length != 0)
        {
            input.CopyTo(_morphed, 0);
            foreach (var morph in _morphs) morph.Apply(_morphed);
            input = _morphed;
        }
        _deformer.Apply(input, _palette, _vertices);
        // A new identity invalidates cached GPU geometry. Vertex storage is private to this instance.
        _filter.Deformed = new(_vertices, source.Indices, source.Parts, source.Images);
    }

    public void Dispose()
    {
        _filter.Deformed = null;
        _mesh.Dispose();
    }
}
