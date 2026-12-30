using System.Diagnostics;
using System.Numerics;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class ClothMeshCases
{
    public static void Run()
    {
        using var temp = new TestDirectory();
        var builder = new ProjectBuilder(new ProjectPaths("Examples/Physics"));
        string game = Path.Combine(temp.Root, "Game");
        builder.Cook(game);
        using var assets = new AssetManager(new ProjectPaths(game), 0);
        using var input = assets.Acquire(assets.Catalog["Pennant.toy3d"].Id);
        using var scene = SceneWorld.Deserialize(input.Value);
        input.Dispose();
        var cloth = scene.Nodes.Select(n => n.Get<Cloth>()).Single(c => c != null)!;
        var filter = cloth.Node.Get<MeshFilter>()!;
        var copy = scene.Serialize();
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(scene, assets));
        engine.Start();
        Check(cloth.Imported && cloth.WeldSeams && cloth.Positions.Length == 1485 && assets.ResidentCount == 1);
        using var lease = assets.AcquireMesh(filter.Mesh);
        var source = lease.Value;
        var vertices = source.Vertices.ToArray();
        var topology = source.Indices.ToArray();
        var initial = cloth.Positions.ToArray();
        Check(source.Parts.Length == 5 && vertices.Length > initial.Length && topology.Length == 8448);
        var anchors = Enumerable.Range(0, initial.Length).Where(i => initial[i].Y > 3.94f && Math.Abs(initial[i].X) > 1.27f).ToArray();
        Check(anchors.Length == 2);
        foreach (int i in anchors) Reject<InvalidOperationException>(() => cloth.SetParticlePosition(i, initial[i]));
        Verify(true);
        Reject<InvalidOperationException>(() => cloth.Cut(2, 0, 2, 6));
        Reject<ArgumentException>(() => cloth.CutSurface(default, 0));
        Reject<ArgumentException>(() => cloth.CutSurface(Vector3.UnitX, float.NaN));
        Check(cloth.CutSurface(Vector3.UnitX, 4) == 0);
        cloth.Node.Transform.Position += new Vector3(0.1f, 0, 0);
        for (int i = 0; i < 45; i++) engine.Tick(1.0 / 60);
        foreach (int i in anchors) Check(cloth.Positions[i] == initial[i] + new Vector3(0.1f, 0, 0));
        Verify(false);
        int torn = cloth.CutSurface(Vector3.UnitX, 0);
        Check(torn > 20 && cloth.Positions.Length > initial.Length);
        Check(cloth.CutSurface(Vector3.UnitX, 0) == 0);
        int split = cloth.Positions.Length;
        Check(cloth.CutSurface(Vector3.UnitY, 0) > 20 && cloth.Positions.Length > split);
        for (int i = 0; i < 36; i++) engine.Tick(1.0 / 60);
        Verify(false);
        Check(cloth.Positions.ToArray().All(p => float.IsFinite(p.LengthSquared()) && p.Y >= -0.05f));
        cloth.Node.Transform.Position -= new Vector3(0.1f, 0, 0);
        cloth.Reset();
        Check(cloth.Positions.SequenceEqual(initial) && cloth.TornEdges == 0);
        cloth.WeldSeams = false;
        cloth.Reset();
        Check(cloth.Positions.Length >= vertices.Length);
        cloth.WeldSeams = true;
        cloth.Pins = ClothPins.Top;
        cloth.PinBand = 0.05f;
        cloth.Reset();
        for (int i = 0; i < 20; i++) engine.Tick(1.0 / 60);
        int pinned = 0;
        for (int i = 0; i < initial.Length; i++)
        {
            if (initial[i].Y < 3.8) continue;
            Check(cloth.Positions[i] == initial[i]);
            pinned++;
        }
        Check(pinned > 32);
        cloth.PinBand = 1.1f;
        Reject<InvalidDataException>(cloth.Reset);
        cloth.PinBand = 0.01f;
        cloth.Pins = ClothPins.Corners;
        cloth.CollisionLayers = 0;
        cloth.TearStrain = 0.8f;
        cloth.TearsPerStep = 2;
        cloth.Reset();
        cloth.SetParticlePosition(250, initial[250] + 2 * Vector3.UnitZ);
        engine.Tick(1.0 / 60);
        Check(cloth.TornEdges is > 0 and <= 2);
        cloth.TearStrain = 0;
        cloth.TearsPerStep = 4;
        cloth.Reset();
        Check(cloth.Positions.Length == initial.Length);
        var step = new FrameTime(0, 1.0 / 60, 0, 0, 1.0 / 60);
        for (int i = 0; i < 16; i++) cloth.FixedUpdate(step);
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 64; i++) cloth.FixedUpdate(step);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Pennant] {vertices.Length} source vertices, {initial.Length} particles, {torn} cut edges · " +
            $"{Stopwatch.GetElapsedTime(start).TotalMilliseconds / 64:F3} ms/step with self contacts, {bytes} B allocated");
        Check(bytes == 0 && source.Vertices.SequenceEqual(vertices) && source.Indices.SequenceEqual(topology));
        cloth.CollisionLayers = -1;
        lease.Dispose();
        filter.Submesh = 5;
        Reject<InvalidDataException>(cloth.Reset);
        Check(assets.ResidentCount == 0 && filter.Deformed == null && cloth.Positions.IsEmpty);
        filter.Submesh = -1;
        cloth.Reset();
        Check(assets.ResidentCount == 1 && cloth.Imported && cloth.Positions.Length == initial.Length);
        engine.Dispose();
        Check(!cloth.Imported && cloth.Positions.IsEmpty && filter.Deformed == null && assets.ResidentCount == 0);
        Check(copy.SequenceEqual(scene.Serialize()));

        void Verify(bool rest)
        {
            var mesh = filter.Deformed!;
            Check(!ReferenceEquals(mesh, source) && mesh.Parts.SequenceEqual(source.Parts));
            Check(mesh.Indices.Length == topology.Length);
            for (int k = 0; k < topology.Length; k++)
            {
                var original = vertices[topology[k]];
                var current = mesh.Vertices[mesh.Indices[k]];
                Check(original.UV == current.UV && Math.Abs(current.Normal.LengthSquared() - 1) < 1e-4f);
                if (rest) Check(Vector3.DistanceSquared(original.Position, current.Position) < 1e-10f);
            }
        }
    }
}
