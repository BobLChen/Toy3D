using System.Buffers;
using System.Numerics;
using Toy3D.Assets;

namespace Toy3D.Rendering;

/// <summary>One world-space triangle stream, shared by traversal, shading and light sampling.</summary>
internal sealed class TraceGeometry
{
    public const int MapLimit = 16;
    public readonly record struct Map(TextureData Image, Sampling Sampler);
    public readonly record struct Point(Vector4 PositionU, Vector4 NormalV);
    public readonly record struct Surface(Vector4 Color, Vector4 Emission, Vector4 Parameters, Vector4 Maps);
    public List<Map> Maps { get; } = [];
    public Point[] Vertices { get; }
    public uint[] Indices { get; }
    public Surface[] Materials { get; }
    public int Triangles { get; }

    public TraceGeometry(IReadOnlyList<TraceObject> objects)
    {
        Materials = new Surface[objects.Count];
        int lightCount = 0;
        for (int m = 0; m < objects.Count; ++m)
        {
            var obj = objects[m];
            var surface = Materials[m] = Describe(obj, Maps);
            int faces = obj.Mesh.Parts[obj.Part].IndexCount / 3;
            Triangles = checked(Triangles + faces);
            if (surface.Maps.Z > 0) lightCount += faces;
        }
        // 4-word header, packed triangle indices, one material index per face, then light CDF entries.
        int lights = checked(4 + 4 * Triangles);
        var indices = new uint[checked(lights + 2 * lightCount)];
        Vertices = new Point[MapVertices(objects, indices.AsSpan(4, 3 * Triangles))];
        int end = lights;
        int vertex = 0, triangle = 0;
        float total = 0;
        for (int m = 0; m < objects.Count; m++)
        {
            var obj = objects[m];
            var instance = obj.Instance;
            if (!Matrix4x4.Invert(instance.Model, out var inverse)) throw new InvalidDataException("Singular model.");
            var normals = Matrix4x4.Transpose(inverse);
            float power = Materials[m].Maps.Z;
            var part = obj.Mesh.Parts[obj.Part];
            var source = obj.Mesh.Indices.AsSpan(part.FirstIndex, part.IndexCount);
            var target = indices.AsSpan(4 + 3 * triangle, source.Length);
            if (Direct(obj.Mesh))
            {
                int first = vertex;
                foreach (var v in obj.Mesh.Vertices) Vertices[vertex++] = Transform(v);
                for (int i = 0; i < source.Length; i++) target[i] = (uint)first + source[i];
            }
            else
            {
                // Remapped indices are assigned in first-use order across consecutive parts.
                for (int i = 0; i < source.Length; i++)
                    if (target[i] == vertex) Vertices[vertex++] = Transform(obj.Mesh.Vertices[source[i]]);
            }

            Point Transform(Vertex v)
            {
                var p = Vector3.Transform(v.Position, instance.Model);
                var n = Vector3.Normalize(Vector3.TransformNormal(v.Normal, normals));
                var uv = v.UV * instance.Tiling;
                return new(new(p, uv.X), new(n, uv.Y));
            }

            for (int i = 0; i < source.Length; i += 3, triangle++)
            {
                indices[4 + 3 * Triangles + triangle] = (uint)m;
                if (power <= 0) continue;
                Vector3 Position(int k) => obj.Mesh.Vertices[obj.Mesh.Indices[part.FirstIndex + i + k]].Position;
                var a = Position(0);
                var u = Vector3.TransformNormal(Position(1) - a, instance.Model);
                var v = Vector3.TransformNormal(Position(2) - a, instance.Model);
                float weight = 0.5f * Vector3.Cross(u, v).Length() * power;
                if (weight > 0)
                {
                    indices[end++] = (uint)triangle;
                    indices[end++] = BitConverter.SingleToUInt32Bits(total += weight);
                }
            }
        }
        if (!float.IsFinite(total)) throw new InvalidDataException("Invalid emissive power.");
        // Degenerate emissive triangles contribute no probability mass.
        if (end < indices.Length) Array.Resize(ref indices, end);
        indices[0] = (uint)Triangles;
        indices[1] = (uint)((end - lights) / 2);
        indices[2] = BitConverter.SingleToUInt32Bits(total);
        for (int i = lights + 1; i < end; i += 2)
            indices[i] = BitConverter.SingleToUInt32Bits(BitConverter.UInt32BitsToSingle(indices[i]) / total);
        Indices = indices;
    }

    private static bool Direct(MeshData mesh) => mesh.Parts.Length == 1 && mesh.Vertices.Length <= mesh.Indices.Length;

    private static int MapVertices(IReadOnlyList<TraceObject> objects, Span<uint> indices)
    {
        int count = 0, cursor = 0, first = 0;
        int[]? map = null;
        try
        {
            for (int m = 0; m < objects.Count; ++m)
            {
                var obj = objects[m];
                var mesh = obj.Mesh;
                var part = mesh.Parts[obj.Part];
                if (Direct(mesh))
                {
                    count = checked(count + mesh.Vertices.Length);
                    cursor += part.IndexCount;
                    continue;
                }

                if (map == null || map.Length < mesh.Vertices.Length)
                {
                    var next = ArrayPool<int>.Shared.Rent(mesh.Vertices.Length);
                    Array.Clear(next);
                    if (map != null) ArrayPool<int>.Shared.Return(map);
                    map = next;
                }
                if (m != 0)
                {
                    var prior = objects[m - 1];
                    if (prior.Mesh != mesh || prior.Instance.Model != obj.Instance.Model ||
                        prior.Instance.Tiling != obj.Instance.Tiling) first = count;
                }
                // One-based destinations below the current group are stale. No clearing between instances.
                foreach (uint source in mesh.Indices.AsSpan(part.FirstIndex, part.IndexCount))
                {
                    ref int slot = ref map[source];
                    if (slot <= first) slot = checked(++count);
                    indices[cursor++] = (uint)(slot - 1);
                }
            }
            return count;
        }
        finally
        {
            if (map != null) ArrayPool<int>.Shared.Return(map);
        }
    }

    internal static Surface Describe(in TraceObject obj, List<Map> maps)
    {
        var emission = Vector3.Max(obj.Emission, Vector3.Zero);
        float power = Vector3.Dot(emission, new(0.2126f, 0.7152f, 0.0722f));
        return new(obj.Instance.Tint, new(emission, (int)obj.Surface),
            new(obj.Roughness, obj.Ior, obj.BumpScale, MapIndex(obj.Color, obj.Sampler)),
            new(MapIndex(obj.Height), MapIndex(obj.Opacity), power,
                MapIndex(obj.Normal) + (obj.Normal?.Format == TextureFormat.BC5 ? MapLimit : 0)));

        int MapIndex(TextureData? texture, Sampling sampling = default)
        {
            if (texture == null) return -1;
            var map = new Map(texture, sampling);
            int index = maps.IndexOf(map);
            if (index >= 0) return index;
            if (maps.Count >= MapLimit) throw new NotSupportedException($"At most {MapLimit} sampled maps per traced scene.");
            maps.Add(map);
            return maps.Count - 1;
        }
    }
}
