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
        Triangles = objects.Sum(o => o.Mesh.Parts[o.Part].IndexCount / 3);
        Vertices = new Point[objects.Sum(o => o.Mesh.Vertices.Length)];
        Materials = new Surface[objects.Count];
        // 4-word header, packed triangle indices, one material index per face, then light CDF entries.
        var indices = new uint[checked(4 + 4 * Triangles)];
        var lights = new List<(int Triangle, float Weight)>();
        int vertex = 0, triangle = 0;
        float total = 0;
        for (int m = 0; m < objects.Count; m++)
        {
            var obj = objects[m];
            var instance = obj.Instance;
            if (!Matrix4x4.Invert(instance.Model, out var inverse)) throw new InvalidDataException("Singular model.");
            var normals = Matrix4x4.Transpose(inverse);
            var emission = Vector3.Max(obj.Emission, Vector3.Zero);
            float power = Vector3.Dot(emission, new(0.2126f, 0.7152f, 0.0722f));
            Materials[m] = new(instance.Tint, new(emission, (int)obj.Surface),
                new(obj.Roughness, obj.Ior, obj.BumpScale, MapIndex(obj.Color, obj.Sampler)),
                new(MapIndex(obj.Height), MapIndex(obj.Opacity), power, MapIndex(obj.Normal) + (obj.Normal?.Format == TextureFormat.BC5 ? MapLimit : 0)));
            int first = vertex;
            foreach (var v in obj.Mesh.Vertices)
            {
                var p = Vector3.Transform(v.Position, instance.Model);
                var n = Vector3.Normalize(Vector3.TransformNormal(v.Normal, normals));
                var uv = v.UV * instance.Tiling;
                Vertices[vertex++] = new(new(p, uv.X), new(n, uv.Y));
            }

            var part = obj.Mesh.Parts[obj.Part];
            var source = obj.Mesh.Indices.AsSpan(part.FirstIndex, part.IndexCount);
            for (int i = 0; i < source.Length; i += 3, triangle++)
            {
                int offset = 4 + 3 * triangle;
                for (int k = 0; k < 3; k++) indices[offset + k] = (uint)first + source[i + k];
                indices[4 + 3 * Triangles + triangle] = (uint)m;
                if (power <= 0) continue;
                Vector3 Position(int k) => obj.Mesh.Vertices[obj.Mesh.Indices[part.FirstIndex + i + k]].Position;
                var a = Position(0);
                var u = Vector3.TransformNormal(Position(1) - a, instance.Model);
                var v = Vector3.TransformNormal(Position(2) - a, instance.Model);
                float weight = 0.5f * Vector3.Cross(u, v).Length() * power;
                if (weight > 0) lights.Add((triangle, total += weight));
            }
        }
        if (!float.IsFinite(total)) throw new InvalidDataException("Invalid emissive power.");
        int start = indices.Length;
        Array.Resize(ref indices, checked(start + 2 * lights.Count));
        indices[0] = (uint)Triangles;
        indices[1] = (uint)lights.Count;
        indices[2] = BitConverter.SingleToUInt32Bits(total);
        foreach (var light in lights)
        {
            indices[start++] = (uint)light.Triangle;
            indices[start++] = BitConverter.SingleToUInt32Bits(light.Weight / total);
        }
        Indices = indices;
    }

    private int MapIndex(TextureData? texture, Sampling sampling = default)
    {
        if (texture == null) return -1;
        var map = new Map(texture, sampling);
        int index = Maps.IndexOf(map);
        if (index >= 0) return index;
        if (Maps.Count >= MapLimit) throw new NotSupportedException($"At most {MapLimit} sampled maps per traced scene.");
        Maps.Add(map);
        return Maps.Count - 1;
    }
}
