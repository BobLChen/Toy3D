using System.Diagnostics;
using System.Numerics;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class SparkCases
{
    public static void Run()
    {
        const int count = 8192, steps = 48;
        using var world = new SceneWorld();
        Collider Box(Vector3 at, Vector3 size, int layer)
        {
            var node = world.Create("Box");
            node.Transform.Position = at;
            var box = world.Add<Collider>(node);
            box.Size = size;
            box.Layer = layer;
            return box;
        }
        Box(new(0, -0.1f, 0), new(12, 0.2f, 12), 0);
        Box(new(0.44f, 1.7f, 0), new(1, 0.1f, 0.5f), 0).Node.Transform.Rotation =
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.33f);
        Box(new(0, 1.5f, 0), new(24, 12, 24), 1);
        Box(new(0, 1.5f, 0), new(24, 12, 24), 0).IsTrigger = true;
        var own = Box(new(0, 2, 0), new(20), 0);
        var emitter = world.Add<ParticleEmitter>(own.Node);
        emitter.Rate = 0;
        emitter.Spread = 3;
        emitter.Lifetime = 0.65f;
        emitter.LaunchVelocity = new(0, -4, 0);
        emitter.Capacity = count;
        emitter.CollisionLayers = 1;
        using var host = new EngineHost();
        host.Add(new SceneSimulation(world));
        host.Start();
        var step = new FrameTime(0, 1.0 / 60, 0, 0, 0);
        var expected = new Particle[count];
        int hits = 0, expired = 0;
        for (int frame = 0; frame < 118; frame++)
        {
            emitter.Emit(frame switch { 0 => 7, 1 => 1, 2 => 23, 3 => 1, 4 => 1, _ => 6 });
            emitter.Live.CopyTo(expected);
            int live = emitter.Live.Length;
            float dt = (float)step.DeltaSeconds;
            for (int i = live - 1; i >= 0; i--)
            {
                ref var p = ref expected[i];
                p.Age += dt;
                if (p.Age >= p.Lifetime)
                {
                    p = expected[--live];
                    expired++;
                    continue;
                }
                p.Angle += p.Spin * dt;
                p.Previous = p.Position;
                var delta = (p.Velocity + emitter.Acceleration * (dt * 0.5f)) * dt;
                p.Velocity += emitter.Acceleration * dt;
                if (delta.LengthSquared() > 1e-10f &&
                    world.Physics.Raycast(p.Position, delta, delta.Length(), out var hit, 1, false, own))
                {
                    hits++;
                    p.Position = hit.Point + hit.Normal * 0.002f;
                    p.Velocity = Vector3.Reflect(p.Velocity, hit.Normal) * emitter.Bounce;
                }
                else p.Position += delta;
            }
            emitter.Update(step);
            Check(emitter.Live.Length == live);
            for (int i = 0; i < live; i++)
            {
                ref readonly var p = ref emitter.Live[i];
                ref readonly var e = ref expected[i];
                Check(p.Position == e.Position && p.Previous == e.Previous && p.Velocity == e.Velocity &&
                    p.Age == e.Age && p.Lifetime == e.Lifetime && p.Angle == e.Angle && p.Spin == e.Spin);
            }
        }
        Check(hits > 100 && expired > 100);
        Console.WriteLine($"[Sparks] {hits} rebounds and {expired} expired, scalar ray reference matched");

        // A graph with no matching collisions must keep sample data paired with its
        // particle as expired slots are filled from the back of the dense array.
        using var controlWorld = new SceneWorld();
        var copy = controlWorld.Add<ParticleEmitter>(controlWorld.Create("Graph"));
        copy.Node.Transform.Position = own.Node.Transform.Position;
        emitter.Stop();
        foreach (var current in new[] { emitter, copy })
        {
            current.Capacity = 193;
            current.Lifetime = 0.3f;
            current.LaunchVelocity = Vector3.UnitY;
            current.Spread = 0.8f;
            current.Rate = 840;
            current.CollisionLayers = current == emitter ? 4 : 0;
            current.SetGraph(ParticleGraph.Halo());
            current.Start();
        }
        for (int i = 0; i < 66; i++)
        {
            emitter.Update(step);
            copy.Update(step);
            Check(copy.Live.Length == emitter.Live.Length);
            for (int j = 0; j < copy.Live.Length; j++)
                Check(copy.Live[j].Position == emitter.Live[j].Position && copy.Live[j].Velocity == emitter.Live[j].Velocity &&
                    copy.Live[j].Previous == emitter.Live[j].Previous && copy.Appearance(j) == emitter.Appearance(j));
        }
        copy.Stop();
        emitter.Stop();
        emitter.SetGraph();
        emitter.Capacity = count;
        emitter.Rate = 0;
        emitter.Lifetime = 100;
        emitter.Spread = 0.1f;
        emitter.Acceleration = default;
        emitter.LaunchVelocity = new(0, 1, 0);
        emitter.Bounce = 1;
        foreach (int mask in new[] { 0, 4, 1, 2 })
        {
            emitter.Stop();
            emitter.CollisionLayers = mask;
            emitter.Start();
            emitter.Emit(count);
            for (int i = 0; i < 10; i++) emitter.Update(step);
            long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
            for (int i = 0; i < steps; i++) emitter.Update(step);
            double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Check(emitter.Live.Length == count && allocated == 0);
            Console.WriteLine($"[Sparks] mask {mask}, {count} particles, {steps} frames, {elapsed:F2} ms, {allocated} B");
        }
    }
}
