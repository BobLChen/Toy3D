using System.Numerics;
using Toy3D.Assets;

namespace Toy3D.Scenes;

/// <summary>A closed cut solid. Add Center to its local vertices to recover the input coordinate system.</summary>
public readonly record struct SolidPiece(MeshData Mesh, Vector3 Center, double Volume);

/// <summary>Clip a consistently wound solid. Every cap shares the original cut edges, including UV seams.</summary>
public static class MeshSlicer
{
    private const int MaxFaces = 16384, MaxContour = 2048;
    private readonly record struct Properties(Vector3 Center, double SignedVolume, Vector3 Size);
    private readonly record struct Corner(Vertex Vertex, float Distance);

    /// <summary>Distance is measured along the unit normal in model coordinates. Returns the positive half first.</summary>
    public static (SolidPiece Positive, SolidPiece Negative) Slice(MeshData source, Vector3 normal, float distance, Vector4 interior)
    {
        if (!(normal.LengthSquared() > 1e-12f && float.IsFinite(normal.LengthSquared())) || !float.IsFinite(distance))
            throw new ArgumentException("Choose a finite plane with a nonzero normal.");
        var properties = Inspect(source);
        return Split(source, properties, new Vector4(Vector3.Normalize(normal), distance), interior);
    }

    internal static void Validate(MeshData source) => Inspect(source);

    // Sum signed tetrahedra about a nearby reference point, including the first moment for the pivot.
    private static Properties Inspect(MeshData source) => Inspect(source.Vertices, source.Indices, source.Parts.Length);

    private static Properties Inspect(Vertex[] vertices, uint[] indices, int partCount)
    {
        if (vertices.Length > MaxFaces * 3 || indices.Length > MaxFaces * 3 || partCount > 256)
            throw new InvalidDataException("A solid supports up to 16384 triangles, 49152 vertices and 256 parts.");
        var reference = Position(0);
        var min = reference;
        var max = reference;
        double volume = 0, x = 0, y = 0, z = 0;
        var edges = new Dictionary<(Vector3, Vector3), int>(indices.Length);
        var parent = new int[indices.Length / 3];
        for (int i = 0; i < indices.Length; i += 3)
        {
            var a = Position(i);
            var b = Position(i + 1);
            var c = Position(i + 2);
            int face = i / 3;
            parent[face] = face;
            if (!edges.TryAdd((a, b), face) || !edges.TryAdd((b, c), face) || !edges.TryAdd((c, a), face) ||
                !(Vector3.Cross(b - a, c - a).LengthSquared() > 1e-24f))
                throw new InvalidDataException("A solid requires distinct, non-degenerate triangles with consistent winding.");
            min = Vector3.Min(min, Vector3.Min(a, Vector3.Min(b, c)));
            max = Vector3.Max(max, Vector3.Max(a, Vector3.Max(b, c)));
            a -= reference;
            b -= reference;
            c -= reference;
            double v = Triple(a, b, c);
            volume += v;
            x += v * ((double)a.X + b.X + c.X);
            y += v * ((double)a.Y + b.Y + c.Y);
            z += v * ((double)a.Z + b.Z + c.Z);
        }
        int islands = parent.Length;
        foreach (var ((a, b), face) in edges)
        {
            if (!edges.TryGetValue((b, a), out int other))
                throw new InvalidDataException("Cutting requires a closed solid without open edges.");
            int left = Root(face), right = Root(other);
            if (left == right) continue;
            parent[left] = right;
            islands--;
        }
        if (islands != 1) throw new InvalidDataException("Cut one connected solid at a time.");
        var size = max - min;
        double extent = size.Length();
        if (!(Math.Abs(volume) > 1e-10 * extent * extent * extent && double.IsFinite(volume)))
            throw new InvalidDataException("The solid has no usable volume.");
        var center = new Vector3((float)(x / (4 * volume)), (float)(y / (4 * volume)), (float)(z / (4 * volume))) + reference;
        return new(center, volume / 6, size);

        Vector3 Position(int index) => vertices[indices[index]].Position;
        int Root(int face)
        {
            while (face != parent[face]) face = parent[face] = parent[parent[face]];
            return face;
        }
    }

