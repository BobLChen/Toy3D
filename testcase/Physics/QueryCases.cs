using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class QueryCases
{
    internal static void Run()
    {
        const int size = 4096;
        using var world = new SceneWorld();
        var items = new Collider[size];
        for (int i = 0; i < size; i++)
        {
            var node = world.Create("Block");
            node.Transform.Position = new(0, 0, -3 * i);
            var block = items[i] = world.Add<Collider>(node);
            block.Layer = i % 3;
            block.IsTrigger = i % 4 == 0;
        }
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(world));
        engine.Start();
        var physics = world.Physics;
        Check(physics.ActorCount == size);
        Vector3 origin = new(0, 0, 3), direction = -Vector3.UnitZ;
        Check(physics.RaycastAny(origin, direction, 3 * size, ignore: items[0], ignoreAlso: items[1]));
        Check(!physics.RaycastAny(origin, direction, 7, ignore: items[0], ignoreAlso: items[1]));
        Check(physics.QueryBufferBytes == 0);
        Reject<ArgumentOutOfRangeException>(() => physics.RaycastAny(origin, direction, float.PositiveInfinity));
        Reject<ArgumentOutOfRangeException>(() => physics.RaycastAny(origin, default, 8));
        Reject<ArgumentOutOfRangeException>(() => physics.RaycastAny(new(float.NaN, 0, 0), direction, 8));
        long before = GC.GetAllocatedBytesForCurrentThread();
        var one = physics.RaycastAll(origin, direction, 4);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(one.Length == 1 && one[0].Collider == items[0]);
        Check(physics.QueryBufferBytes is > 0 and <= 2048);
        Console.WriteLine($"[queries] {size} actors, one hit, first query allocated {allocated} B, retained {physics.QueryBufferBytes} B");

        Check(Unsafe.SizeOf<PhysX.MotionRay>() == 128);
        Reject<ArgumentOutOfRangeException>(() => physics.CastBatch(new PhysX.MotionRay[33], new Vector3[33], 1, null));
        Reject<ArgumentOutOfRangeException>(() => physics.CastBatch(
            [new() { Origin = origin }], [new(float.NaN, 0, 0)], 1, null));
        Reject<ArgumentOutOfRangeException>(() => physics.CastBatch(new PhysX.MotionRay[1], [], 1, null));
        Reject<ArgumentException>(() => physics.CastBatch([], [], 1, null, QueryShape.Box(Vector3.One)));
        void Segments(int mask)
        {
            Span<PhysX.MotionRay> rays = stackalloc PhysX.MotionRay[32];
            Span<Vector3> motions = stackalloc Vector3[32];
            for (int count = 0; count <= rays.Length; count++)
            {
                for (int i = 0; i < count; i++)
                {
                    rays[i].Origin = origin;
                    motions[i] = direction * (3 * i);
                    rays[i].Count = 1;
                }
                physics.CastBatch(rays[..count], motions[..count], mask, items[1]);
                for (int i = 0; i < count; i++)
                {
                    var expected = default(RaycastHit);
                    bool found = i != 0 && physics.Raycast(origin, direction, 3 * i, out expected, mask, false, items[1]);
                    Check(rays[i].Count == (found ? 1 : 0));
                    if (!found) continue;
                    ref readonly var hit = ref rays[i].Hits[0];
                    Check(hit.Distance == expected.Distance && hit.Normal == expected.Normal && hit.Point == expected.Point);
                }
            }
        }
        Segments(-1);
        Segments(1);
        Segments(0);
        Check(one[0].Collider == items[0]);
        Collider? Closest() =>
            physics.Raycast(origin, direction, 1536, out var nearest, -1, false, items[1]) ? nearest.Collider : null;
        for (int i = 0; i < 8; i++) Check(Closest() == items[2]);
        before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 256; i++) Check(Closest() == items[2]);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[queries] 512 candidates, 256 filtered closest rays {ms:F3} ms, {allocated} B, retained {physics.QueryBufferBytes} B");
        Check(allocated == 0 && one[0].Collider == items[0]);
        Check(physics.QueryBufferBytes < 20 * 1024);
        foreach (int count in new[] { 1, 15, 16, 17, 31, 32, 33, 257, 512, 513, 1025, 2049, 4095, size })
        {
            static void Verify(ReadOnlySpan<RaycastHit> hits, Collider[] items, int count)
            {
                Check(hits.Length == count);
                for (int i = 0; i < count; i++) Check(hits[i].Collider == items[i]);
            }
            var shape = QueryShape.Box(new(1, 1, 3 * count - 2));
            Verify(physics.Overlap(shape, new(0, 0, -1.5f * (count - 1))), items, count);
            Verify(physics.Sweep(QueryShape.Sphere(.2f), origin, direction * (3 * count)), items, count);
            Verify(physics.RaycastAll(origin, direction, 3 * count), items, count);
        }
        Check(physics.QueryBufferBytes <= size * 72L);
        var rng = new Random(371);
        for (int i = 0; i < 512; i++)
        {
            int mask = rng.Next(8);
            float distance = rng.NextSingle() * 3000 + 1;
            var ignored = items[rng.Next(4)];
            bool triggers = (i & 1) == 0;
            var all = physics.RaycastAll(origin, direction, distance, mask, triggers, ignored);
            RaycastHit reference = all.IsEmpty ? default : all[0];
            bool found = physics.Raycast(origin, direction, distance, out var nearest, mask, triggers, ignored);
            Check(found == !all.IsEmpty && reference == nearest);
            var other = items[rng.Next(8)];
            bool any = all.Length > 1 || all.Length == 1 && reference.Collider != other;
            Check(physics.RaycastAny(origin, direction * 7, distance, mask, triggers, ignored, other) == any);
            if (found) Check(all[0] == reference);
        }

        Check(!physics.RaycastAny(origin, direction, 4, -1, false));
        items[0].IsTrigger = false;
        Check(physics.RaycastAny(origin, direction, 4, -1, false));
        items[0].Enabled = false;
        Check(!physics.RaycastAny(origin, direction, 4));
        Check(physics.RaycastAny(origin, direction, 7));
        Check(physics.Raycast(origin, direction, 10, out var hit) && hit.Collider == items[1]);
        world.Delete(items[1].Node);
        items[2].Node.Active = false;
        Segments(-1);
        Check(physics.Raycast(origin, direction, 20, out hit) && hit.Collider == items[3]);
        Check(!physics.Raycast(origin, direction, 10, out _));
        Check(!physics.RaycastAny(origin, direction, 10));
        Check(!physics.RaycastAny(origin, direction, 16, -1, false, items[3]));
        Check(physics.RaycastAny(origin, direction, 19, -1, false, items[3]));
        Check(!physics.Raycast(origin, direction, 15, out _, -1, false, items[3]));
        Check(!physics.Raycast(origin, direction, 300, out _, 0, false));
        Reject<ArgumentOutOfRangeException>(() => physics.Raycast(origin, direction, float.NaN, out _, 1, false));
        engine.Tick(1.0 / 60);
        Check(physics.ActorCount == size - 3);
        Check(physics.Raycast(origin, direction, 20, out hit) && hit.Collider == items[3]);
        // More than a page at exactly the same distance, then a whole page
        // of rejected candidates. Keep the registration-order tie break.
        for (int i = 3; i < 99; i++) items[i].Node.Transform.Position = Vector3.Zero;
        engine.Tick(1.0 / 60);
        foreach (float z in new[] { 0, 4, -4, 10000 })
        {
            var from = new Vector3(0, 0, z);
            var axis = z < 0 ? -direction : direction;
            float length = Math.Abs(z) + 1;
            for (int i = 3; i < 99; i++)
            {
                var all = physics.RaycastAll(from, axis, length, -1, false);
                bool found = physics.Raycast(from, axis, length, out var closest, -1, false);
                Check(found == !all.IsEmpty && (!found || all[0] == closest));
                items[i].Enabled = false;
            }
            Check(!physics.Raycast(from, axis, length, out _, -1, false));
            for (int i = 3; i < 99; i++) items[i].Enabled = true;
        }
        engine.Dispose();
        Check(physics.QueryBufferBytes == 0 && !physics.Raycast(origin, direction, 20, out _));
        Check(!physics.RaycastAny(origin, direction, 20));
    }
}
