using System.Diagnostics;
using System.Net;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Scenes;

internal static class DedicatedServer
{
    public static int Lobby(string[] args)
    {
        if (args is not [_, var address, var file, var accounts, ..] ||
            !IPEndPoint.TryParse(address, out var endpoint) || endpoint.Port == 0)
            throw new ArgumentException("Use --lobby IP:port new.toylobby accountsDirectory [--seconds N].");
        int seconds = args[4..] switch
        {
            [] => 0,
            ["--seconds", var n] when int.TryParse(n, out var value) && value is > 0 and <= 86400 => value,
            _ => throw new ArgumentException("Use --seconds 1-86400."),
        };
        using var lobby = new MatchLobby(endpoint, file, accounts);
        using var quit = new CancellationTokenSource();
        void Cancel(object? sender, ConsoleCancelEventArgs e) { e.Cancel = true; quit.Cancel(); }
        Console.CancelKeyPress += Cancel;
        try
        {
            Console.WriteLine($"[Lobby] Listening on {lobby.Endpoint}");
            quit.CancelAfter(TimeSpan.FromSeconds(seconds == 0 ? 86400 : seconds));
            try { lobby.Completion.WaitAsync(quit.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) when (quit.IsCancellationRequested) { }
            Console.WriteLine($"[Lobby] {lobby.Matches} matches");
            return 0;
        }
        finally { Console.CancelKeyPress -= Cancel; }
    }

    public static int Relay(string[] args)
    {
        if (args.Length < 2 || !IPEndPoint.TryParse(args[1], out var endpoint) || endpoint.Port == 0)
            throw new ArgumentException("Choose a game relay IP:port.");
        int seconds = args switch
        {
            [_, _] => 0,
            [_, _, "--seconds", var n] when int.TryParse(n, out var value) && value is > 0 and <= 86400 => value,
            _ => throw new ArgumentException("Use --relay IP:port [--seconds N]."),
        };
        using var relay = new RoomRelay(endpoint);
        using var quit = new CancellationTokenSource();
        void Cancel(object? sender, ConsoleCancelEventArgs e) { e.Cancel = true; quit.Cancel(); }
        Console.CancelKeyPress += Cancel;
        try
        {
            Console.WriteLine($"[Relay] Listening on {relay.Endpoint}");
            if (seconds > 0) quit.CancelAfter(TimeSpan.FromSeconds(seconds));
            try { relay.Completion.WaitAsync(quit.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) when (quit.IsCancellationRequested) { }
            Console.WriteLine($"[Relay] {relay.Matches} matches");
            return 0;
        }
        finally { Console.CancelKeyPress -= Cancel; }
    }

    public static int Run(ProjectPaths project, IPEndPoint endpoint, string[] args, string? invite, bool room)
    {
        bool rollback = args is ["--rollback", ..];
        if (rollback) args = args[1..];
        long limit = args switch
        {
            [] => long.MaxValue,
            ["--ticks", var n] when long.TryParse(n, out var count) && count > 0 => count,
            _ => throw new ArgumentException("Use --server IP:port [--invite new.toyinvite] [--ticks N] or --server-room IP:port --invite new.toyinvite [--ticks N]."),
        };
        if (rollback && limit > Multiplayer.RollbackServer.MaxTicks)
            throw new ArgumentException($"Specify --rollback --ticks N with 1 to {Multiplayer.RollbackServer.MaxTicks} steps.");
        using var assets = new AssetManager(project);
        using var world = SceneLoading.Startup(project, assets);
        using var network = room ? Multiplayer.HostRoom(world, endpoint, invite!) : Multiplayer.Host(world, endpoint, invite);
        using var host = new EngineHost();
        var round = rollback ? new Multiplayer.RollbackServer(network, (int)limit, assets) : null;
        if (round != null) host.Add(round);
        else host.Add(new SceneSimulation(world, assets, network));
        host.Start();
        Console.WriteLine($"[Server] {project.Settings.Name} · {network.Endpoint} · {(room ? "TLS room" : network.Secure ? "TLS invitation" : "trusted LAN")}");
        using var quit = new CancellationTokenSource();
        void Cancel(object? sender, ConsoleCancelEventArgs e) { e.Cancel = true; quit.Cancel(); }
        Console.CancelKeyPress += Cancel;
        try
        {
            var clock = Stopwatch.StartNew();
            long ticks = 0;
            while (!quit.IsCancellationRequested && ticks < limit)
            {
                double wait = (ticks + 1) / 60.0 - clock.Elapsed.TotalSeconds;
                if (wait > 0) { Thread.Sleep(Math.Max(1, (int)(wait * 1000))); continue; }
                host.Tick(1.0 / 60);
                ticks++;
            }
            if (round != null)
                Console.WriteLine($"[Rollback] {round.Corrections} corrections · {round.ReplayedTicks} replayed steps · {round.Resyncs} resyncs");
            Console.WriteLine($"[Server] {ticks} steps · snapshots {network.Snapshots}");
            CaptureRun.ReportNetwork(network.Statistics);
            return 0;
        }
        finally { Console.CancelKeyPress -= Cancel; }
    }
}
