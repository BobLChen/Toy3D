using System.Diagnostics;
using System.Numerics;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class DynamicColliderCases
{
    private const double Step = 1.0 / 60;

    internal static void Run()
    {
        const int count = 1024;
        foreach (int groups in new[] { 1, 16, count }) Simulate(count, groups);
    }

    private static void Simulate(int count, int groups)
    {
        using var scene = new SceneWorld();
        scene.Settings.Gravity = default;
        var parents = new GameObject[groups];
        for (int i = 0; i < groups; ++i)
        {
            var parent = parents[i] = scene.Create("Root");
            parent.Transform.Position = new(i % 7, -3, i % 13);
            parent.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(.4f + i * .01f, -.15f, -.32f);
            parent.Transform.Scale = new(1 + (i % 4) * .25f);
        }
        var children = new GameObject[count];
        var origins = new Vector3[count];
        for (int i = 0; i < count; ++i)
        {
            var node = children[i] = scene.Create("Child", parents[i % groups]);
            node.Transform.Position = new(i % 32, 0, i / 32);
            var body = AddBody(node);
            body.LinearVelocity = Vector3.UnitY;
            origins[i] = node.World.Translation;
        }
        // Register moving parents last. They must finish their updates before any child is read back.
        foreach (var parent in parents)
        {
            var body = AddBody(parent);
            body.LinearVelocity = 2 * Vector3.UnitX;
            body.AngularVelocity = Vector3.UnitZ;
        }

        using var engine = new EngineHost(Step);
        engine.Add(new SceneSimulation(scene));
        engine.Start();
        const int warmup = 16, steps = 64;
        for (int i = 0; i < warmup; ++i) engine.Tick(Step);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < steps; ++i) engine.Tick(Step);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Dynamic PhysX] {count} children, {groups} moving parents, {steps} steps, {ms:F2} ms, {bytes} B");
        Check(bytes == 0 && scene.Physics.ActorCount == count + groups);
        for (int i = 0; i < count; ++i)
        {
            var child = children[i];
            var expected = origins[i] + Vector3.UnitY * (float)((warmup + steps) * Step);
            Check(Vector3.Distance(child.World.Translation, expected) < .001f);
            Check(child.Transform.Scale == Vector3.One && child.Get<RigidBody>()!.LinearVelocity == Vector3.UnitY);
        }
        scene.Reparent(children[0], parents[^1], false);
        var at = children[0].World.Translation;
        engine.Tick(Step);
        Check(Vector3.Distance(children[0].World.Translation, at + Vector3.UnitY * (float)Step) < .001f);

        RigidBody AddBody(GameObject node)
        {
            scene.Add<Collider>(node).CollisionMask = 0;
            return scene.Add<RigidBody>(node);
        }
    }
}
