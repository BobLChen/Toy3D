using System.Diagnostics;
using System.Numerics;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class FabricTearCases
{
    public static void Run()
    {
        const double dt = 1.0 / 60;
        using var scene = new SceneWorld();
        var floor = scene.Add<Collider>(scene.Create("Floor"));
        floor.Node.Transform.Position = new(0, -0.5f, 0);
        floor.Size = new(20, 1, 20);
        var node = scene.CreateMesh(Primitive.Quad);
        node.Transform.Position = new(0, 3, 0);
        node.Transform.Scale = new(4, 2, 1);
        var cloth = scene.Add<Cloth>(node);
        var filter = node.Get<MeshFilter>()!;
        cloth.Columns = 8;
        cloth.Rows = 6;
        cloth.Wind = default;
        cloth.Gust = 0;
        cloth.SelfDistance = 0.02f;
        cloth.GravityScale = 0;
        cloth.TearStrain = 0.4f;
        cloth.TearsPerStep = 3;
        using var copy = SceneWorld.Deserialize(scene.Serialize());
        Check(copy.Find<Cloth>(cloth.Id) is { TearStrain: 0.4f, TearsPerStep: 3 });
        Reject<InvalidOperationException>(() => cloth.Cut(0, 3, 8, 3));
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(scene));
        engine.Start();
        for (int i = 0; i < 10; i++) engine.Tick(dt);
        Check(cloth.TornEdges == 0 && cloth.Positions.Length == 63);
        Reject<ArgumentException>(() => cloth.Cut(0, 0, 8, 6));
        Reject<ArgumentException>(() => cloth.Cut(1, 1, 1, 1));
        Reject<ArgumentException>(() => cloth.Cut(0, 6, 8, 6));
        Reject<ArgumentOutOfRangeException>(() => cloth.Cut(-1, 5, 8, 5));
        Reject<ArgumentOutOfRangeException>(() => cloth.Cut(0, 5, 9, 5));
        cloth.SetParticlePosition(60, cloth.Positions[60] + new Vector3(0, -1, 0));
        engine.Tick(dt);
        Check(cloth.TornEdges is > 0 and <= 3 && cloth.Positions.Length > 63);
        cloth.Reset();
        Check(cloth.TornEdges == 0 && cloth.Positions.Length == 63);
        cloth.TearStrain = 0;
        cloth.GravityScale = 1;
        var original = filter.Deformed!;
        var uv = original.Indices.Select(index => original.Vertices[index].UV).ToArray();
        var pins = cloth.Positions[..9].ToArray();
        Check(cloth.Cut(0, 3, 8, 3) == 8 && cloth.TornEdges == 8);
        Check(cloth.Cut(8, 3, 0, 3) == 0 && cloth.Cut(2, 3, 7, 3) == 0);
        Check(cloth.Positions.Length == 72 && filter.Deformed!.Vertices.Length == 72);
        Check(original.Indices.All(i => i < 63), "Previously uploaded geometry is still valid");
        var cut = filter.Deformed!;
        var upper = cut.Indices.Take(3 * 8 * 6).Distinct().ToHashSet();
        var lower = cut.Indices.Skip(3 * 8 * 6).Distinct().ToHashSet();
        Check(upper.Count == 36 && lower.Count == 36 && !upper.Overlaps(lower));
        for (int i = 0; i < 90; i++)
        {
            engine.Tick(dt);
            Check(cloth.Positions[..9].SequenceEqual(pins));
            Check(cloth.Positions.ToArray().All(p => float.IsFinite(p.LengthSquared()) && p.Y >= 0.015f));
        }
        Check(upper.Min(i => cloth.Positions[(int)i].Y) > 2.7f);
        Check(lower.Max(i => cloth.Positions[(int)i].Y) < 1.3f);
        Validate();

        cloth.Reset();
        cloth.GravityScale = 0;
        cloth.SelfDistance = 0;
        Check(cloth.Cut(4, 6, 4, 2) == 4 && cloth.Positions.Length == 67);
        Check(cloth.Cut(4, 0, 4, 2) == 2 && cloth.Positions.Length == 70);
        Check(cloth.Cut(0, 3, 8, 3) == 8 && cloth.Positions.Length == 80);
        var random = new Random(851);
        var seams = new List<(int x, int y, int x1, int y1)>();
        for (int y = 0; y < 6; y++)
        for (int x = 0; x < 8; x++)
        {
            if (x > 0) seams.Add((x, y, x, y + 1));
            if (y > 0) seams.Add((x, y, x + 1, y));
        }
        foreach (var s in seams.OrderBy(_ => random.Next()))
        {
            int old = cloth.Positions.Length;
            cloth.Cut(s.x, s.y, s.x1, s.y1);
            Check(cloth.Positions.Length >= old && cloth.Positions.Length <= old + 2);
            engine.Tick(dt);
            Validate();
        }
        Check(cloth.TornEdges == seams.Count && cloth.Positions.Length == 4 * 8 * 6);
        for (int i = 0; i < 48; ++i) Check(filter.Deformed!.Indices.AsSpan(i * 6, 6).ToArray().Distinct().Count() == 4);
        Check(filter.Deformed!.Indices.Distinct().Count() == 4 * 8 * 6);
        cloth.Columns = cloth.Rows = 48;
        cloth.CollisionLayers = 0;
        cloth.TearStrain = 0.5f;
        cloth.Reset();
        long start = Stopwatch.GetTimestamp(), bytes = GC.GetAllocatedBytesForCurrentThread();
        int torn = cloth.Cut(24, 0, 24, 48);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Console.WriteLine($"[Tear] {torn} edges split, {cloth.Positions.Length} vertices, {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2} ms, {bytes / 1024.0:F1} KB allocated");
        Check(torn == 48 && cloth.Positions.Length == 2450);
        var time = new FrameTime(0, dt, 0, 0, dt);
        for (int i = 0; i < 8; ++i) cloth.FixedUpdate(time);
        start = Stopwatch.GetTimestamp();
        bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 64; ++i) cloth.FixedUpdate(time);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Console.WriteLine($"[Tear] 48x48 split grid, {Stopwatch.GetElapsedTime(start).TotalMilliseconds / 64:F3} ms/step, {bytes} B allocated");
        Check(bytes == 0 && cloth.TornEdges == 48);
        cloth.TearsPerStep = 33;
        Reject<InvalidDataException>(cloth.Reset);
        cloth.TearsPerStep = 1;
        cloth.TearStrain = float.NaN;
        Reject<InvalidDataException>(cloth.Reset);
        cloth.TearStrain = 0;
        engine.Dispose();
        Check(cloth.Positions.IsEmpty && cloth.TornEdges == 0 && filter.Deformed == null);

        void Validate()
        {
            var mesh = filter.Deformed!;
            Check(mesh.Vertices.Length == cloth.Positions.Length && mesh.Indices.Length == 8 * 6 * 6);
            for (int i = 0; i < mesh.Indices.Length; ++i)
            {
                var vertex = mesh.Vertices[mesh.Indices[i]];
                Check(vertex.UV == uv[i] && Math.Abs(vertex.Normal.LengthSquared() - 1) < 1e-4f);
            }
        }
    }
}
