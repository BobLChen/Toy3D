using System.Diagnostics;
using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core.Geometry;
using Toy3D.Rendering;
using Toy3D.Scenes;
using static Tests;

internal static class PickingCases
{
    internal static void Run()
    {
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var world = new SceneWorld();
        var camera = world.Add<Camera>(world.Create("Camera"));
        camera.Node.Transform.Position = new(0, 0, 4);
        camera.Orthographic = true;
        camera.Height = 2;
        world.Settings.MainCamera = camera;

        var node = world.CreateMesh(Primitive.Cube, world.CreateMaterial("Surface"));
        var filter = node.Get<MeshFilter>()!;
        foreach (bool shuffle in new[] { false, true })
        {
            var mesh = Grid(256, shuffle);
            filter.Deformed = mesh;
            frame.Build(world, 1);
            Check(frame.Triangles == 131072 && frame.PickIndexBytes == 0);
            var rng = new Random(453);
            var probes = Enumerable.Range(0, 128).Select(_ => new Vector2(rng.NextSingle(), rng.NextSingle())).ToArray();
            long first = Stopwatch.GetTimestamp();
            Check(frame.Pick(probes[0]) == node.Id);
            double cold = Stopwatch.GetElapsedTime(first).TotalMilliseconds;
            Check(frame.PickIndexBytes == 0);
            for (int i = 0; i < 8; i++) Check(frame.Pick(probes[i]) == node.Id);
            Check(frame.PickIndexBytes == MeshPickIndex.BytesFor(frame.Triangles));
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            int hits = 0;
            foreach (var p in probes)
                if (frame.Pick(p) == node.Id) hits++;
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Check(hits == probes.Length && bytes == 0);
            MeasureDirect(mesh, shuffle, Matrix4x4.Identity);
            MeasureDirect(mesh, shuffle, Matrix4x4.CreateScale(-1.5f, .75f, 3) *
                Matrix4x4.CreateFromYawPitchRoll(.4f, -.2f, .12f) * Matrix4x4.CreateTranslation(22, 3, 1));
            Console.WriteLine($"[picking] {frame.Triangles} triangles, shuffled {shuffle}, first {cold:F3} ms, {hits} picks {ms:F3} ms, {bytes} B, index {frame.PickIndexBytes} B");
        }

        var model = Grid(48, false);
        int half = model.Indices.Length / 2;
        filter.Deformed = new(model.Vertices, model.Indices, [new(0, half, Vector4.One), new(half, half, Vector4.One)]);
        var shared = world.CreateMesh(Primitive.Cube, world.CreateMaterial("Second"));
        shared.Get<MeshFilter>()!.Deformed = filter.Deformed;
        shared.Transform.Position = new(0, 0, -1);
        long partBytes = MeshPickIndex.BytesFor(half / 3);
        frame.PickIndexBudget = partBytes;
        Reject<ArgumentOutOfRangeException>(() => frame.PickIndexBudget = -1);
        frame.Build(world, 1);
        Check(frame.PickIndexBytes == 0);
        Vector2 bottom = new(.45f, .8f), top = new(.55f, .2f);
        for (int i = 0; i < 4; i++) Check(frame.Pick(bottom) == node.Id && frame.Pick(top) == node.Id);
        Check(frame.PickIndexBytes == partBytes);
        frame.PickIndexBudget *= 2;
        Check(frame.Pick(top) == node.Id && frame.Pick(bottom) == node.Id);
        Check(frame.PickIndexBytes == partBytes * 2);
        shared.Transform.Position = new(0, 0, 1);
        shared.Transform.Scale = new(-1, 1.5f, .5f);
        shared.Get<MeshRenderer>()!.Material!.Transparent = true;
        frame.Build(world, 1);
        Check(frame.Pick(top) == shared.Id && frame.Pick(bottom) == shared.Id);
        Check(frame.PickIndexBytes == partBytes * 2);
        shared.Active = false;
        filter.Submesh = 1;
        frame.Build(world, 1);
        Check(frame.PickIndexBytes == partBytes && frame.Pick(bottom) == null && frame.Pick(top) == node.Id);
        frame.PickIndexBudget = 0;
        for (int i = 0; i < 3; i++) Check(frame.Pick(top) == node.Id);
        Check(frame.PickIndexBytes == 0);
        frame.PickIndexBudget = partBytes;
        for (int i = 0; i < 3; i++) Check(frame.Pick(top) == node.Id);
        Check(frame.PickIndexBytes == partBytes);
        node.Active = false;
        frame.Build(world, 1);
        Check(frame.Pick(top) == null && frame.PickIndexBytes == 0);
        Compare();
        LongTriangles();
    }

    private static void MeasureDirect(MeshData mesh, bool shuffled, Matrix4x4 model)
    {
        var rays = new Ray3[16];
        var normal = Vector3.TransformNormal(-Vector3.UnitZ, model);
        for (int i = 0; i < rays.Length; i++)
        {
            var position = new Vector3((i % 4 - 1.5f) * .47f, (i / 4 - 1.5f) * .47f, 2);
            rays[i] = new(Vector3.Transform(position, model), normal);
        }
        int hits = 0;
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        foreach (var ray in rays)
            if (MeshPickIndex.Scan(mesh, 0, model, ray, 20) < 20) hits++;
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds / rays.Length;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(hits == rays.Length && bytes == 0);
        Console.WriteLine($"[Direct pick] shuffled {shuffled}, identity {model.IsIdentity}, {ms:F3} ms/ray, {bytes} B");
    }

