using System.Diagnostics;
using System.Numerics;
using Toy3D.Assets;
using Toy3D.Scenes;
using static Tests;

internal static class SkinBindingCases
{
    private static SkinCluster Bone(uint[] points, float[] weights) =>
        new(0, Matrix4x4.Identity, Matrix4x4.Identity, points, weights);

    internal static void Run()
    {
        Measure(false);
        Measure(true);
        Compare(false);
        Compare(true);
        ParallelPoses(64);
        ParallelPoses(128);
        new SkinDeformer([], []).Apply([], [], []);
        Reject<InvalidDataException>(() => new SkinDeformer([0], [Bone([0], [])]));
        Reject<InvalidDataException>(() => new SkinDeformer([0], [Bone([0], [float.NaN])]));
        Reject<InvalidDataException>(() => new SkinDeformer([1], [Bone([0], [float.PositiveInfinity])]));
        Reject<InvalidDataException>(() => new SkinDeformer([1], [Bone([1, 1], [float.MaxValue, float.MaxValue])]));
        Reject<InvalidDataException>(() => new SkinDeformer(new uint[4001],
            [Bone(new uint[2000], Enumerable.Repeat(1f, 2000).ToArray())]));
    }

    private static void ParallelPoses(int count)
    {
        var points = Enumerable.Range(0, count).Select(i => (uint)i).ToArray();
        var skin = new SkinDeformer(points, points.Select(i => Bone([i], [1])).ToArray());
        var source = points.Select(i => new Vertex(new(i, 1, 2), Vector3.UnitY, default)).ToArray();
        var invalid = Enumerable.Repeat(Matrix4x4.Identity, count).ToArray();
        invalid[^1] = default;
        Reject<ArgumentException>(() => skin.Apply(source, invalid, new Vertex[count]));
        var valid = new bool[256];
        Parallel.For(0, valid.Length, pose =>
        {
            var rotation = Matrix4x4.CreateRotationZ(pose * 0.013f);
            var palette = Enumerable.Repeat(rotation, count).ToArray();
            var expected = Vector3.TransformNormal(Vector3.UnitY, rotation);
            var output = new Vertex[count];
            skin.Apply(source, palette, output);
            valid[pose] = output.All(v => Vector3.DistanceSquared(v.Normal, expected) < 1e-10f);
        });
        Check(valid.All(ok => ok));
    }

    private static void Compare(bool sparse)
    {
        var rng = new Random(1123);
        uint Point(int i) => sparse ? uint.MaxValue - (uint)i * 100003 : (uint)i;
        uint[] points = Enumerable.Range(0, 257).Select(i => Point(i % 39)).ToArray();
        var source = points.Select((p, i) => new Vertex(new(i, -1, i % 5), new(1, 2, i % 7), new(i, 0))).ToArray();
        var output = new Vertex[points.Length];
        var palette = new Matrix4x4[13];
        var normals = new Matrix4x4[palette.Length];
        var bones = new SkinCluster[palette.Length];
        for (int b = 0; b < bones.Length; b++)
        {
            palette[b] = Matrix4x4.CreateScale(0.5f + b, -2, 3) * Matrix4x4.CreateRotationY(0.73f * b)
                * Matrix4x4.CreateTranslation(2 * b, -b, 1);
            Check(Matrix4x4.Invert(palette[b], out var inverse));
            normals[b] = Matrix4x4.Transpose(inverse);
            uint[] keys = Enumerable.Range(0, 64).Select(_ => Point(rng.Next(35))).ToArray();
            keys[^1] = Point(512);
            bones[b] = Bone(keys, keys.Select(_ => rng.NextSingle() - 0.25f).ToArray());
        }
        var deformer = new SkinDeformer(points, bones);
        deformer.Apply(source, palette, output);
        // Independent direct scan, including repeated bone IDs, missing points and UV seams.
        for (int v = 0; v < points.Length; v++)
        {
            var rest = source[v];
            var position = rest.Position;
            var normal = rest.Normal;
            float total = 0;
            for (int pass = 0; pass < 2; pass++)
            for (int b = 0; b < bones.Length; b++)
            for (int i = 0; i < bones[b].Weights.Length; i++)
            {
                float weight = bones[b].Weights[i];
                if (bones[b].ControlPoints[i] != points[v] || weight <= 0) continue;
                if (pass == 0) { total += weight; continue; }
                position += weight / total * (Vector3.Transform(rest.Position, palette[b]) - rest.Position);
                normal += weight / total * (Vector3.TransformNormal(rest.Normal, normals[b]) - rest.Normal);
            }
            Check(output[v] == new Vertex(position, Vector3.Normalize(normal), rest.UV));
        }
    }

    private static void Measure(bool sparse)
    {
        const int count = 65536;
        uint Point(int i) => sparse ? uint.MaxValue - (uint)i * 32771 : (uint)i;
        uint[] ids = Enumerable.Range(0, count).Select(Point).ToArray();
        var vertices = new uint[2 * count];
        ids.CopyTo(vertices, 0);
        ids.CopyTo(vertices, count);
        var bones = Enumerable.Range(1, 4).Select(i => Bone(ids, Enumerable.Repeat((float)i, count).ToArray())).ToArray();
        var palette = Enumerable.Range(1, 4).Select(i => Matrix4x4.CreateTranslation(i, 0, 0)).ToArray();
        var source = new Vertex[vertices.Length];
        var output = new Vertex[vertices.Length];
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        var skin = new SkinDeformer(vertices, bones);
        var elapsed = Stopwatch.GetElapsedTime(start);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        skin.Apply(source, palette, output);
        foreach (var v in output) Check(MathF.Abs(v.Position.X - 3) < 1e-6f);
        Console.WriteLine($"[Skin] sparse={sparse}, {vertices.Length} split vertices, {bones.Length * vertices.Length} weights, {elapsed.TotalMilliseconds:F2} ms to bind, {allocated} B allocated");
    }
}
