using System.Diagnostics;
using System.Numerics;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class StaticColliderCases
{
    private const double Step = 1.0 / 60;

    internal static void Run()
    {
        Changes();
        Restart();
        ValidateEdits();
        Bench();
    }

    private static void Bench()
    {
        const int count = 4096, steps = 128;
        using var world = new SceneWorld();
        var parent = world.Create("Block");
        var unrelated = world.Create("Camera");
        var blocks = new Collider[count];
        for (int i = 0; i < count; i++)
        {
            var node = world.Create("Wall", i % 2 == 0 ? parent : null);
            node.Transform.Position = new((i & 63) * 4, 0, i / 64 * 4);
            blocks[i] = world.Add<Collider>(node);
        }
        using var engine = new EngineHost(Step);
        engine.Add(new SceneSimulation(world));
        engine.Start();
        for (int i = 0; i < 8; i++) engine.Tick(Step);
        Check(world.Physics.ActorCount == count);
        Measure("idle", _ => { });
        Measure("unrelated", i =>
        {
            unrelated.Transform.Position = new(i, 1, 3);
            _ = unrelated.World;
        });
        Measure("one moving", i => blocks[0].Node.Transform.Position = new(0, (i & 1) * 0.25f, 0));
        Measure("half moving", i => parent.Transform.Position = new(0, (i & 1) * 0.25f, 0));

        void Measure(string label, Action<int> animate)
        {
            long tick = world.Physics.Steps;
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < steps; i++)
            {
                animate(i);
                engine.Tick(Step);
            }
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"[Static PhysX] {label}, {count} colliders, {steps} steps, {ms:F2} ms, {bytes} B");
            Check(world.Physics.ActorCount == count && world.Physics.Steps == tick + steps && bytes == 0);
        }
    }

    private static void Restart()
    {
        using var world = new SceneWorld();
        var actor = world.Add<Collider>(world.Create("Restart"));
        for (int i = 0; i < 4; i++)
        {
            using var engine = new EngineHost(Step);
            engine.Add(new SceneSimulation(world));
            engine.Start();
            engine.Tick(Step);
            Check(world.Physics.ActorCount == 1);
            Check(world.Physics.Raycast(new(0, 0, 10), -Vector3.UnitZ, 20, out var hit) && hit.Collider == actor);
        }
        Check(!world.Physics.Loaded);
        using var last = new EngineHost(Step);
        last.Add(new SceneSimulation(world));
        last.Start();
        actor.Node.Transform.Rotation = default;
        Reject<ArgumentException>(() => last.Tick(Step));
        Check(!world.Physics.Loaded);
    }

    private static void ValidateEdits()
    {
        Action<Collider>[] invalid =
        [
            c => c.Layer = 32, c => c.Size = default, c => c.Shape = (ColliderShape)100,
            c => c.Center = new(float.NaN), c => c.Radius = 0, c => c.Height = 0,
            c => c.StaticFriction = float.PositiveInfinity, c => c.DynamicFriction = -1,
            c => c.Restitution = 2,
        ];
        foreach (var edit in invalid)
        {
            using var world = new SceneWorld();
            var actor = world.Add<Collider>(world.Create("Invalid edit"));
            using var engine = new EngineHost(Step);
            engine.Add(new SceneSimulation(world));
            engine.Start();
            engine.Tick(Step);
            edit(actor);
            Reject<InvalidDataException>(() => engine.Tick(Step));
            Check(!world.Physics.Loaded);
        }
    }

    private static void Changes()
    {
        using var world = new SceneWorld();
        var parent = world.Create("Parent");
        var node = world.Create("Target", parent);
        var collider = world.Add<Collider>(node);
        using var engine = new EngineHost(Step);
        engine.Add(new SceneSimulation(world));
        engine.Start();
        var physics = world.Physics;
        void Hit(float x, float distance, int mask = -1)
        {
            engine.Tick(Step);
            Check(physics.Raycast(new(x, 0, 10), -Vector3.UnitZ, 20, out var hit, mask));
            Check(hit.Collider == collider && Math.Abs(hit.Distance - distance) < 0.001f);
        }
        void Miss(float x, int mask = -1)
        {
            engine.Tick(Step);
            Check(!physics.Raycast(new(x, 0, 10), -Vector3.UnitZ, 20, out _, mask));
        }

        Hit(0, 9.5f);
        parent.Transform.Position = new(2, 0, 0);
        Hit(2, 9.5f);
        Miss(0);
        parent.Transform.Scale = new(2);
        Hit(2, 9);
        collider.Center = new(0, 0, 1);
        Hit(2, 7);
        collider.Size = new(1, 1, 2);
        Hit(2, 6);
        collider.Layer = 12;
        Miss(2, 1);
        Hit(2, 6, 1 << 12);
        collider.IsTrigger = true;
        Hit(2, 6);
        Check(!physics.RaycastAny(new(2, 0, 10), -Vector3.UnitZ, 20, triggers: false));
        collider.IsTrigger = false;
        collider.Shape = ColliderShape.Sphere;
        collider.Radius = 1.5f;
        Hit(2, 5);
        collider.Radius = .25f;
        Hit(2, 7.5f);
        parent.Active = false;
        Miss(2);
        Check(physics.ActorCount == 0);
        parent.Active = true;
        Hit(2, 7.5f);
        collider.Enabled = false;
        Miss(2);
        collider.Enabled = true;
        world.Reparent(node, null, false);
        Hit(0, 8.75f);
        node.Transform.Position = new(0, 0, 2);
        Hit(0, 6.75f);
        collider.Shape = ColliderShape.Capsule;
        collider.Height = 4;
        Hit(0, 6.75f);
        var body = world.Add<RigidBody>(node);
        body.UseGravity = false;
        body.LinearVelocity = new(0, 0, 6);
        Hit(0, 6.65f);
        body.Enabled = false;
        Hit(0, 6.65f);
        world.Remove(body);
        Hit(0, 6.65f);
        world.Remove(collider);
        Miss(0);
        Check(physics.ActorCount == 0);
    }
}
