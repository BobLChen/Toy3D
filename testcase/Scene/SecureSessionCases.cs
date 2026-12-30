using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class SecureSessionCases
{
    public static void Run()
    {
        const double dt = 1.0 / 60;
        using var directory = new TestDirectory();
        string PathFor(string name) => Path.Combine(directory.Root, name + ".toyinvite");
        using var server = new SceneWorld();
        server.Settings.Gravity = default;
        var player = server.Create("Guest");
        server.Add<CharacterMotor>(player).Layers = 0;
        server.Add<NetworkTransform>(player).PlayerSlot = 1;
        byte[] saved = server.Serialize();
        var endpoint = new IPEndPoint(IPAddress.Loopback, 0);
        string file = PathFor("match");
        using var listener = Multiplayer.Host(server, endpoint, file);
        Check(listener.Secure && File.Exists(file));
        var contents = File.ReadAllBytes(file);
        Reject<IOException>(() => Multiplayer.Host(server, endpoint, file));
        Check(contents.SequenceEqual(File.ReadAllBytes(file)));
        Reject<InvalidDataException>(() => Multiplayer.Host(server, endpoint, file + ".txt"));
        File.WriteAllText(PathFor("invalid"), "{}");
        Reject<InvalidDataException>(() => Multiplayer.Connect(server, listener.Endpoint, PathFor("invalid")));
        File.WriteAllBytes(PathFor("large"), new byte[8193]);
        Reject<InvalidDataException>(() => Multiplayer.Connect(server, listener.Endpoint, PathFor("large")));
        using var host = new EngineHost();
        host.Add(new SceneSimulation(server, network: listener));
        host.Start();
        using var waiting = new TcpClient();
        waiting.Connect(listener.Endpoint);
        host.Tick(dt);
        Check(listener.Connections == 0);

        void Deny(string? invitation)
        {
            using var copy = SceneWorld.Deserialize(saved);
            using var connection = Multiplayer.Connect(copy, listener.Endpoint, invitation);
            using var client = new EngineHost();
            client.Add(new SceneSimulation(copy, network: connection));
            client.Start();
            bool failed = false;
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 7000)
            {
                host.Tick(dt);
                try { client.Tick(dt); }
                catch (IOException) { failed = true; break; }
                Thread.Sleep(2);
            }
            Check(failed && listener.Connections == 0 && connection.LocalSlot == 0 && connection.Snapshots == 0);
        }

        using (var other = SceneWorld.Deserialize(saved))
        using (Multiplayer.Host(other, endpoint, PathFor("unrelated"))) Deny(PathFor("unrelated"));
        var wrong = JsonNode.Parse(contents)!;
        wrong["Ticket"] = Convert.ToBase64String(new byte[32]);
        File.WriteAllText(PathFor("wrong-ticket"), wrong.ToJsonString());
        Deny(PathFor("wrong-ticket"));
        Deny(null);
        Check(listener.Snapshots == 0);
        Console.WriteLine("[TLS] Unrelated certificate, wrong ticket and plain TCP refused");

        for (int session = 0; session < 6; session++)
        {
            using var view = SceneWorld.Deserialize(saved);
            using var client = new EngineHost();
            using var link = Multiplayer.Connect(view, listener.Endpoint, file);
            client.Add(new SceneSimulation(view, network: link));
            client.Start();
            view.Input.Set("Key.D", 1);
            var before = player.Transform.Position.X;
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 5000 && link.Snapshots < 24)
            {
                host.Tick(dt);
                client.Tick(dt);
                Thread.Sleep(2);
            }
            Check(link.Secure && listener.Connections == 1 && link.Connections == 1);
            Check(link.LocalSlot == 1 && link.Snapshots >= 24 && player.Transform.Position.X > before + 1);
            Check(view.Find<GameObject>(player.Id)!.Transform.Position.X > before);
            client.Dispose();
            link.Dispose();
            for (int i = 0; i < 500 && listener.Connections != 0; i++) { host.Tick(dt); Thread.Sleep(2); }
            Check(listener.Connections == 0);
        }
        Console.WriteLine($"[TLS] 6 sessions · {listener.Snapshots} snapshots · no reserved slot before authentication");
    }
}
