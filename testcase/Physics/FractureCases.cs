using System.Numerics;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class FractureCases
{
    private const double Step = 1.0 / 60;

    public static void Run()
    {
        using var scene = new SceneWorld();
        scene.Settings.Gravity = default;
        var material = scene.CreateMaterial("Limestone");
        var block = scene.CreateMesh(Primitive.Cube, material);
        block.Transform.Position = new(2, 4, -6);
        block.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(0.75f, -0.3f, 0.16f);
        block.Transform.Scale = new(2, 3, 0.7f);
        scene.Add<Collider>(block).Layer = 5;
        var tree = scene.Add<Breakable>(block);
        tree.FractureLevels = 3;
        tree.Columns = tree.Rows = 2;
        tree.Threshold = 32;
        tree.ChildThresholdScale = 0.25f;
        tree.StaticMass = 16;
        tree.SeparationSpeed = 0;
        tree.ImpactLayers = 1;
        tree.DebrisSeconds = 0;
        using var host = new EngineHost();
        host.Add(new SceneSimulation(scene));
        host.Start();
        tree.Fracture(new(16, 0, 0));
        host.Tick(Step);
        Check(scene.Physics.ActorCount == 4);
        var first = Children(tree);
        Check(first.Length == 4 && first.All(f => f.FractureLevels == 2 && f.Threshold == 8));
        first[0].Fracture();
        host.Tick(Step);
        var second = Children(first[0]);
        Check(second.Length == 4 && second.All(f => f.FractureLevels == 1 && f.Threshold == 2));
        Check(first[0].Debris!.Parent == tree.Debris && scene.Physics.ActorCount == 7);
        second[2].Fracture();
        host.Tick(Step);
        Check(scene.Physics.ActorCount == 10 && second[2].Debris?.Parent == first[0].Debris);
        CheckMass(scene, 10);

        using (var copy = SceneWorld.Deserialize(scene.Serialize()))
        using (var engine = new EngineHost())
        {
            engine.Add(new SceneSimulation(copy));
            engine.Start();
            var root = copy.Find<Breakable>(tree.Id)!;
            var branch = copy.Find<Breakable>(first[0].Id)!;
            var leaf = copy.Find<Breakable>(second[2].Id)!;
            Check(branch.Debris!.Parent == root.Debris && leaf.Debris!.Parent == branch.Debris);
            CheckMass(copy, 10);
            branch.Repair();
            engine.Tick(Step);
            Check(!leaf.IsAlive && branch.Debris == null && root.Broken && copy.Physics.ActorCount == 4);
            CheckMass(copy, 4);
            root.Repair();
            engine.Tick(Step);
            Check(copy.Nodes.Count == 1 && copy.Physics.ActorCount == 1 && !branch.IsAlive);
        }

        foreach (var piece in first) piece.Fracture();
        host.Tick(Step);
        foreach (var piece in first.SelectMany(Children)) piece.Fracture();
        host.Tick(Step);
        Check(scene.Physics.ActorCount == 64);
        CheckMass(scene, 64);
        foreach (var piece in scene.Nodes.Where(n => n.Get<Collider>() is { Enabled: true }))
        {
            Check(piece.Get<Breakable>() == null && piece.Get<MeshRenderer>()!.Material == material);
            Check(piece.Get<Collider>()!.Layer == 5 && piece.Get<RigidBody>()!.Mass == 0.25f);
            Check(Vector3.Distance(piece.Get<RigidBody>()!.LinearVelocity, Vector3.UnitX) < 0.001f);
        }
        tree.DebrisSeconds = 0.05f;
        host.Tick(Step * 5);
        Check(tree.Broken && tree.Debris == null && scene.Nodes.Count == 1 && scene.Physics.ActorCount == 0);
        tree.Repair();
        tree.FractureLevels = 4;
        tree.DebrisSeconds = 0;
        tree.Fracture();
        host.Tick(Step);
        Children(tree)[0].Fracture();
        host.Tick(Step);
        scene.Delete(block);
        host.Tick(Step * 2);
        Check(scene.Nodes.Count == 0 && scene.Physics.ActorCount == 0);

        foreach (var (depth, size, mass, factor) in new[]
        {
            (4, 3, 30f, 1f), (5, 2, 30f, 1f), (3, 2, 0.01f, 0.5f),
            (1, 2, 50f, -1f), (2, 2, 50f, float.NaN),
        })
        {
            using var bad = new SceneWorld();
            var node = bad.Create("Invalid");
            bad.Add<Collider>(node);
            var invalid = bad.Add<Breakable>(node);
            invalid.FractureLevels = depth;
            invalid.Columns = invalid.Rows = size;
            invalid.StaticMass = mass;
            invalid.ChildThresholdScale = factor;
            using var simulation = new EngineHost();
            simulation.Add(new SceneSimulation(bad));
            Reject<InvalidDataException>(simulation.Start);
            Check(bad.Nodes.Count == 1);
        }
        Drop();
    }

    private static Breakable[] Children(Breakable parent) =>
        parent.Node.Scene.Nodes.Where(n => n.Parent == parent.Debris).Select(n => n.Get<Breakable>()).OfType<Breakable>().ToArray();

    private static void CheckMass(SceneWorld world, int count)
    {
        var active = world.Nodes.Where(n => n.Get<Collider>() is { Enabled: true }).ToArray();
        Check(active.Length == count && Math.Abs(active.Sum(n => n.Get<RigidBody>()!.Mass) - 16) < 0.0001);
    }

    private static void Drop()
    {
        using var scene = new SceneWorld();
        var floor = scene.Create("Floor");
        floor.Transform.Position = new(0, -0.5f, 0);
        scene.Add<Collider>(floor).Size = new(100, 1, 100);
        var block = scene.Create("Block");
        block.Transform.Position = new(0, 2, 0);
        scene.Add<Collider>(block);
        var root = scene.Add<Breakable>(block);
        root.Columns = 2;
        root.Rows = 1;
        root.FractureLevels = 2;
        root.StaticMass = 2;
        root.Threshold = 3;
        using var host = new EngineHost();
        host.Add(new SceneSimulation(scene));
        host.Start();
        root.Fracture();
        for (int i = 0; i < 80; i++) host.Tick(Step);
        Check(Children(root) is [{ Broken: true }, { Broken: true }] && scene.Physics.ActorCount == 5);
    }
}
