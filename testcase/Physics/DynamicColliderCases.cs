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
        Roots(count);
        SleepingChildren(count);
        Changes();
    }

    private static void Changes()
    {
        using var scene = new SceneWorld();
        scene.Settings.Gravity = default;
        var parent = scene.Create("Parent");
        var node = scene.Create("Body", parent);
        var collider = scene.Add<Collider>(node);
        var body = scene.Add<RigidBody>(node);
        using var engine = new EngineHost(Step);
        engine.Add(new SceneSimulation(scene));
        engine.Start();
        void Tick() => engine.Tick(Step);
        for (int i = 0; i < 96; ++i) Tick();
        Check(body.IsSleeping);
        scene.Settings.Gravity = new(0, -6, 0);
        Tick();
        Check(!body.IsSleeping && body.LinearVelocity.Y < -.09f);
        body.UseGravity = false;
        body.LinearVelocity = default;
        Tick();
        Check(body.LinearVelocity == default);
        body.Mass = 2;
        Tick();
        body.AddImpulse(new(2, 0, 0));
        scene.Physics.RefreshQueries(scene.Settings.Gravity);
        Tick();
        Check(body.LinearVelocity == Vector3.UnitX);
        Tick();
        Check(body.LinearVelocity == Vector3.UnitX);
        body.AngularVelocity = Vector3.UnitZ;
        body.AngularDamping = body.LinearDamping = 6;
        body.Continuous = true;
        Tick();
        Check(body.LinearVelocity.X is > .89f and < .91f && body.AngularVelocity.Z is > .89f and < .91f);

        body.IsKinematic = true;
        body.LinearVelocity = body.AngularVelocity = default;
        node.Transform.Position = new(2, 0, 0);
        Tick();
        parent.Transform.Position = new(4, 0, 0);
        Tick();
        Check(scene.Physics.Raycast(new(6, 0, 4), -Vector3.UnitZ, 8, out var hit) && hit.Collider == collider);
        body.Enabled = false;
        Tick();
        body.Enabled = true;
        body.IsKinematic = false;
        Tick();
        body.AddImpulse(new(4, 0, 0));
        Tick();
        Check(body.LinearVelocity.X is > 1.79f and < 1.81f);
        scene.Remove(body);
        var replacement = scene.Add<RigidBody>(node);
        replacement.LinearVelocity = -Vector3.UnitX;
        Tick();
        Check(replacement.LinearVelocity.X == -1 && replacement.LinearVelocity.Y < 0);

        replacement.Mass = float.NaN;
        Reject<InvalidDataException>(Tick);
        Check(!scene.Physics.Loaded);
    }

    private static void Roots(int count)
    {
        using var scene = new SceneWorld();
        scene.Settings.Gravity = default;
        var bodies = new RigidBody[count];
        for (int i = 0; i < count; i++)
        {
            var node = scene.Create("Root");
            node.Transform.Position = new(3 * (i % 32), 0, 3 * (i / 32));
            scene.Add<Collider>(node);
            bodies[i] = scene.Add<RigidBody>(node);
        }
        using var engine = new EngineHost(Step);
        engine.Add(new SceneSimulation(scene));
        engine.Start();
        foreach (bool moving in new[] { false, true })
        {
            if (moving) foreach (var body in bodies) body.LinearVelocity = Vector3.UnitY;
            for (int i = 0; i < 96; ++i) engine.Tick(Step);
            const int steps = 64;
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < steps; ++i) engine.Tick(Step);
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"[Dynamic PhysX] {count} roots, moving {moving}, {steps} steps, {ms:F2} ms, {bytes} B");
            Check(bytes == 0);
            foreach (var body in bodies)
            {
                Check(body.IsSleeping != moving);
                Check(Math.Abs(body.Node.Transform.Position.Y - (moving ? 160 * Step : 0)) < .0001f);
            }
        }
    }

    private static void SleepingChildren(int count)
    {
        using var scene = new SceneWorld();
        scene.Settings.Gravity = default;
        var root = scene.Create("Frame");
        root.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(.4f, -.15f, -.32f);
        root.Transform.Scale = new(1.25f);
        var parent = scene.Create("Pivot", root);
        parent.Transform.Position = new(5, -2, 7);
        parent.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(-.61f, .8f, .18f);
        var children = new RigidBody[count];
        for (int i = 0; i < count; ++i)
        {
            var child = scene.Create("Child", parent);
            child.Transform.Position = new(2 * (i % 32), 0, 2 * (i / 32));
            child.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(.001f * i, -.09f, .6f);
            scene.Add<Collider>(child).CollisionMask = 0;
            children[i] = scene.Add<RigidBody>(child);
        }
        var frame = scene.Add<Collider>(root);
        frame.Layer = 1;
        frame.CollisionMask = 0;
        var driver = scene.Add<RigidBody>(root);
        using var engine = new EngineHost(Step);
        engine.Add(new SceneSimulation(scene));
        engine.Start();
        for (int i = 0; i < 96; ++i) engine.Tick(Step);
        var poses = children.Select(body => body.Node.Transform.Local).ToArray();
        const int steps = 64;
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        for (int i = 0; i < steps; ++i) engine.Tick(Step);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Dynamic PhysX] {count} sleeping descendants, {steps} steps, {ms:F2} ms, {bytes} B");
        Check(bytes == 0 && driver.IsSleeping);
        var sample = scene.Physics.LastStep;
        Check(sample.Step == 96 + steps && sample.SleepingBodies == count + 1 && sample.DynamicBodies == count + 1);
        for (int i = 0; i < count; i++)
            Check(children[i].IsSleeping && children[i].Node.Transform.Local == poses[i]);

        // During readback, a moving simulated ancestor must not drag a sleeping descendant along.
        var chosen = children[^1];
        var origin = chosen.Node.World.Translation;
        var initial = new Dictionary<uint, PhysicsWorld.NavigationGeometry>();
        var current = new Dictionary<uint, PhysicsWorld.NavigationGeometry>();
        scene.Physics.CaptureGeometry(1, initial);
        Check(initial.Count == count);
        driver.LinearVelocity = 3 * Vector3.UnitX;
        driver.AngularVelocity = Vector3.UnitY;
        for (int i = 0; i < 8; ++i) engine.Tick(Step);
        Check(chosen.IsSleeping && Vector3.Distance(chosen.Node.World.Translation, origin) < .001f);
        Check(scene.Physics.LastStep.SleepingBodies == count && sample.SleepingBodies == count + 1);
        // Updating an unused sphere setting on a box dirties the descriptor, not its pose.
        chosen.Node.Get<Collider>()!.Radius += .25f;
        scene.Physics.RefreshQueries(default);
        scene.Physics.CaptureGeometry(1, current);
        Check(initial.Count == current.Count && initial.All(pair => current[pair.Key] == pair.Value));
        chosen.AddImpulse(3 * Vector3.UnitZ);
        scene.Physics.RefreshQueries(default);
        engine.Tick(Step);
        Check(!chosen.IsSleeping && Vector3.Distance(chosen.Node.World.Translation, origin + .05f * Vector3.UnitZ) < .001f);

        // Deliberate editor motion must still reach the native scene before the next step.
        parent.Transform.Position += new Vector3(0, 2, 0);
        var target = chosen.Node.World.Translation;
        scene.Physics.RefreshQueries(default);
        engine.Tick(Step);
        Check(Vector3.Distance(chosen.Node.World.Translation, target + .05f * Vector3.UnitZ) < .001f);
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
