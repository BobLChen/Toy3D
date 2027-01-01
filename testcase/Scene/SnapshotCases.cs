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
        Check(link.Snapshots == 0 && link.EncodedSnapshots == 0 && link.PacketBufferBytes == 0);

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
            long hostBuffers = link.PacketBufferBytes, clientBuffers = clients.Sum(c => c.Link.PacketBufferBytes);
            Console.WriteLine($"[Packet buffers] {peers} clients, server {hostBuffers} B, clients {clientBuffers} B");
            Check(hostBuffers > 0 && hostBuffers < clientBuffers / 2);
            for (int sample = 0; sample < 3; sample++)
            {
                long elapsed = 0, allocated = 0, clientTime = 0, clientBytes = 0;
                long sent = link.Snapshots, encoded = link.EncodedSnapshots;
                for (int tick = 0; tick < ticks; tick++)
                {
                    long clientBefore = GC.GetAllocatedBytesForCurrentThread();
                    long clientStart = Stopwatch.GetTimestamp();
                    foreach (var c in clients) c.Engine.Tick(Step);
                    clientTime += Stopwatch.GetTimestamp() - clientStart;
                    clientBytes += GC.GetAllocatedBytesForCurrentThread() - clientBefore;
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
                    $"{Stopwatch.GetElapsedTime(0, clientTime).TotalMilliseconds:F2} ms across all clients, {clientBytes} B");
                Check(encoded > 0 && encoded <= ticks / 3 && encoded < sent && sent <= peers * encoded);
            }

            var traffic = link.Statistics;
            Check(traffic.Server && !traffic.Secure && traffic.Connections == peers);
            Check(traffic.Snapshots == link.Snapshots && traffic.EncodedSnapshots == link.EncodedSnapshots);
            const int packetBytes = 46 + 43 * size, commandBytes = 49;
            Check(traffic.SentBytes > 0 && traffic.SentBytes <= traffic.Snapshots * packetBytes);
            long receivedBytes = 0, sentBytes = 0;
            foreach (var c in clients)
            {
                var stats = c.Link.Statistics;
                Check(!stats.Server && stats.Connections == 1 && stats.Spawned == 0);
                Check(stats.ReceivedBytes >= stats.Snapshots * packetBytes &&
                    stats.ReceivedBytes < (stats.Snapshots + 1) * packetBytes);
                Check(stats.SentBytes >= (long)c.Link.LastAcknowledged * commandBytes);
                receivedBytes += stats.ReceivedBytes;
                sentBytes += stats.SentBytes;
            }
            Check(traffic.SentBytes >= receivedBytes && traffic.ReceivedBytes > 0 && traffic.ReceivedBytes <= sentBytes);
            long startBytes = GC.GetAllocatedBytesForCurrentThread();
            long totalSent = 0;
            for (int i = 0; i < 1024; i++) totalSent += link.Statistics.SentBytes;
            Check(GC.GetAllocatedBytesForCurrentThread() == startBytes && totalSent == 1024 * traffic.SentBytes);
            Console.WriteLine($"[Traffic] {traffic.SentBytes} B sent, {traffic.ReceivedBytes} B received, {traffic.PendingWrites} pending writes");

            // A local edit must be corrected even with no new packet. On the following
            // tick the replicated motor is at rest and must not retain the correction speed.
            var clientWorld = clients[0].World;
            var motor = clientWorld.Nodes[0].Get<CharacterMotor>()!;
            var position = motor.Node.Transform.Position;
            motor.Node.Transform.Position += Vector3.UnitY;
            var smooth = clientWorld.Nodes[peers];
            var target = smooth.Transform.Position;
            var replica = smooth.Get<NetworkTransform>()!;
            replica.SmoothingSeconds = 0.1f;
            smooth.Transform.Position += 4 * Vector3.UnitX;
            smooth.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1);
            smooth.Transform.Scale = new(2);
            clients[0].Engine.Tick(Step);
            Check(motor.Node.Transform.Position == position && Math.Abs(motor.Velocity.Y + 60) < 0.001f);
            float remaining = MathF.Exp(-(float)Step / replica.SmoothingSeconds);
            Check(Vector3.Distance(smooth.Transform.Position, target + remaining * 4 * Vector3.UnitX) < 1e-5f);
            Check(smooth.Transform.Scale == Vector3.One &&
                Math.Abs(smooth.Transform.Rotation.W - MathF.Cos(remaining * 0.5f)) < 1e-5f);
            clients[0].Engine.Tick(Step);
            Check(motor.Velocity == Vector3.Zero);
            replica.SmoothingSeconds = 0;
            clients[0].Engine.Tick(Step);
            Check(smooth.Transform.Position == target && smooth.Transform.Rotation == Quaternion.Identity);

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
            // Stamp both ends of the sorted body so a partial write cannot be
            // completed with data borrowed from a newer broadcast.
            var ordered = world.Nodes.OrderBy(n => n.Get<NetworkTransform>()!.Id).ToArray();
            var first = ordered[0].Transform;
            var last = ordered[^1].Transform;
            var pausedFirst = paused.World.Find<GameObject>(ordered[0].Id)!.Transform;
            var pausedLast = paused.World.Find<GameObject>(ordered[^1].Id)!.Transform;
            for (int i = 0; i < 120; i++)
            {
                first.Position = last.Position = marker.Position = new(i, 5, -7);
                for (int j = 1; j < clients.Count; j++) clients[j].Engine.Tick(Step);
                host.Tick(Step);
            }
            Console.WriteLine($"[Packet buffers] after suspending a reader, server {link.PacketBufferBytes} B");
            Check(paused.Link.LastAcknowledged == prior);
            for (int j = 1; j < clients.Count; j++)
                Check(clients[j].Link.LastAcknowledged > prior + 60 && clients[j].World.Nodes[^1].Transform.Position.Y == 5);
            first.Position = last.Position = marker.Position = new(-10, 20, 15);
            for (int i = 0; i < 180; i++)
            {
                foreach (var c in clients) c.Engine.Tick(Step);
                host.Tick(Step);
                if (pausedFirst.Position is { Y: 5, Z: -7 } || pausedLast.Position is { Y: 5, Z: -7 } ||
                    pausedFirst.Position == marker.Position || pausedLast.Position == marker.Position)
                    Check(pausedFirst.Position == pausedLast.Position);
                if (paused.World.Nodes[^1].Transform.Position == marker.Position) break;
                Thread.Sleep(1);
            }
            Check(paused.World.Nodes[^1].Transform.Position == marker.Position);
            Check(pausedFirst.Position == marker.Position && pausedLast.Position == marker.Position);
            Check(paused.Link.LastAcknowledged + 60 < clients[1].Link.LastAcknowledged);

            // Drain pending traffic, then measure only client simulation between broadcasts.
            // An unchanged non-identity rotation must not drift over thousands of local steps.
            var viewer = clients[1];
            foreach (var node in viewer.World.Nodes) node.Get<NetworkTransform>()!.SmoothingSeconds = 0.08f;
            for (int tick = 0; tick < 128; tick++) viewer.Engine.Tick(Step);
            var stationary = viewer.World.Nodes[peers + 1].Transform;
            var rotation = stationary.Rotation;
            long received = viewer.Link.Snapshots;
            const int steps = 512;
            for (int sample = 0; sample < 3; sample++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                for (int tick = 0; tick < steps; tick++) viewer.Engine.Tick(Step);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                Console.WriteLine($"[Between snapshots] {size} objects, {steps} client steps, {elapsed:F2} ms, {allocated} B");
                Check(allocated == 0 && viewer.Link.Snapshots == received);
                Check(Math.Abs(Quaternion.Dot(stationary.Rotation, rotation)) > 0.999999f);
            }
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
