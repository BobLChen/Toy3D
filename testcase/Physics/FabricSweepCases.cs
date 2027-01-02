using System.Diagnostics;
using System.Numerics;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class FabricSweepCases
{
    internal static void Run()
    {
        const int width = 49, size = width * width, steps = 96;
        const float radius = 0.02f;
        using var world = new SceneWorld();
        Collider Add(Vector3 at, Vector3 scale, int layer = 0)
        {
            var obj = world.Create("Obstacle");
            obj.Transform.Position = at;
            var collider = world.Add<Collider>(obj);
            collider.Layer = layer;
            collider.Size = scale;
            return collider;
        }

        Add(new(0, -0.05f, 0), new(12, 0.1f, 12));
        Add(new(0, 2, 0), new(0.4f, 0.12f, 0.4f)).Node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f);
        var ignore = Add(new(0, 4, 0), new(10, 0.1f, 10));
        Add(new(0, 4, 0), new(10, 0.1f, 10), 1);
        Add(new(0, 4, 0), new(10, 0.1f, 10)).IsTrigger = true;
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(world));
        engine.Start();
        var physics = world.Physics;
        var old = new Vector3[size];
        var current = new Vector3[size];
        var pinned = new bool[size];
        var from = new Vector3[size];
        var to = new Vector3[size];
        var sphere = QueryShape.Sphere(radius);

        int Run(int length, int mask)
        {
            from.CopyTo(old, 0);
            to.CopyTo(current, 0);
            return Cloth.SweepParticles(physics, radius, mask, ignore, pinned, old.AsSpan(0, length), current.AsSpan(0, length));
        }

        int Verify(int length, int mask)
        {
            int sweeps = Run(length, mask), collisions = 0;
            for (int i = 0; i < length; i++)
            {
                var origin = from[i];
                var expected = to[i];
                var motion = expected - origin;
                float distance = motion.Length();
                if (!pinned[i] && distance >= 1e-7f)
                {
                    foreach (var hit in physics.Sweep(sphere, origin, motion, mask, false, ignore))
                    {
                        if (Vector3.Dot(hit.Normal, motion) >= 0) continue;
                        origin = expected = origin + motion * (Math.Max(0, hit.Distance - 0.0005f) / distance);
                        collisions++;
                        break;
                    }
                }
                Check(old[i] == origin && current[i] == expected);
            }
            Check(sweeps >= collisions);
            return collisions;
        }

        foreach (int layer in new[] { 6, 4, 2, 0 })
        {
            for (int i = 0; i < size; i++)
            {
                from[i] = new((i % width - 24) * 0.1f, layer + 0.15f, (i / width - 24) * 0.1f);
                to[i] = from[i] - 0.3f * Vector3.UnitY;
            }
            int hits = Verify(size, 1);
            Check(layer >= 4 ? hits == 0 : layer == 2 ? hits is > 0 and < 80 : hits == size);
            if (layer == 4) Check(Verify(size, 2) == size);
            for (int i = 0; i < 8; ++i) Run(size, 1);
            long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
            int count = 0;
            for (int i = 0; i < steps; i++) count += Run(size, 1);
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"[Fabric sweeps] y={layer}, {hits} contacts/step, {count / steps} sweeps/step, {steps} steps {ms:F2} ms, {bytes} B");
            Check(bytes == 0);
            Check(layer >= 4 ? count == 0 : layer == 2 ? count < steps * size / 3 : count == steps * size);
        }

        // A bounded broad-phase result full of triggers must not hide a solid obstacle.
        for (int i = 0; i < 24; i++) Add(new(0, 8, 0), new(4, 0.1f, 4), 2).IsTrigger = true;
        var ball = Add(new(0, 8, 0), Vector3.One, 2);
        ball.Shape = ColliderShape.Sphere;
        ball.Radius = 0.25f;
        engine.Tick(1.0 / 60);
        Array.Fill(from, new Vector3(0, 12, 0));
        Array.Fill(to, new Vector3(0, 4, 0));
        Check(Verify(33, 4) == 33);
        ball.Enabled = false;
        Check(Verify(33, 4) == 0);
        ball.Enabled = true;
        Array.Fill(pinned, true);
        Check(Run(size, 4) == 0);
        Array.Clear(pinned);
        from[0] = new Vector3(float.NaN);
        Reject<ArgumentOutOfRangeException>(() => Run(32, 4));
        from[0] = new Vector3(2e6f, 0, 0);
        Reject<ArgumentOutOfRangeException>(() => Run(32, 4));

        // Switching from a lone candidate to an overflowing set must not reuse
        // the cached sphere or drop the closest of the overlapping obstacles.
        for (int i = 0; i < 21; i++) Add(new(0, 7 + i * .15f, 0), new(3, .05f, 3), 2);
        engine.Tick(1.0 / 60);
        for (int i = 0; i < 72; i++)
        {
            pinned[i] = i % 5 == 0;
            from[i] = new(0, 12, 0);
            to[i] = i % 7 == 0 ? from[i] : new(0, 4, 0);
        }
        foreach (int length in new[] { 1, 7, 8, 31, 32, 33, 36, 39, 40, 63, 64, 65, 71, 72 })
            Verify(length, 4);
        var random = new Random(821);
        for (int trial = 0; trial < 40; trial++)
        {
            int length = random.Next(1, size + 1);
            for (int i = 0; i < length; ++i)
            {
                pinned[i] = i % 11 == 0;
                from[i] = new(2 * random.NextSingle() - 1, 6 * random.NextSingle() - 1, 2 * random.NextSingle() - 1);
                to[i] = i % 7 == 0 ? from[i] : from[i] + new Vector3(0.1f, random.NextSingle() - 0.5f, -0.1f);
            }
            Verify(length, trial % 4);
        }
    }
}
