using System.Diagnostics;
using System.Net;
using System.Numerics;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class SnapshotCases
{
    private const double Step = 1.0 / 60;

    public static void Run()
    {
        const int peers = 8, size = 1024, ticks = 192;
        using var world = new SceneWorld();
        for (int i = 0; i < size; i++)
        {
            var node = world.Create("Replica");
            node.Transform.Position = new(i, 0, 0);
            var sync = world.Add<NetworkTransform>(node);
            sync.SmoothingSeconds = 0;
            if (i >= peers) continue;
            world.Add<CharacterMotor>(node).Enabled = false;
            sync.PlayerSlot = i + 1;
        }
        var bytes = world.Serialize();
        using var link = Multiplayer.Host(world, new(IPAddress.Loopback, 0));
        using var host = new EngineHost();
        host.Add(new SceneSimulation(world, network: link));
        host.Start();
        for (int i = 0; i < 6; i++) host.Tick(Step);
        Check(link.Snapshots == 0 && link.EncodedSnapshots == 0);

        var clients = new List<(SceneWorld World, Multiplayer Link, EngineHost Engine)>();
        try
        {
            for (int i = 0; i < peers; i++)
            {
                var scene = SceneWorld.Deserialize(bytes, world.Schema);
                var client = Multiplayer.Connect(scene, link.Endpoint);
                var engine = new EngineHost();
                clients.Add((scene, client, engine));
                engine.Add(new SceneSimulation(scene, network: client));
                engine.Start();
            }
            for (int i = 0; i < 120 && clients.Any(c => c.Link.Snapshots < 2); i++)
            {
                foreach (var c in clients) c.Engine.Tick(Step);
                host.Tick(Step);
                Thread.Sleep(1);
            }
            Check(link.Connections == peers && clients.Select(c => c.Link.LocalSlot).Distinct().Count() == peers);
            for (int sample = 0; sample < 3; sample++)
            {
                long elapsed = 0, allocated = 0, clientTime = 0;
                long sent = link.Snapshots, encoded = link.EncodedSnapshots;
                for (int tick = 0; tick < ticks; tick++)
                {
                    long clientStart = Stopwatch.GetTimestamp();
                    foreach (var c in clients) c.Engine.Tick(Step);
                    clientTime += Stopwatch.GetTimestamp() - clientStart;
                    world.Nodes[^1].Transform.Position = new(tick, 2, 3);
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    long start = Stopwatch.GetTimestamp();
                    host.Tick(Step);
                    elapsed += Stopwatch.GetTimestamp() - start;
                    allocated += GC.GetAllocatedBytesForCurrentThread() - before;
                }
                sent = link.Snapshots - sent;
                encoded = link.EncodedSnapshots - encoded;
                Console.WriteLine($"[Snapshots] {size} objects, {peers} clients, {encoded} encodes, {sent} sends in {ticks} server ticks, " +
                    $"{Stopwatch.GetElapsedTime(0, elapsed).TotalMilliseconds:F2} ms, {allocated} B, " +
                    $"{Stopwatch.GetElapsedTime(0, clientTime).TotalMilliseconds:F2} ms across all clients");
                Check(encoded > 0 && encoded <= ticks / 3 && encoded < sent && sent <= peers * encoded);
            }

            for (int i = 0; i < size; i++)
            {
                var node = world.Nodes[i];
                node.Transform.Position = new(1, i, -i);
                node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, i * 0.01f);
                node.Transform.Scale = new(1 + i % 3);
                node.Active = i % 7 != 0;
            }
            for (int i = 0; i < 180; i++)
            {
                foreach (var c in clients) c.Engine.Tick(Step);
                host.Tick(Step);
                if (clients.All(c => c.World.Nodes[^1].Transform.Position == world.Nodes[^1].Transform.Position)) break;
                Thread.Sleep(1);
            }
            for (int i = 0; i < clients.Count; i++)
            {
                var c = clients[i];
                Check(c.Link.Snapshots > 2 && c.Link.LocalSlot > 0);
                foreach (var original in world.Nodes)
                {
                    var copy = c.World.Find<GameObject>(original.Id)!;
                    Check(copy.Active == original.Active && copy.Transform.Position == original.Transform.Position);
                    Check(copy.Transform.Scale == original.Transform.Scale &&
                        Math.Abs(Quaternion.Dot(copy.Transform.Rotation, original.Transform.Rotation)) > 0.99999f);
                }
            }
            // Suspend the first receiver long enough for its acknowledgement to
            // fall behind. Other clients must keep receiving fresh world state.
            var paused = clients[0];
            ulong prior = paused.Link.LastAcknowledged;
            var marker = world.Nodes[^1].Transform;
            for (int i = 0; i < 120; i++)
            {
                marker.Position = new(i, 5, -7);
                for (int j = 1; j < clients.Count; j++) clients[j].Engine.Tick(Step);
                host.Tick(Step);
            }
            Check(paused.Link.LastAcknowledged == prior);
            for (int j = 1; j < clients.Count; j++)
                Check(clients[j].Link.LastAcknowledged > prior + 60 && clients[j].World.Nodes[^1].Transform.Position.Y == 5);
            marker.Position = new(-10, 20, 15);
            for (int i = 0; i < 180; i++)
            {
                foreach (var c in clients) c.Engine.Tick(Step);
                host.Tick(Step);
                if (paused.World.Nodes[^1].Transform.Position == marker.Position) break;
                Thread.Sleep(1);
            }
            Check(paused.World.Nodes[^1].Transform.Position == marker.Position);
            Check(paused.Link.LastAcknowledged + 60 < clients[1].Link.LastAcknowledged);
        }
        finally
        {
            foreach (var c in clients)
            {
                c.Engine.Dispose();
                c.Link.Dispose();
                c.World.Dispose();
            }
        }
    }
}
