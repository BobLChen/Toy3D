using System.Diagnostics;
using System.Numerics;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class SolidCases
{
    private const double Step = 1.0 / 60;
    private static readonly Vector4 Inside = new(1, 0.35f, 0.03f, 1);

    public static void Run()
    {
        Geometry();
        using var temp = new TestDirectory();
        string game = Path.Combine(temp.Root, "Game");
        new ProjectBuilder(new ProjectPaths("Examples/Physics")).Cook(game);
        using var assets = new AssetManager(new ProjectPaths(game), 0);
        using var file = assets.Acquire(assets.Catalog["Prism.toy3d"].Id);
        using var scene = SceneWorld.Deserialize(file.Value);
        file.Dispose();
        var target = scene.Nodes.Single(n => n.Get<Breakable>() != null);
        var prism = target.Get<Breakable>()!;
        var filter = target.Get<MeshFilter>()!;
        using var host = new EngineHost();
        host.Add(new SceneSimulation(scene, assets));
        host.Start();
        Check(scene.Physics.CollisionMeshCount == 1 && prism.Imported && assets.ResidentCount == 0);
        Check(prism.Precompute && prism.PreparedBytes > 0);
        var mesh = assets.AcquireMesh(filter.Mesh);
        var original = mesh.Value.Vertices.ToArray();
        Check(mesh.Value.Parts.Length == 5);
        for (int i = 0; i < 60 && !prism.Broken; i++) host.Tick(Step);
        Check(prism.Broken && Pieces(prism).Length == 18);
        CheckMass(scene, 18);
        host.Tick(Step);
        Check(scene.Physics.CollisionMeshCount == 18 && scene.Physics.ActorCount == 20);
        var first = Pieces(prism);
        foreach (var piece in first)
        {
            Check(piece.Get<Collider>() is { Shape: ColliderShape.ConvexHull, Layer: 1 });
            var geometry = piece.Get<MeshFilter>()!.Deformed!;
            Closed(geometry);
            Check(geometry.Parts.Any(part => part.Tint == prism.InteriorTint));
        }
        Check(original.SequenceEqual(mesh.Value.Vertices));
        mesh.Dispose();
        Check(assets.ResidentCount == 0);
        VerifySave(scene, assets, 18);
        for (int i = 0; i < 48; i++) host.Tick(Step);
        Check(first.Any(p => p.Transform.Position.Y < 0.6f));
        Check(scene.Physics.Raycast(new(0, 12, 0), -Vector3.UnitY, 30, out _, 1));
        prism.Repair();
        host.Tick(Step);
        Check(scene.Physics.CollisionMeshCount == 1 && !prism.Broken && first.All(p => !p.IsAlive));
        prism.Precompute = false;
        prism.ReleasePrepared();
        Check(prism.PreparedBytes == 0);
        prism.ImpactLayers = 0;
        prism.FractureLevels = 2;
        prism.MeshPieces = 4;
        target.Transform.Scale = new(1.1f, 0.9f, 1.4f);
        target.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(0.25f, 0.15f, -0.05f);
        Reject<ArgumentException>(() => prism.Slice(default, 0));
        Reject<InvalidDataException>(() => prism.Slice(Vector3.UnitX, 8));
        Check(!prism.Broken && target.Get<Collider>()!.Enabled && prism.Debris == null);
        var impulse = new Vector3(5, 6, 7);
        prism.Slice(2 * Vector3.UnitY, 0.23f, impulse);
        var cut = Pieces(prism);
        Check(cut.Length == 2 && cut[0].Get<RigidBody>()!.Mass != cut[1].Get<RigidBody>()!.Mass);
        Vector3 momentum = default;
        foreach (var piece in cut)
        {
            var body = piece.Get<RigidBody>()!;
            momentum += body.LinearVelocity * body.Mass;
        }
        Check(Vector3.Distance(momentum, impulse) < 1e-4f);
        host.Tick(Step);
        var branch = cut[0].Get<Breakable>()!;
        branch.Fracture();
        host.Tick(Step);
        Check(scene.Physics.CollisionMeshCount == 5);
        CheckMass(scene, 5);
        VerifySave(scene, assets, 5);
        branch.Repair();
        host.Tick(Step);
        Check(scene.Physics.CollisionMeshCount == 2);
        prism.Repair();
        host.Tick(Step);
        prism.FractureLevels = 1;
        prism.MeshPieces = 18;
        prism.Fracture();
        var replay = Pieces(prism).Select(p => p.Get<MeshFilter>()!.Deformed!).ToArray();
        prism.Repair();
        const int repeats = 12;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        long timer = Stopwatch.GetTimestamp();
        for (int i = 0; i < repeats; i++) { prism.Fracture(); prism.Repair(); }
        double ms = Stopwatch.GetElapsedTime(timer).TotalMilliseconds / repeats;
        long memory = (GC.GetAllocatedBytesForCurrentThread() - bytes) / repeats;
        Console.WriteLine($"[Prism] 18 fragments · {replay.Sum(m => m.Indices.Length / 3)} triangles · " +
            $"{ms:F3} ms per break/repair · {memory / 1024.0:F1} KB allocated · excludes PhysX cooking");
        Check(prism.PreparedBytes == 0);
        prism.PrepareFracture();
        Check(prism.PreparedBytes == replay.Sum(m => m.Vertices.Length * 32 + m.Indices.Length * 4));
        long before = GC.GetAllocatedBytesForCurrentThread();
        timer = Stopwatch.GetTimestamp();
        for (int i = 0; i < repeats; i++) { prism.Fracture(); prism.Repair(); }
        double warm = Stopwatch.GetElapsedTime(timer).TotalMilliseconds / repeats;
        long warmBytes = (GC.GetAllocatedBytesForCurrentThread() - before) / repeats;
        Console.WriteLine($"[Prism] Prepared · {warm:F3} ms per break/repair · {warmBytes / 1024.0:F1} KB allocated · " +
            $"{prism.PreparedBytes / 1024.0:F1} KB of vertex/index data · excludes PhysX cooking");
        Check(warmBytes < memory / 2);
        prism.Fracture();
        Check(replay.Zip(Pieces(prism)).All(p => p.First.Vertices.SequenceEqual(p.Second.Get<MeshFilter>()!.Deformed!.Vertices)));
        prism.Repair();
        for (int i = 0; i < 16; i++)
        {
            prism.FractureSeed = i;
            prism.MeshPieces = 2 + i * 2;
            prism.Fracture();
            CheckMass(scene, prism.MeshPieces);
            prism.Repair();
        }
        Check(prism.PreparedBytes == 0);
        prism.MeshPieces = 64;
        prism.Fracture();
        host.Tick(Step);
        Check(scene.Physics.CollisionMeshCount == 64);
        prism.DebrisSeconds = 0.02f;
        host.Tick(3 * Step);
        Check(prism.Broken && prism.Debris == null && scene.Physics.CollisionMeshCount == 0);
        prism.Repair();
        host.Tick(Step);
        Check(assets.ResidentCount == 0 && scene.Physics.CollisionMeshCount == 1);
    }

    private static void VerifySave(SceneWorld scene, AssetManager assets, int count)
    {
        var data = scene.Serialize();
        using var copy = SceneWorld.Deserialize(data);
        using var host = new EngineHost();
        host.Add(new SceneSimulation(copy, assets));
        host.Start();
        Check(copy.Physics.CollisionMeshCount == count);
        foreach (var node in scene.Nodes.Where(n => n.Get<MeshFilter>()?.Deformed != null))
        {
            var expected = node.Get<MeshFilter>()!.Deformed!;
            var loaded = copy.Find<GameObject>(node.Id)!;
            var actual = loaded.Get<MeshFilter>()!.Deformed!;
            Check(expected.Vertices.SequenceEqual(actual.Vertices) && expected.Indices.SequenceEqual(actual.Indices));
            Check(expected.Parts.SequenceEqual(actual.Parts));
            Check(loaded.Get<RigidBody>()!.LinearVelocity == node.Get<RigidBody>()!.LinearVelocity);
        }
        CheckMass(copy, count);
        host.Tick(Step);
        var root = copy.Nodes.Single(n => n.Name == "Azure prism").Get<Breakable>()!;
        root.Repair();
        host.Tick(Step);
        Check(copy.Physics.CollisionMeshCount == 1 && copy.Physics.ActorCount == 3);
    }

    private static GameObject[] Pieces(Breakable parent) =>
        parent.Node.Scene.Nodes.Where(n => n.Parent == parent.Debris).ToArray();

    private static void CheckMass(SceneWorld world, int count)
    {
        var active = world.Nodes.Where(n => n.Get<Collider>() is { Enabled: true, Layer: 1 }).ToArray();
        Check(active.Length == count && Math.Abs(active.Sum(n => n.Get<RigidBody>()!.Mass) - 24) < 0.0001);
    }

    private static void Closed(MeshData mesh)
    {
        var edges = new HashSet<(Vector3, Vector3)>();
        for (int i = 0; i < mesh.Indices.Length; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]].Position;
            var b = mesh.Vertices[mesh.Indices[i + 1]].Position;
            var c = mesh.Vertices[mesh.Indices[i + 2]].Position;
            Check(Vector3.Cross(b - a, c - a).LengthSquared() > 0);
            Check(edges.Add((a, b)) && edges.Add((b, c)) && edges.Add((c, a)));
        }
        Check(edges.All(pair => edges.Contains((pair.Item2, pair.Item1))));
    }

    private static void Geometry()
    {
        Vector3[] points = [new(-1,-1,-1),new(1,-1,-1),new(1,1,-1),new(-1,1,-1),
            new(-1,-1,1),new(1,-1,1),new(1,1,1),new(-1,1,1)];
        var vertices = points.Select(p => new Vertex(p, Vector3.Normalize(p), new(p.X, p.Y))).ToArray();
        uint[] triangles = [0,2,1,0,3,2,4,5,6,4,6,7,0,1,5,0,5,4,1,2,6,1,6,5,2,3,7,2,7,6,3,0,4,3,4,7];
        var cube = new MeshData(vertices, triangles);
        var (a, b) = MeshSlicer.Slice(cube, Vector3.UnitX, 0.5f, Inside);
        Closed(a.Mesh);
        Closed(b.Mesh);
        Check(Math.Abs(a.Volume - 2) < 1e-6 && Math.Abs(b.Volume - 6) < 1e-6);
        Check(a.Center == new Vector3(0.75f, 0, 0) && b.Center == new Vector3(-0.25f, 0, 0));
        Check(a.Mesh.Parts[^1].Tint == Inside && a.Mesh.Parts[0].Tint == Vector4.One);
        foreach (var piece in new[] { a, b })
        {
            var geometry = piece.Mesh;
            var cap = geometry.Parts[^1];
            for (int i = 0; i < geometry.Indices.Length; i++)
            {
                var v = geometry.Vertices[geometry.Indices[i]];
                var p = v.Position + piece.Center;
                if (i < cap.FirstIndex) Check(v.UV == new Vector2(p.X, p.Y));
                else Check(p.X == 0.5f && v.Normal == (piece == a ? -Vector3.UnitX : Vector3.UnitX));
            }
        }
        var reversed = new MeshData(vertices, triangles.Reverse().ToArray());
        foreach (var mesh in new[] { cube, reversed })
        foreach (var n in new[] { Vector3.One, Vector3.UnitY, new Vector3(-1,1,0), new Vector3(1,2,-1) })
        {
            var (p, q) = MeshSlicer.Slice(mesh, n, 0, Inside);
            Check(Math.Abs(p.Volume - 4) < 1e-5 && Math.Abs(q.Volume - 4) < 1e-5);
            Closed(p.Mesh);
            Closed(q.Mesh);
        }
        // A U-shaped extrusion needs concave caps. Cutting across the two arms produces disjoint loops.
        Vector2[] loop = [new(0,0), new(3,0), new(3,3), new(2,3), new(2,1), new(1,1), new(1,3), new(0,3)];
        uint[] lid = [0,1,4, 0,4,5, 1,2,3, 1,3,4, 0,5,6, 0,6,7];
        List<uint> faces = [.. lid.Reverse(), .. lid.Select(x => x + 8)];
        for (uint i = 0; i < 8; i++)
        {
            uint j = (i + 1) % 8;
            faces.AddRange([i, j, j + 8, i, j + 8, i + 8]);
        }
        var bracket = new MeshData(Enumerable.Range(0, 16).Select(i =>
            new Vertex(new(loop[i % 8], i / 8), Vector3.UnitZ, loop[i % 8])).ToArray(), faces.ToArray());
        var halves = MeshSlicer.Slice(bracket, Vector3.UnitZ, 0.25f, Inside);
        Check(Math.Abs(halves.Positive.Volume - 5.25) < 1e-6 && Math.Abs(halves.Negative.Volume - 1.75) < 1e-6);
        Closed(halves.Positive.Mesh);
        Closed(halves.Negative.Mesh);
        Reject<InvalidDataException>(() => MeshSlicer.Slice(bracket, Vector3.UnitY, 2, Inside));
        var separate = new MeshData([.. vertices, .. vertices.Select(v => v with { Position = v.Position + new Vector3(4, 0, 0) })],
            [.. triangles, .. triangles.Select(i => i + 8)]);
        Reject<InvalidDataException>(() => MeshSlicer.Slice(separate, Vector3.UnitX, 0, Inside));
        Reject<ArgumentException>(() => MeshSlicer.Slice(cube, default, 0, Inside));
        Reject<ArgumentException>(() => MeshSlicer.Slice(cube, Vector3.UnitX, float.NaN, Inside));
        Reject<InvalidDataException>(() => MeshSlicer.Slice(cube, Vector3.UnitZ, 1, Inside));
        Reject<InvalidDataException>(() => MeshSlicer.Slice(cube, Vector3.UnitZ, 0, new(float.PositiveInfinity)));
        Reject<InvalidDataException>(() => MeshSlicer.Slice(new(vertices, triangles[3..]), Vector3.UnitY, 0, Inside));
        Reject<InvalidDataException>(() => MeshSlicer.Slice(new(vertices, [.. triangles, 0, 2, 1]), Vector3.UnitX, 0, Inside));
    }
}
