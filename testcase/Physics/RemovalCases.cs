using System.Diagnostics;
using System.Numerics;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class RemovalCases
{
    private const double Step = 1.0 / 60;

    public static void Run()
    {
        Registry();
        Contacts();
        ExitOrder();
    }

    private static void Registry()
    {
        const int count = 32768;
        using var world = new SceneWorld();
        var parts = new Collider[count];
        for (int i = 0; i < count; ++i) parts[i] = world.Add<Collider>(world.Create("Block"));
        var survivors = new HashSet<Collider>();
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; ++i)
            if (i % 257 != 0) world.Remove(parts[i]);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Colliders] Unregister {count - 128} of {count}, {ms:F2} ms, {bytes} B");
        for (int i = 0; i < count; ++i) Check(parts[i].IsAlive == (i % 257 == 0));
        for (int i = 0; i < count; i += 257) survivors.Add(parts[i]);
        for (int i = 1; i < 4096; i += 3)
        {
            var node = parts[i].Node;
            if (parts[i].IsAlive) continue;
            var added = world.Add<Collider>(node);
            if (i % 17 == 0) survivors.Add(added);
            else world.Remove(added);
        }
        int x = 0;
        foreach (var item in survivors) item.Node.Transform.Position = new(2 * x++, 0, 0);
        using var engine = new EngineHost(Step);
        engine.Add(new SceneSimulation(world));
        engine.Start();
        Check(world.Physics.ActorCount == survivors.Count);
        foreach (var item in survivors)
        {
            Check(world.Physics.Raycast(item.Node.World.Translation + Vector3.UnitY, -Vector3.UnitY, 2, out var hit) &&
                hit.Collider == item);
            world.Remove(item);
        }
        engine.Tick(Step);
        Check(world.Physics.ActorCount == 0 && !world.Physics.Loaded);
    }

    private static void ExitOrder()
    {
        using var world = new SceneWorld();
        var entered = new List<(Collider Sensor, Collider Body)>();
        var exited = new List<(Collider Sensor, Collider Body)>();
        var sensors = new Collider[2];
        var bodies = new Collider[4];
        for (int i = 0; i < sensors.Length; ++i)
        {
            var sensor = sensors[i] = world.Add<Collider>(world.Create("Sensor"));
            sensor.Size = new(24, 3, 3);
            sensor.IsTrigger = true;
            sensor.Entered += e => entered.Add((sensor, e.Other));
            sensor.Exited += e => exited.Add((sensor, e.Other));
        }
        int bodyExits = 0;
        for (int i = 0; i < bodies.Length; ++i)
        {
            var node = world.Create("Body");
            node.Transform.Position = new(i * 2, 0, 0);
            world.Add<RigidBody>(node).UseGravity = false;
            bodies[i] = world.Add<Collider>(node);
            bodies[i].Exited += e =>
            {
                Check(e.IsTrigger && e.Impulse == default && e.Point == default && e.Normal == default);
                ++bodyExits;
            };
        }
        using var engine = new EngineHost(Step);
        engine.Add(new SceneSimulation(world));
        engine.Start();
        engine.Tick(Step);
        Check(entered.Count == 8);

        // Multiple query snapshots can precede the next event dispatch. Preserve
        // the pending prefix, registration order and the order within each pair set.
        bodies[2].Enabled = bodies[0].Enabled = false;
        world.Physics.RefreshQueries(world.Settings.Gravity);
        bodies[3].Enabled = bodies[1].Enabled = false;
        world.Physics.RefreshQueries(world.Settings.Gravity);
        Check(exited.Count == 0 && world.Physics.ActorCount == 2);
        engine.Tick(Step);
        var expected = new[] { 0, 2, 1, 3 }.SelectMany(i => entered.Where(e => e.Body == bodies[i]));
        Check(exited.SequenceEqual(expected) && bodyExits == 0);
        foreach (var body in bodies) body.Enabled = true;
        engine.Tick(Step);
        Check(entered.Count == 16);

        // Leave both endpoints of one pair together. A callback on the surviving
        // sensor deletes another body while the queued exits are being delivered.
        bool removed = false;
        sensors[1].Exited += e =>
        {
            if (removed) return;
            removed = true;
            world.Delete(bodies[3].Node);
        };
        sensors[0].Enabled = bodies[0].Enabled = false;
        engine.Tick(Step);
        Check(removed && exited.Count == 9 && bodyExits == 3);
        engine.Tick(Step);
        Check(exited.Count == 10 && exited[^1] == (sensors[1], bodies[3]) && world.Physics.ActorCount == 3);
        engine.Tick(Step);
        Check(exited.Count == 10 && bodyExits == 3);
    }

    private static void Contacts()
    {
        const int count = 4096;
        using var world = new SceneWorld();
        var sensor = world.Add<Collider>(world.Create("Sensor"));
        sensor.IsTrigger = true;
        sensor.Size = new(300, 5, 300);
        var nodes = new GameObject[count];
        var entrants = new HashSet<Collider>(count);
        int exits = 0;
        sensor.Entered += e => Check(e.IsTrigger && entrants.Add(e.Other));
        sensor.Exited += e =>
        {
            Check(e.IsTrigger && entrants.Remove(e.Other));
            ++exits;
        };
        for (int i = 0; i < count; ++i)
        {
            var node = nodes[i] = world.Create("Body");
            var position = new Vector3(i % 64 * 2, 0, i / 64 * 2);
            node.Transform.Position = position;
            world.Add<Collider>(node);
            world.Add<RigidBody>(node).UseGravity = false;
            if (i % 4 == 0) world.Add<Joint>(node).ConnectedAnchor = position;
        }
        using var engine = new EngineHost(Step);
        engine.Add(new SceneSimulation(world));
        engine.Start();
        engine.Tick(Step);
        Check(entrants.Count == count && world.Physics.JointCount == count / 4);
        for (int i = 0; i < count; ++i) nodes[i].Active = i % 8 == 0;
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        engine.Tick(Step);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Colliders] Retire {exits} bodies, {count} pairs, {count / 4} joints, {ms:F2} ms, {bytes} B");
        Check(exits == count * 7 / 8 && entrants.Count == count / 8 && world.Physics.JointCount == count / 8);
        Check(world.Physics.ActorCount == 1 + count / 8);
        engine.Tick(Step);
        Check(exits == count * 7 / 8);
        for (int i = 0; i < count; ++i) nodes[i].Active = true;
        engine.Tick(Step);
        Check(entrants.Count == count && world.Physics.JointCount == count / 4 && world.Physics.ActorCount == count + 1);
        world.DeleteMany(nodes);
        engine.Tick(Step);
        Check(entrants.Count == 0 && exits == count + count * 7 / 8 && world.Physics.ActorCount == 1 &&
            world.Physics.JointCount == 0);
    }
}