    private static void LongTriangles()
    {
        // Every triangle spans the longest box axis, but their centers spread across X.
        const int count = 32768;
        var vertices = new Vertex[count * 3];
        for (int i = 0; i < count; i++)
        {
            vertices[3 * i] = new(new(i, 0, 0), Vector3.UnitZ, default);
            vertices[3 * i + 1] = new(new(i + .75f, 0, 0), Vector3.UnitZ, default);
            vertices[3 * i + 2] = new(new(i, count * 2, 0), Vector3.UnitZ, default);
        }
        var mesh = new MeshData(vertices, Enumerable.Range(0, vertices.Length).Select(x => (uint)x).ToArray());
        var index = new MeshPickIndex(mesh, 0);
        var rays = new Ray3[128];
        for (int i = 0; i < rays.Length; i++)
        {
            float x = (i * 7919 % count) + (i % 2 == 0 ? .25f : .875f);
            rays[i] = new(new(x, 1, 3), -Vector3.UnitZ);
        }
        foreach (var ray in rays)
            Check(index.Intersect(mesh, Matrix4x4.Identity, ray, 5) == MeshPickIndex.Scan(mesh, 0, Matrix4x4.Identity, ray, 5));
        int hits = 0;
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        foreach (var ray in rays)
            if (index.Intersect(mesh, Matrix4x4.Identity, ray, 5) == 3) hits++;
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(hits == rays.Length / 2 && bytes == 0 && index.NodeCount > 1);
        Console.WriteLine($"[Long triangles] {count} triangles, {rays.Length} picks {ms:F3} ms, {bytes} B");
    }

    private static void Compare()
    {
        var mesh = Grid(34, true);
        var flat = new MeshData(mesh.Vertices, Enumerable.Repeat(new uint[] { 0, 1, 35 }, 300).SelectMany(x => x).ToArray());
        var index = new MeshPickIndex(mesh, 0);
        var rng = new Random(175);
        float Sample() => (rng.NextSingle() - .5f) * 2;
        foreach (var model in new[]
        {
            Matrix4x4.Identity,
            Matrix4x4.CreateScale(-3, .6f, 2) * Matrix4x4.CreateFromYawPitchRoll(.4f, -.6f, .9f),
            Matrix4x4.Identity with { M21 = .5f, M32 = .7f, M43 = 2 },
            Matrix4x4.CreateScale(.2f, 2, 0),
            Matrix4x4.CreateScale(12, 33, 10) * Matrix4x4.CreateTranslation(123456, 87654, -34921),
        })
        {
            for (int i = 0; i < 520; i++)
            {
                var target = Vector3.Transform(new Vector3(Sample() * 1.5f, Sample() * 1.5f, 0), model);
                var ray = new Ray3(target + new Vector3(Sample(), Sample(), 5), -Vector3.UnitZ);
                if (i % 3 == 0) ray = new(target + Vector3.UnitZ * 3, new(Sample(), Sample(), -1));
                if (i < 16) ray = new(mesh.Vertices[i].Position + Vector3.UnitZ, -Vector3.UnitZ);
                float limit = i % 5 == 0 ? MathF.Abs(Sample()) * 6 : float.PositiveInfinity;
                float reference = limit;
                Vector3 Point(int j) => Vector3.Transform(mesh.Vertices[mesh.Indices[j]].Position, model);
                for (int j = 0; j < mesh.Indices.Length; j += 3)
                    if (ray.Intersect(Point(j), Point(j + 1), Point(j + 2), out float d) && d < reference) reference = d;
                Check(MeshPickIndex.Scan(mesh, 0, model, ray, limit) == reference);
                Check(index.Intersect(mesh, model, ray, limit) == reference);
            }
        }
        var repeated = new MeshPickIndex(flat, 0);
        var axis = new Ray3(new(-.99f, -.99f, 2), -Vector3.UnitZ);
        for (int i = 0; i < 4; i++)
            Check(repeated.Intersect(flat, Matrix4x4.Identity, axis, 5) == MeshPickIndex.Scan(flat, 0, Matrix4x4.Identity, axis, 5));
        Check(repeated.NodeCount == 1);
    }

    private static MeshData Grid(int side, bool shuffle)
    {
        int stride = side + 1;
        var vertices = new Vertex[stride * stride];
        for (int i = 0; i < vertices.Length; i++)
        {
            float x = (i % stride) * 2f / side - 1, y = (i / stride) * 2f / side - 1;
            vertices[i] = new(new(x, y, .2f * MathF.Sin(8 * x) * MathF.Cos(3 * y)), Vector3.UnitZ, default);
        }
        int[] order = Enumerable.Range(0, side * side * 2).ToArray();
        if (shuffle) new Random(342).Shuffle(order);
        uint[] indices = new uint[order.Length * 3];
        for (int i = 0; i < order.Length; i++)
        {
            int quad = order[i] / 2;
            uint a = (uint)(quad + quad / side), b = a + 1, c = a + (uint)stride, d = c + 1;
            (indices[i * 3], indices[i * 3 + 1], indices[i * 3 + 2]) = order[i] % 2 == 0 ? (a, b, c) : (b, d, c);
        }
        return new(vertices, indices);
    }
}