    private static double Triple(Vector3 a, Vector3 b, Vector3 c) =>
        a.X * ((double)b.Y * c.Z - (double)b.Z * c.Y) +
        a.Y * ((double)b.Z * c.X - (double)b.X * c.Z) +
        a.Z * ((double)b.X * c.Y - (double)b.Y * c.X);

    private static (SolidPiece, SolidPiece) Split(MeshData source, Properties properties, Vector4 plane, Vector4 tint)
    {
        var first = Half(source, properties, plane, tint);
        var second = Half(source, properties, -plane, tint);
        double volume = Math.Abs(properties.SignedVolume);
        if (Math.Abs(first.Volume + second.Volume - volume) > volume * 0.0001)
            throw new InvalidDataException("Cut volumes do not add up to the original solid.");
        return (first, second);
    }

    internal static MeshData Replay(MeshData source, Vector4[] cuts, Vector4 tint)
    {
        if (cuts.Length is < 1 or > 24) throw new InvalidDataException("Invalid fragment depth.");
        foreach (var plane in cuts) source = Half(source, Inspect(source), plane, tint).Mesh;
        return source;
    }

    private static SolidPiece Half(MeshData source, Properties properties, Vector4 plane, Vector4 tint)
    {
        var normal = new Vector3(plane.X, plane.Y, plane.Z);
        if (!(Math.Abs(normal.LengthSquared() - 1) < 1e-5f && float.IsFinite(plane.W) && float.IsFinite(tint.LengthSquared())))
            throw new InvalidDataException("Invalid plane or interior color.");
        float epsilon = properties.Size.Length() * 1e-6f;
        var indices = new List<uint>();
        var parts = new List<MeshPart>();
        var vertices = new List<Vertex>();
        var unique = new Dictionary<Vertex, uint>();
        var rim = new Dictionary<Vector3, Vector3>();
        Span<Corner> corners = stackalloc Corner[3];
        Span<Corner> clipped = stackalloc Corner[4];
        foreach (var part in source.Parts)
        {
            int start = indices.Count;
            for (int i = part.FirstIndex; i < part.FirstIndex + part.IndexCount; i += 3)
            {
                for (int k = 0; k < 3; k++)
                {
                    var v = source.Vertices[source.Indices[i + k]];
                    float d = Vector3.Dot(normal, v.Position) - plane.W;
                    corners[k] = new(v, Math.Abs(d) <= epsilon ? 0 : d);
                }
                int count = 0;
                for (int k = 0; k < 3; k++)
                {
                    var a = corners[k];
                    var b = corners[(k + 1) % 3];
                    if (a.Distance >= 0) clipped[count++] = a;
                    if (a.Distance > 0 && b.Distance < 0 || b.Distance > 0 && a.Distance < 0)
                        clipped[count++] = new(Intersect(a, b), 0);
                }
                if (count < 3) continue;
                // Walk the new cap in the opposite direction to this face.
                for (int k = 0; k < count; k++)
                {
                    var a = clipped[k];
                    var b = clipped[(k + 1) % count];
                    if (a.Distance != 0 || b.Distance != 0) continue;
                    if (!rim.TryAdd(b.Vertex.Position, a.Vertex.Position) || rim.Count > MaxContour)
                        throw new InvalidDataException("Cut contour branches or exceeds 2048 edges.");
                }
                for (int k = 2; k < count; k++)
                {
                    indices.Add(Index(clipped[0].Vertex));
                    indices.Add(Index(clipped[k - 1].Vertex));
                    indices.Add(Index(clipped[k].Vertex));
                }
            }
            if (indices.Count != start)
                parts.Add(part with { FirstIndex = start, IndexCount = indices.Count - start });
        }
        if (rim.Count < 3) throw new InvalidDataException("Plane misses the interior of the solid.");
        var loop = new Vector3[rim.Count];
        var point = rim.Keys.First();
        for (int i = 0; i < loop.Length; i++)
        {
            loop[i] = point;
            if (!rim.Remove(point, out point)) throw new InvalidDataException("Expected one simple closed cut contour.");
        }
        if (point != loop[0]) throw new InvalidDataException("The cut contour does not close.");
        int offset = indices.Count;
        var u = Vector3.Normalize(Vector3.Cross(Math.Abs(normal.Y) < 0.8f ? Vector3.UnitY : Vector3.UnitX, normal));
        var vAxis = Vector3.Cross(-normal, u);
        uint cap = (uint)vertices.Count;
        foreach (var p in loop) vertices.Add(new(p, -normal, new(Vector3.Dot(p, u), Vector3.Dot(p, vAxis))));
        var axis = -normal * Math.Sign(properties.SignedVolume);
        var middle = Vector3.Zero;
        foreach (var p in loop) middle += p - loop[0];
        middle = loop[0] + middle / loop.Length;
        bool fan = true;
        for (int k = 0; k < loop.Length; k++)
            if (Triple(loop[k] - middle, loop[(k + 1) % loop.Length] - middle, axis) <= 1e-12) fan = false;
        if (fan)
        {
            // Avoid thin ears where the section crosses a tessellated planar face.
            uint center = (uint)vertices.Count;
            vertices.Add(new(middle, -normal, new(Vector3.Dot(middle, u), Vector3.Dot(middle, vAxis))));
            for (int k = 0; k < loop.Length; k++)
            {
                indices.Add(center);
                indices.Add(cap + (uint)k);
                indices.Add(cap + (uint)((k + 1) % loop.Length));
            }
        }
        else Triangulate(loop, axis, cap, indices);
        parts.Add(new(offset, indices.Count - offset, tint));
        var positions = vertices.ToArray();
        var topology = indices.ToArray();
        var measure = Inspect(positions, topology, parts.Count);
        if (!(measure.SignedVolume / properties.SignedVolume is > 1e-6 and < 0.999999))
            throw new InvalidDataException("Cut produces a vanishing fragment.");
        for (int i = 0; i < positions.Length; i++)
        {
            ref var vertex = ref positions[i];
            vertex = vertex with { Position = vertex.Position - measure.Center };
        }
        // Recentering a very thin triangle can round its points onto the same line.
        for (int i = 0; i < topology.Length; i += 3)
        {
            var a = positions[topology[i]].Position;
            var b = positions[topology[i + 1]].Position;
            var c = positions[topology[i + 2]].Position;
            if (Vector3.Cross(b - a, c - a).LengthSquared() <= 1e-24f)
                throw new InvalidDataException("The cut collapses a face at the new pivot.");
        }
        return new(new(positions, topology, parts.ToArray(), source.Images), measure.Center, Math.Abs(measure.SignedVolume));

        uint Index(Vertex vertex)
        {
            if (unique.TryGetValue(vertex, out uint index)) return index;
            index = (uint)vertices.Count;
            vertices.Add(vertex);
            unique.Add(vertex, index);
            return index;
        }
    }

