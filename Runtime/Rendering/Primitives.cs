using System.Numerics;
using Toy3D.Assets;
using Toy3D.Scenes;

namespace Toy3D.Rendering;

public static class Primitives
{
    public static MeshData Get(Primitive shape) => shape switch
    {
        Primitive.Triangle => Triangle.Value,
        Primitive.Plane => Plane.Value,
        Primitive.Quad => Quad.Value,
        Primitive.Cube => Cube.Value,
        Primitive.Sphere => Sphere.Value,
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    private static readonly Lazy<MeshData> Triangle = new(() => new(
    [
        new(new(-0.5f, -0.5f, 0), Vector3.UnitZ, new(0, 1)),
        new(new(0.5f, -0.5f, 0), Vector3.UnitZ, new(1, 1)),
        new(new(0, 0.5f, 0), Vector3.UnitZ, new(0.5f, 0)),
    ], [0, 1, 2]));

    private static readonly Lazy<MeshData> Quad = new(() => Faces([Vector3.UnitZ], 0));
    private static readonly Lazy<MeshData> Plane = new(() => Faces([Vector3.UnitY], 0));
    private static readonly Lazy<MeshData> Cube = new(() =>
        Faces([Vector3.UnitY, -Vector3.UnitY, Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ], 0.5f));
    private static readonly Lazy<MeshData> Sphere = new(() => LatitudeSphere(48, 32));

    private static MeshData Faces(Vector3[] normals, float radius)
    {
        List<Vertex> vertices = [];
        List<uint> indices = [];
        foreach (var n in normals)
        {
            uint i = (uint)vertices.Count;
            var right = Vector3.Cross(n.Y == 0 ? Vector3.UnitY : -Vector3.UnitZ, n) * 0.5f;
            var up = Vector3.Cross(n, right);
            var center = n * radius;
            vertices.Add(new(center - right - up, n, new(0, 1)));
            vertices.Add(new(center + right - up, n, new(1, 1)));
            vertices.Add(new(center + right + up, n, new(1, 0)));
            vertices.Add(new(center - right + up, n, new(0, 0)));
            indices.AddRange([i, i + 1, i + 2, i, i + 2, i + 3]);
        }
        return new([.. vertices], [.. indices]);
    }

    private static MeshData LatitudeSphere(int columns, int rows)
    {
        List<Vertex> vertices = [];
        List<uint> indices = [];
        for (int y = 0; y <= rows; y++)
        for (int x = 0; x <= columns; x++)
        {
            float u = (float)x / columns, v = (float)y / rows;
            var (s, c) = MathF.SinCos(v * MathF.PI);
            var (a, b) = MathF.SinCos(u * MathF.Tau);
            var n = new Vector3(s * b, c, s * a);
            vertices.Add(new(n * 0.5f, n, new(u, v)));
            if (x == columns || y == rows) continue;
            uint i = (uint)(y * (columns + 1) + x), j = i + (uint)columns + 1;
            if (y > 0) indices.AddRange([i, i + 1, j]);
            if (y + 1 < rows) indices.AddRange([j, i + 1, j + 1]);
        }
        return new([.. vertices], [.. indices]);
    }
}
