using System.Numerics;
using System.Runtime.CompilerServices;
using Toy3D.Assets;
using Toy3D.Core.Geometry;

namespace Toy3D.Rendering;

/// <summary>Per-part BVH. Split only the branches visited by a ray. Positions stay in
/// mesh space so instances share the index, while leaf tests retain world-space distances.</summary>
internal sealed class MeshPickIndex
{
    private const int LeafSize = 32;
    private readonly int[] _triangles;
    private readonly Node[] _nodes;
    private int _used = 1;
    internal int NodeCount => _used;

    // Internal nodes have Count == 0 and First points at two adjacent children.
    // A negative count marks an unsplittable leaf.
    private readonly record struct Node(Bounds Box, int First, int Count);

    private static int Capacity(int count) => 1 + (count / LeafSize) * 4;
    internal static long BytesFor(int count) => (long)count * sizeof(int) + (long)Capacity(count) * Unsafe.SizeOf<Node>();

    internal MeshPickIndex(MeshData mesh, int part)
    {
        var range = mesh.Parts[part];
        int count = range.IndexCount / 3;
        _triangles = new int[count];
        for (int i = 0; i < count; i++) _triangles[i] = range.FirstIndex + i * 3;
        _nodes = new Node[Capacity(count)];
        _nodes[0] = new(mesh.Bounds[part], 0, count);
    }

    // The first click may be the only query for a deformed mesh. Compile the
    // tight loops at full speed before scanning hundreds of thousands of triangles.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static float Scan(MeshData mesh, int part, in Matrix4x4 model, in Ray3 ray, float closest)
    {
        var range = mesh.Parts[part];
        if (model.IsIdentity)
        {
            var vertices = mesh.Vertices;
            var indices = mesh.Indices;
            for (int i = range.FirstIndex; i < range.FirstIndex + range.IndexCount; i += 3)
                if (ray.Intersect(vertices[indices[i]].Position, vertices[indices[i + 1]].Position,
                    vertices[indices[i + 2]].Position, out float d) && d < closest) closest = d;
            return closest;
        }
        for (int i = range.FirstIndex; i < range.FirstIndex + range.IndexCount; i += 3)
            closest = Triangle(mesh, i, model, ray, closest);
        return closest;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Triangle(MeshData mesh, int i, in Matrix4x4 model, in Ray3 ray, float closest)
    {
        var vertices = mesh.Vertices;
        var indices = mesh.Indices;
        return ray.Intersect(Vector3.Transform(vertices[indices[i]].Position, model),
            Vector3.Transform(vertices[indices[i + 1]].Position, model),
            Vector3.Transform(vertices[indices[i + 2]].Position, model), out float d) && d < closest ? d : closest;
    }

    internal float Intersect(MeshData mesh, in Matrix4x4 model, in Ray3 ray, float closest) =>
        Visit(0, 0, mesh, model, ray, closest);

    private float Visit(int index, int depth, MeshData mesh, in Matrix4x4 model, in Ray3 ray, float closest)
    {
        ref var node = ref _nodes[index];
        if (node.Count > LeafSize && depth < 32 && _used + 2 <= _nodes.Length) Split(ref node, mesh);
        if (node.Count != 0)
        {
            int end = node.First + Math.Abs(node.Count);
            for (int i = node.First; i < end; i++)
                closest = Triangle(mesh, _triangles[i], model, ray, closest);
            return closest;
        }

        int first = node.First, second = first + 1;
        float a = Entry(_nodes[first].Box, model, ray), b = Entry(_nodes[second].Box, model, ray);
        if (b < a) (a, b, first, second) = (b, a, second, first);
        if (a < closest) closest = Visit(first, depth + 1, mesh, model, ray, closest);
        if (b < closest) closest = Visit(second, depth + 1, mesh, model, ray, closest);
        return closest;
    }

    private static float Entry(in Bounds box, in Matrix4x4 model, in Ray3 ray)
    {
        // Allow for cancellation near a face when a small box is far from the model origin.
        // Transforming boxes instead of inverting the ray also covers flat and mirrored instances.
        var world = box.Transform(model);
        var size = Vector3.Max(Vector3.Abs(box.Min), Vector3.Abs(box.Max));
        var pad = (Vector3.Abs(model.Translation) +
            Vector3.Abs(new Vector3(model.M11, model.M12, model.M13)) * size.X +
            Vector3.Abs(new Vector3(model.M21, model.M22, model.M23)) * size.Y +
            Vector3.Abs(new Vector3(model.M31, model.M32, model.M33)) * size.Z) * 1e-6f;
        return ray.Intersect(new(world.Min - pad, world.Max + pad), out var t) ? t : float.PositiveInfinity;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Split(ref Node node, MeshData mesh)
    {
        int axis = Longest(node.Box.Extents);
        if (Partition(ref node, mesh, axis, node.Box.Center[axis] * 3)) return;

        // Long, thin triangles can all span the longest axis. In that case use
        // the spread of the centroid sums, without storing a second position array.
        var low = new Vector3(float.MaxValue);
        var high = new Vector3(float.MinValue);
        foreach (int i in _triangles.AsSpan(node.First, node.Count))
        {
            var sum = mesh.Vertices[mesh.Indices[i]].Position + mesh.Vertices[mesh.Indices[i + 1]].Position +
                mesh.Vertices[mesh.Indices[i + 2]].Position;
            low = Vector3.Min(low, sum);
            high = Vector3.Max(high, sum);
        }
        axis = Longest(high - low);
        if (low[axis] < high[axis])
        {
            float plane = (low[axis] + high[axis]) * .5f;
            // Adjacent floats may round the midpoint back to the lower endpoint.
            if (Partition(ref node, mesh, axis, plane > low[axis] ? plane : high[axis])) return;
        }
        node = node with { Count = -node.Count };

        static int Longest(Vector3 size)
        {
            int axis = size.Y > size.X ? 1 : 0;
            return size.Z > size[axis] ? 2 : axis;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private bool Partition(ref Node node, MeshData mesh, int axis, float plane)
    {
        int next = node.First, end = next + node.Count;
        var leftMin = new Vector3(float.MaxValue);
        var leftMax = new Vector3(float.MinValue);
        var rightMin = leftMin;
        var rightMax = leftMax;
        var vertices = mesh.Vertices;
        var indices = mesh.Indices;
        for (int i = next; i < end; i++)
        {
            int start = _triangles[i];
            var a = vertices[indices[start]].Position;
            var b = vertices[indices[start + 1]].Position;
            var c = vertices[indices[start + 2]].Position;
            var min = Vector3.Min(a, Vector3.Min(b, c));
            var max = Vector3.Max(a, Vector3.Max(b, c));
            if (a[axis] + b[axis] + c[axis] < plane)
            {
                leftMin = Vector3.Min(leftMin, min);
                leftMax = Vector3.Max(leftMax, max);
                _triangles[i] = _triangles[next];
                _triangles[next++] = start;
            }
            else
            {
                rightMin = Vector3.Min(rightMin, min);
                rightMax = Vector3.Max(rightMax, max);
            }
        }
        if (next == node.First || next == end) return false;
        _nodes[_used] = new(new(leftMin, leftMax), node.First, next - node.First);
        _nodes[_used + 1] = new(new(rightMin, rightMax), next, end - next);
        node = new(node.Box, _used, 0);
        _used += 2;
        return true;
    }
}