    private static Vertex Intersect(Corner a, Corner b)
    {
        // Both windings and both signs of a plane must round to the exact same position.
        var p = a.Vertex.Position;
        var q = b.Vertex.Position;
        if (p.X > q.X || p.X == q.X && (p.Y > q.Y || p.Y == q.Y && p.Z > q.Z)) (a, b) = (b, a);
        float t = a.Distance / (a.Distance - b.Distance);
        var n = Vector3.Lerp(a.Vertex.Normal, b.Vertex.Normal, t);
        return new(Vector3.Lerp(a.Vertex.Position, b.Vertex.Position, t),
            n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : a.Vertex.Normal, Vector2.Lerp(a.Vertex.UV, b.Vertex.UV, t));
    }

    // Ear clipping keeps intermediate points on straight edges. Dropping these would leave T-junctions.
    private static void Triangulate(Vector3[] loop, Vector3 axis, uint offset, List<uint> indices)
    {
        var left = Enumerable.Range(0, loop.Length).ToList();
        int budget = 8_000_000;
        int cursor = 0, rejected = 0;
        while (left.Count >= 3)
        {
            int a = left[(cursor + left.Count - 1) % left.Count], b = left[cursor], c = left[(cursor + 1) % left.Count];
            if (!Ear(a, b, c))
            {
                if (++rejected == left.Count) throw new InvalidDataException("Cannot triangulate the cut contour.");
                cursor = (cursor + 1) % left.Count;
                continue;
            }
            indices.Add(offset + (uint)a);
            indices.Add(offset + (uint)b);
            indices.Add(offset + (uint)c);
            left.RemoveAt(cursor);
            cursor = (cursor + 1) % left.Count;
            rejected = 0;
        }

        bool Ear(int a, int b, int c)
        {
            if (!(Area(a, b, c) > 1e-12)) return false;
            foreach (int p in left)
            {
                if (--budget < 0) throw new InvalidDataException("Cut contour is too complex.");
                if (p == a || p == b || p == c) continue;
                if (Area(a, b, p) >= -1e-12 && Area(b, c, p) >= -1e-12 && Area(c, a, p) >= -1e-12) return false;
            }
            return true;
        }

        double Area(int a, int b, int c) => Triple(loop[b] - loop[a], loop[c] - loop[a], axis);
    }

