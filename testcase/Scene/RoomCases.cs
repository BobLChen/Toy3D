using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class RoomCases
{
    private sealed class Game : IDisposable
    {
        private readonly EngineHost _engine = new();
        public SceneWorld World { get; }
        public Multiplayer Link { get; }

        public Game(byte[] scene, string file, IPEndPoint? relay = null)
        {
            World = SceneWorld.Deserialize(scene);
            Link = relay == null ? Multiplayer.JoinRoom(World, file) : Multiplayer.HostRoom(World, relay, file);
            _engine.Add(new SceneSimulation(World, network: Link));
            _engine.Start();
            Check(Link.Relayed && Link.Secure && Link.Server == (relay != null));
        }

        public void Step() => _engine.Tick(1.0 / 60);
        public void Dispose() { _engine.Dispose(); Link.Dispose(); World.Dispose(); }
    }

    private static void Wait(Func<bool> complete, params Game[] games)
    {
        var timer = Stopwatch.StartNew();
        while (!complete() && timer.ElapsedMilliseconds < 7000)
        {
            foreach (var game in games) game.Step();
            Thread.Sleep(2);
        }
        Check(complete());
    }

    public static void Run()
    {
        using var files = new TestDirectory();
        string FileFor(string name) => Path.Combine(files.Root, name + ".toyinvite");
        using var scene = new SceneWorld();
        scene.Settings.Gravity = default;
        for (int i = 1; i <= 2; i++)
        {
            var node = scene.Create("Guest " + i);
            scene.Add<CharacterMotor>(node).Layers = 0;
            scene.Add<NetworkTransform>(node).PlayerSlot = i;
        }
        var beacon = scene.Create("Beacon");
        scene.Add<NetworkTransform>(beacon);
        var saved = scene.Serialize();
        var local = new IPEndPoint(IPAddress.Loopback, 0);
        using var relay = new RoomRelay(local);
        var endpoint = relay.Endpoint;
        Reject<ArgumentException>(() => Multiplayer.HostRoom(scene, local, FileFor("invalid")));
        Reject<ArgumentException>(() => Multiplayer.HostRoom(scene, new(IPAddress.Any, 5050), FileFor("invalid")));
        using (Multiplayer.Host(scene, local, FileFor("direct")))
            Reject<InvalidDataException>(() => Multiplayer.JoinRoom(scene, FileFor("direct")));
        Check(!File.Exists(FileFor("invalid")));

        var header = new byte[37];
        "T3R1"u8.CopyTo(header);
        foreach (int invalid in new[] { 0, 1, 2 })
        {
            using var peer = new TcpClient { ReceiveTimeout = 3000 };
            peer.Connect(endpoint);
            if (invalid == 1) header[4] = 2;
            if (invalid == 2) header[0] = 0;
            var stream = peer.GetStream();
            stream.Write(header);
            Check(stream.ReadByte() == -1);
        }
        Check(relay.Waiting == 0 && relay.Matches == 0);
        // Disconnect before pairing. The slot must be returned without waiting for the 60 s lease.
        using (var gone = new TcpClient())
        {
            gone.Connect(endpoint);
            "T3R1"u8.CopyTo(header);
            header[4] = header[5] = 1;
            gone.GetStream().Write(header);
            Wait(() => relay.Waiting == 1);
        }
        Wait(() => relay.Connections == 0 && relay.Waiting == 0);
        using var red = new Game(saved, FileFor("red"), endpoint);
        using var blue = new Game(saved, FileFor("blue"), endpoint);
        red.World.Find<GameObject>(beacon.Id)!.Transform.Position = new(41, 0, 0);
        blue.World.Find<GameObject>(beacon.Id)!.Transform.Position = new(-37, 0, 0);
        Wait(() => relay.Waiting == 2, red, blue);
        Reject<InvalidDataException>(() => Multiplayer.Connect(scene, endpoint, FileFor("red")));
        var invitation = JsonNode.Parse(File.ReadAllBytes(FileFor("red")))!;
        Check(invitation["Relay"]!.GetValue<string>() == endpoint.ToString());
        foreach (var addr in new[] { "", "localhost:8123", "0.0.0.0:8123", "127.0.0.1:0", "[::]:8123", "[ff01::1]:8123" })
        {
            invitation["Relay"] = addr;
            File.WriteAllText(FileFor("invalid"), invitation.ToJsonString());
            Reject<InvalidDataException>(() => Multiplayer.JoinRoom(scene, FileFor("invalid")));
        }
        invitation["Relay"] = endpoint.ToString();
        invitation["Ticket"] = Convert.ToBase64String(new byte[32]);
        File.WriteAllText(FileFor("bad"), invitation.ToJsonString());
        using (var rejected = new Game(saved, FileFor("bad")))
        {
            Reject<IOException>(() => Wait(() => rejected.Link.Snapshots != 0, red, rejected));
            Check(rejected.Link.LocalSlot == 0 && red.Link.Connections == 0 && red.Link.Snapshots == 0);
        }
        Wait(() => relay.Waiting == 2 && relay.Connections == 2, red, blue);

        using (var first = new Game(saved, FileFor("blue")))
        using (var second = new Game(saved, FileFor("red")))
        {
            Wait(() => first.Link.Snapshots >= 8 && second.Link.Snapshots >= 8, red, blue, first, second);
            Check(first.World.Find<GameObject>(beacon.Id)!.Transform.Position.X == -37);
            Check(second.World.Find<GameObject>(beacon.Id)!.Transform.Position.X == 41);
            Check(first.Link.LocalSlot == 1 && second.Link.LocalSlot == 1);
            for (int i = 0; i < 6; i++)
            {
                using (var third = new Game(saved, FileFor("red")))
                {
                    third.World.Input.Set("Key.D", 1);
                    Wait(() => third.Link.Snapshots >= 12, red, blue, first, second, third);
                    Check(third.Link.LocalSlot == 2 && red.Link.Connections == 2 && blue.Link.Connections == 1);
                    Check(third.Link.LastAcknowledged > 0 && third.World.Find<GameObject>(beacon.Id)!.Transform.Position.X == 41);
                    if (i == 0)
                    {
                        using var full = new Game(saved, FileFor("red"));
                        Reject<IOException>(() => Wait(() => full.Link.Snapshots != 0, red, blue, first, second, third, full));
                        Check(full.Link.LocalSlot == 0 && red.Link.Connections == 2);
                    }
                }
                Wait(() => red.Link.Connections == 1, red, blue, first, second);
            }
            Check(first.Link.Snapshots > 72 && second.Link.Snapshots > 72 && relay.Matches == 10);
            Console.WriteLine($"[Rooms] {relay.Matches} pairs, {red.Link.Snapshots + blue.Link.Snapshots} snapshots across two rooms");
        }
        Wait(() => red.Link.Connections + blue.Link.Connections == 0 && relay.Connections == 2, red, blue);
        using (var unfinished = new TcpClient())
        {
            unfinished.Connect(endpoint);
            Wait(() => relay.Connections == 3);
            relay.Dispose();
            Check(relay.Completion.IsCompletedSuccessfully && relay.Waiting == 0 && relay.Connections == 0);
        }
        using var restarted = new RoomRelay(endpoint);
        Wait(() => restarted.Waiting == 2, red, blue);
        using (var next = new Game(saved, FileFor("red")))
        {
            Wait(() => next.Link.Snapshots >= 12, red, next);
            Check(restarted.Matches == 1 && next.Link.LocalSlot == 1);
            restarted.Dispose();
            Reject<IOException>(() => Wait(() => false, next));
            Check(restarted.Connections == 0);
        }
    }
}
