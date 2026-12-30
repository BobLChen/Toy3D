using System.Diagnostics;
using System.Net;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Scenes;

internal static class DedicatedServer
{
    public static int Run(ProjectPaths project, IPEndPoint endpoint, string[] args, string? invite)
    {
        long limit = args switch
        {
            [] => long.MaxValue,
            ["--ticks", var n] when long.TryParse(n, out var count) && count > 0 => count,
            _ => throw new ArgumentException("Use --server IP:port [--invite new.toyinvite] [--ticks N]."),
        };
        using var assets = new AssetManager(project);
        using var world = SceneLoading.Startup(project, assets);
        using var network = Multiplayer.Host(world, endpoint, invite);
        using var host = new EngineHost();
        host.Add(new SceneSimulation(world, assets, network));
        host.Start();
        Console.WriteLine($"[Server] {project.Settings.Name} · {network.Endpoint} · {(network.Secure ? "TLS invitation" : "trusted LAN")}");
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
            Console.WriteLine($"[Server] {ticks} steps · snapshots {network.Snapshots}");
            return 0;
        }
        finally { Console.CancelKeyPress -= Cancel; }
    }
}
