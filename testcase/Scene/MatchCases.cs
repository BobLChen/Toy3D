using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json.Nodes;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class MatchCases
{
    private static void Wait(Func<bool> ready, Action? tick = null)
    {
        long start = Stopwatch.GetTimestamp();
        while (!ready() && Stopwatch.GetElapsedTime(start).TotalSeconds < 7)
        {
            tick?.Invoke();
            Thread.Sleep(2);
        }
        Check(ready());
    }

    public static void Run()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var files = new TestDirectory();
        string PathFor(string name) => Path.Combine(files.Root, name);
        string Account(string name) => PathFor(name + ".toyaccount");
        using var initial = new SceneWorld();
        initial.Settings.Gravity = default;
        var node = initial.Create("Runner");
        initial.Add<CharacterMotor>(node).Layers = 0;
        initial.Add<NetworkTransform>(node).PlayerSlot = 1;
        var beacon = initial.Create("Beacon");
        initial.Add<NetworkTransform>(beacon);
        var scene = initial.Serialize();
        using var a = SceneWorld.Deserialize(scene);
        using var b = SceneWorld.Deserialize(scene);
        using var c = SceneWorld.Deserialize(scene);
        using var d = SceneWorld.Deserialize(scene);
        using var other = SceneWorld.Deserialize(scene);
        other.Add<NetworkTransform>(other.Create("Incompatible"));
        foreach (string invalid in new[] { "", "xy", "a b", "abc/xy", ".admin", "alice\n", "abc你", new string('x', 25) })
            Reject<ArgumentException>(() => MatchAccount.Create(invalid, Account("bad")));
        Reject<InvalidDataException>(() => MatchAccount.Create("Alex", PathFor("nope.txt")));
        foreach (string name in new[] { "Alex", "Bee", "Charlie", "Drew", "X_5" })
            MatchAccount.Create(name, Account(name));
        MatchAccount.Create("aLEX", Account("duplicate"));
        Reject<IOException>(() => MatchAccount.Create("Alex", Account("Alex")));
        var bytes = File.ReadAllBytes(Account("Alex"));
        bytes[^1] ^= 1;
        File.WriteAllBytes(Account("broken"), bytes);
        string records = PathFor("players");
        string lobby = PathFor("queue.toylobby");
        var ip = new IPEndPoint(IPAddress.Loopback, 0);
        using var server = new MatchLobby(ip, lobby, records);
        Task<Multiplayer> Join(SceneWorld world, string name, string playlist = "main", CancellationToken cancel = default)
            => Multiplayer.QueueAsync(world, lobby, Account(name), playlist, cancel: cancel);
        Reject<IOException>(() => new MatchLobby(ip, lobby, records));
        Reject<ArgumentException>(() => new MatchLobby(new(IPAddress.Any, 0), lobby, records));
        Reject<InvalidDataException>(() => Join(a, "broken").GetAwaiter().GetResult());
        Reject<ArgumentException>(() => Join(a, "Alex", "ab!").GetAwaiter().GetResult());
        string bad = PathFor("foreign.toylobby");
        using (var second = new MatchLobby(ip, bad, records))
        {
            var entry = JsonNode.Parse(File.ReadAllBytes(bad))!;
            entry["Address"] = server.Endpoint.ToString();
            File.WriteAllText(bad, entry.ToJsonString());
            Reject<AuthenticationException>(() => Multiplayer.QueueAsync(a, bad, Account("Alex")).GetAwaiter().GetResult());
        }
        using (var stop = new CancellationTokenSource())
        {
            var first = Join(a, "Alex");
            Wait(() => server.Waiting == 1 || first.IsCompleted);
            if (first.IsCompleted) first.GetAwaiter().GetResult();
            Reject<UnauthorizedAccessException>(() => Join(b, "Alex").GetAwaiter().GetResult());
            var cross = Join(other, "X_5", cancel: stop.Token);
            var different = Join(c, "Charlie", "other");
            Wait(() => server.Waiting == 3);
            Check(server.Matches == 0 && server.Online == 3);
            stop.Cancel();
            Reject<OperationCanceledException>(() => cross.GetAwaiter().GetResult());
            Wait(() => server.Waiting == 2 && server.Online == 2);
            using var guest = Join(b, "Bee").GetAwaiter().GetResult();
            using var host = first.GetAwaiter().GetResult();
            using var secondGuest = Join(d, "Drew", "other").GetAwaiter().GetResult();
            using var secondHost = different.GetAwaiter().GetResult();
            Check(host.Secure && host.Relayed && host.Server && !guest.Server && guest.Secure && guest.Relayed);
            Check(host.AccountName == "Alex" && host.PartnerName == "Bee" && guest.PartnerName == "Alex");
            Check(secondGuest.PartnerName == "Charlie" && secondHost.PartnerName == "Drew" && secondHost.Server);
            Check(server.Matches == 2 && server.Waiting == 0 && server.Online == 4);
            using var sender = new EngineHost();
            using var receiver = new EngineHost();
            sender.Add(new SceneSimulation(a, network: host));
            receiver.Add(new SceneSimulation(b, network: guest));
            sender.Start();
            receiver.Start();
            a.Find<GameObject>(beacon.Id)!.Transform.Position = new(41, 3, -2);
            b.Input.Set("Key.D", 1);
            Wait(() => guest.Snapshots >= 80, () => { sender.Tick(1.0 / 60); receiver.Tick(1.0 / 60); });
            Check(b.Find<GameObject>(beacon.Id)!.Transform.Position.X == 41 && guest.LocalSlot == 1);
            Check(guest.LastAcknowledged > 0 && host.Connections == 1 && a.Find<GameObject>(node.Id)!.Transform.Position.X > 0);
            Console.WriteLine($"[Match] {guest.Snapshots} snapshots, {guest.LastAcknowledged} acknowledged commands");
            receiver.Dispose();
            guest.Dispose();
            Wait(() => host.MatchEnded, () => sender.Tick(1.0 / 60));
            Check(host.Connections == 0);
        }
        Wait(() => server.Online == 0);
        Check(Directory.GetFiles(records).Length == 5 && Directory.GetFiles(records).All(f => new FileInfo(f).Length == 32));
        var endpoint = server.Endpoint;
        server.Dispose();
        lobby = PathFor("again.toylobby");
        using var restart = new MatchLobby(endpoint, lobby, records);
        Reject<UnauthorizedAccessException>(() => Join(a, "duplicate").GetAwaiter().GetResult());
        var returned = Join(a, "Alex");
        Wait(() => restart.Waiting == 1);
        using var peer = Join(b, "Bee").GetAwaiter().GetResult();
        using var owner = returned.GetAwaiter().GetResult();
        Check(peer.PartnerName == "Alex" && owner.PartnerName == "Bee");
        using var pending = new TcpClient();
        pending.Connect(endpoint);
        restart.Dispose();
        Check(restart.Completion.IsCompletedSuccessfully && restart.Online == 0 && restart.Waiting == 0);
    }
}