    internal readonly record struct Shard(SolidPiece Piece, Vector4[] Cuts);

    internal static Shard[] Shatter(MeshData source, Vector4[] prefix, int count, int seed, Vector4 tint, Vector4? plane)
    {
        if (count is < 2 or > 64 || plane.HasValue && count != 2 || !float.IsFinite(tint.LengthSquared()))
            throw new InvalidDataException("Use 2–64 pieces and a finite interior color.");
        var initial = Inspect(source);
        var shards = new Shard[count];
        shards[0] = new(new(source, default, Math.Abs(initial.SignedVolume)), prefix);
        var random = new Random(seed);
        int faces = source.Indices.Length / 3;
        for (int i = 1; i < count; i++)
        {
            int largest = 0;
            for (int k = 1; k < i; k++)
                if (shards[k].Piece.Volume > shards[largest].Piece.Volume) largest = k;
            var (piece, cuts) = shards[largest];
            if (cuts.Length >= 24) throw new InvalidDataException("Fragment depth exceeds 24 cuts.");
            var properties = i == 1 ? initial : Inspect(piece.Mesh);
            for (int attempt = 0; ; attempt++)
            {
                var cut = plane ?? Choose(properties);
                try
                {
                    var (a, b) = Split(piece.Mesh, properties, cut, tint);
                    if (plane == null && Math.Min(a.Volume, b.Volume) < 0.2 * piece.Volume && attempt < 5) continue;
                    shards[largest] = new(a with { Center = a.Center + piece.Center }, [.. cuts, cut]);
                    shards[i] = new(b with { Center = b.Center + piece.Center }, [.. cuts, -cut]);
                    faces += (a.Mesh.Indices.Length + b.Mesh.Indices.Length - piece.Mesh.Indices.Length) / 3;
                    break;
                }
                catch (InvalidDataException) when (plane == null && attempt < 5)
                {
                    // A concave solid may admit a simple section only in some directions.
                }
            }
            if (faces > 65536) throw new InvalidDataException("The fragments exceed 65536 combined triangles.");
        }
        return shards;

        Vector4 Choose(Properties properties)
        {
            var size = properties.Size;
            float extent = Math.Max(size.X, Math.Max(size.Y, size.Z));
            var n = Vector3.Normalize(new Vector3(Sample(), Sample(), Sample()) * (size / extent + new Vector3(0.25f)));
            float d = Vector3.Dot(n, properties.Center) + Vector3.Dot(Vector3.Abs(n), size) * Sample() * 0.09f;
            return new(n, d);
        }

        float Sample() => random.NextSingle() * 2 - 1;
    }
}
