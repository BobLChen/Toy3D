using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core.Geometry;

namespace Toy3D.Scenes;

internal sealed partial class SkinInstance
{
    private MeshData? _stream;
    private Bounds?[]? _boneBoxes;
    private ulong _boxesRevision, _streamRevision;
    internal ulong SourceRevision { get; private set; }
    internal ulong PoseRevision { get; private set; }
    internal ReadOnlyMemory<Vertex> InputMemory => _morphs?.Vertices ?? _mesh.Value.Vertices;
    internal ReadOnlySpan<Vertex> Input => InputMemory.Span;
    internal SkinDeformer Influences => _deformer;
    internal ReadOnlySpan<int> Offsets => _deformer.Offsets;
    internal ReadOnlySpan<SkinDeformer.Weight> Weights => _deformer.Weights;
    internal ReadOnlySpan<Matrix4x4> Palette => _palette;
    internal ReadOnlyMemory<Matrix4x4> PaletteMemory => _palette;
    internal bool HasCpuMesh => _cpu != null;

    // Shared by all raster passes. Keep a stable identity per animated instance, even when
    // multiple nodes use the same imported mesh. The asset's bind-pose bounds stay untouched.
    internal MeshData? RasterStream()
    {
        const int maxBytes = 128 * 1024 * 1024;
        int vertices = _deformer.VertexCount;
        if (_bones.Length == 0 || Weights.IsEmpty || vertices > 65535 * 64 || _deformer.MaximumWeights > 256 ||
            36L * vertices + 4 + 8L * Weights.Length > maxBytes || _palette.Length * 64L > maxBytes)
            return null;
        if (_stream == null)
        {
            var original = _mesh.Value;
            _stream = new(original.Vertices, original.Indices, original.Parts, original.Images);
            _boneBoxes = new Bounds?[_bones.Length + 1];
        }
        if (_streamRevision == PoseRevision) return _stream;
        var boxes = _boneBoxes!;
        if (_boxesRevision != SourceRevision)
        {
            Array.Clear(boxes);
            var input = Input;
            var ranges = Offsets;
            var influences = Weights;
            for (int v = 0; v < vertices; v++)
            {
                var position = input[v].Position;
                if (ranges[v] == ranges[v + 1]) Include(_bones.Length, position);
                for (int j = ranges[v]; j < ranges[v + 1]; j++) Include(influences[j].Bone, position);
            }
            _boxesRevision = SourceRevision;
        }

        // Every skinned point is a convex combination of transformed points in these boxes.
        // Unweighted vertices keep their input position, including morph offsets.
        PrepareNormals();
        Bounds? merged = boxes[^1];
        for (int i = 0; i < _bones.Length; i++)
        {
            if (boxes[i] is not { } box) continue;
            var next = box.Transform(_palette[i]);
            merged = merged?.Include(next.Min).Include(next.Max) ?? next;
        }
        var bounds = merged!.Value;
        var padding = (Vector3.Abs(bounds.Min) + Vector3.Abs(bounds.Max) + Vector3.One) * 0.0001f;
        Array.Fill(_stream.Bounds, new Bounds(bounds.Min - padding, bounds.Max + padding));
        _streamRevision = PoseRevision;
        return _stream;

        void Include(int index, Vector3 point) => boxes[index] = boxes[index]?.Include(point) ?? new Bounds(point, point);
    }
}
