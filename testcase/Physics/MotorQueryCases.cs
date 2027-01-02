using System.Diagnostics;
using System.Numerics;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class MotorQueryCases
{
    internal static void Run()
    {
        foreach (int sensors in new[] { 0, 32 }) Floor(sensors);
        foreach (bool parented in new[] { false, true }) PreservePose(parented);
    }

    private static void PreservePose(bool parented)
    {
        using var world = new SceneWorld();
        world.Settings.Gravity = default;
        var frame = world.Create("Frame");
        frame.Transform.Local = new(new(8, -2, 6), Quaternion.CreateFromYawPitchRoll(.3f, -.25f, .61f), new(3, 2, 1));
        var walker = world.Create("Walker", parented ? frame : null);
        var motor = world.Add<CharacterMotor>(walker);
        motor.PlayerInput = false;
        walker.Transform.Local = new(new(1, 2, 3), Quaternion.CreateFromYawPitchRoll(.1f, .5f, -.2f), new(-1, .75f, 2));
        using var host = new EngineHost();
        host.Add(new SceneSimulation(world));
        host.Start();
        var pose = walker.Transform.Local;
        var start = walker.World;
        for (int i = 0; i < 64; ++i) motor.Move(1f / 60);
        Check(walker.Transform.Local == pose);
        motor.Intent = Vector2.UnitX;
        for (int i = 0; i < 64; ++i)
        {
            motor.Move(1f / 60);
            Check(walker.Transform.Rotation == pose.Rotation && walker.Transform.Scale == pose.Scale);
            var target = start.Translation + Vector3.UnitX * (motor.Speed * (i + 1) / 60);
            Check(Vector3.Distance(walker.World.Translation, target) < .0002f);
        }
        if (parented) return;
        motor.FaceMovement = true;
        walker.Transform.Scale = Vector3.One;
        motor.Move(1f / 60);
        Check(Vector3.Distance(Vector3.TransformNormal(-Vector3.UnitZ, walker.World), Vector3.UnitX) < 1e-5f);
    }

    private static void Floor(int sensors)
    {
        const int steps = 2048;
        const float dt = 1f / 60;
        using var world = new SceneWorld();
        var ground = world.Add<Collider>(world.Create("Floor"));
        ground.Node.Transform.Position = new(0, -.5f, 0);
        ground.Size = new(50, 1, 50);
        Collider? sensor = null;
        for (int i = 0; i < sensors; i++)
        {
            var area = world.Add<Collider>(world.Create("Sensor"));
            area.Size = new(8);
            area.IsTrigger = true;
            sensor ??= area;
        }
        var walker = world.Create("Walker");
        var motor = world.Add<CharacterMotor>(walker);
        motor.PlayerInput = false;
        walker.Transform.Position = new(0, motor.Height * .5f, 0);
        var own = world.Add<Collider>(walker);
        own.Shape = ColliderShape.Capsule;
        own.Radius = motor.Radius;
        own.Height = motor.Height;
        using var host = new EngineHost();
        host.Add(new SceneSimulation(world));
        host.Start();
        var physics = world.Physics;
        foreach (bool moving in new[] { false, true })
        {
            void Step(int i)
            {
                motor.Intent = !moving ? default : i % 2 == 0 ? Vector2.UnitX : -Vector2.UnitX;
                motor.Move(dt);
            }
            for (int i = 0; i < 64; i++) Step(i);
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < steps; i++) Step(i);
            double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"[Motor] {sensors} sensors, moving {moving}, {steps} steps, {elapsed:F3} ms, {bytes} B, {physics.QueryBufferBytes} B retained");
            Check(bytes == 0 && motor.Grounded && Vector3.Distance(walker.Transform.Position, new(0, .9f, 0)) < 1e-4f);
        }
        // Motor movement must neither allocate a multi-hit list nor invalidate a
        // ray selection held by the caller. All triggers are visible by default.
        Check(physics.QueryBufferBytes <= 16 * 32);
        var borrowed = physics.RaycastAll(new(0, 2, 0), -Vector3.UnitY, 4);
        Check(borrowed.Length == sensors + 2);
        var copy = borrowed.ToArray();
        motor.JumpRequested = true;
        motor.Move(dt);
        Check(!motor.Grounded && motor.Velocity.Y > 0 && borrowed.SequenceEqual(copy));
        var origin = walker.Transform.Position;
        var shape = QueryShape.Capsule(.34f, 1.78f);
        for (int i = 0; i < 128; i++)
        {
            var motion = new Vector3((i % 7 - 3) * .1f, (i % 17 - 8) * .05f, (i % 9 - 4) * .02f);
            if (motion == Vector3.Zero) continue;
            var sorted = physics.Sweep(shape, origin, motion, -1, false, own);
            bool blocked = physics.SweepBlocking(shape, origin, motion, -1, own, out var hit, out _);
            var expected = default(RaycastHit);
            foreach (var item in sorted)
                if (Vector3.Dot(item.Normal, motion) < -1e-7f) { expected = item; break; }
            Check(blocked == (expected.Collider != null) && (!blocked ||
                hit.Distance == expected.Distance && hit.Normal == expected.Normal && hit.Point == expected.Point));
        }
        if (sensor == null) return;
        void VerifySensor(bool solid)
        {
            var found = physics.Overlap(shape, origin, -1, false, own);
            Check(found.Length == (solid ? 1 : 0) && (!solid || found[0].Collider == sensor));
            Check(physics.SweepBlocking(shape, origin, Vector3.UnitY, -1, own, out _, out _) == solid);
            Check(physics.RaycastAll(origin, Vector3.UnitY, 1, -1, false, own).Length == (solid ? 1 : 0));
        }
        VerifySensor(false);
        sensor.IsTrigger = false;
        VerifySensor(true);
        physics.RefreshQueries(world.Settings.Gravity);
        VerifySensor(true);
        sensor.IsTrigger = true;
        VerifySensor(false);
        physics.RefreshQueries(world.Settings.Gravity);
        VerifySensor(false);
    }
}
