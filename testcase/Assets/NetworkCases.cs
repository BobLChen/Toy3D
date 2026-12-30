using System.Net;
using System.Numerics;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Core;
using Toy3D.Core.Geometry;
using Toy3D.Scenes;
using static Tests;

internal static class NetworkCases
{
    public static void Run() => Run(false);
    public static void Secure() => Run(true);

    private static void Run(bool secure)
    {
        using var temp = new TestDirectory();
        var project = StarterProject.Create(temp.Root);
        var builder = new ProjectBuilder(project);
        string? invite = secure ? Path.Combine(temp.Root, "join.toyinvite") : null;
        string[] excludedExtensions = ["toyinvite", "TOYACCOUNT", "toylobby", "toyprofile", "toylive", "rdc"];
        foreach (var extension in excludedExtensions) File.WriteAllText(Path.Combine(project.Sources, "ignored." + extension), "{}");
        using var prefab = new SceneWorld();
        var root = prefab.CreateMesh(Primitive.Sphere);
        prefab.Add<NetworkTransform>(root).SmoothingSeconds = 0;
        prefab.CreateMesh(Primitive.Cube, root.Get<MeshRenderer>()!.Material, root).Name = "Indicator";
        var path = Path.Combine(project.Sources, "Token.prefab");
        prefab.SavePrefab(root, path);
        var game = Path.Combine(temp.Root, "Game");
        builder.Cook(game);
        foreach (var extension in excludedExtensions)
        {
            Check(!File.Exists(Path.Combine(project.Sources, "ignored." + extension + ".meta")));
            Check(!Directory.EnumerateFiles(game, "*." + extension, SearchOption.AllDirectories).Any());
        }
        using var assets = new AssetManager(new ProjectPaths(game), 0);
        var token = assets.Catalog["Token.prefab"].Id;
        using var server = new SceneWorld();
        for (int slot = 1; slot <= 3; slot++)
        {
            var node = server.Create("Remote");
            server.Add<CharacterMotor>(node).Layers = 0;
            server.Add<NetworkTransform>(node).PlayerSlot = slot;
        }
        var original = server.Serialize();
        using var host = Multiplayer.Host(server, new(IPAddress.Loopback, 0), invite);
        using var simulation = new EngineHost();
        Reject<InvalidOperationException>(() => host.Spawn(token, Transform3.Identity));
        simulation.Add(new SceneSimulation(server, assets, host));
        simulation.Start();
        Check(server.Network == host);
        Reject<InvalidDataException>(() => host.Spawn(Guid.Empty, Transform3.Identity));
        Reject<ArgumentException>(() => host.Spawn(token, default));
        var pose = new Transform3(new(7, 1, -3), Quaternion.Identity, new(2, 3, 4));
        var item = server.Network!.Spawn(token, pose);
        uint id = item.Get<NetworkTransform>()!.SpawnId;
        Check(id != 0 && host.FindSpawn(id) == item && host.SpawnedCount == 1);

        using var client = SceneWorld.Deserialize(original);
        using var link = Multiplayer.Connect(client, host.Endpoint, invite);
        using var view = new EngineHost();
        view.Add(new SceneSimulation(client, assets, link));
        view.Start();
        Reject<InvalidOperationException>(() => link.Spawn(token, pose));
        WaitFor(() => link.FindSpawn(id) != null);
        var copy = link.FindSpawn(id)!;
        Check(copy != null && copy.Id != item.Id && copy.Transform.Local == pose);
        Check(client.Nodes.Single(n => n.Parent == copy).Get<MeshRenderer>()!.Material == copy!.Get<MeshRenderer>()!.Material);
        Reject<InvalidOperationException>(() => link.Despawn(copy!));
        Reject<ArgumentException>(() => host.Despawn(copy!));
        item.Transform.Position = new(-7, 3, -5);
        item.Active = false;
        Pump(18);
        Check(!copy!.Active && copy.Transform.Position == item.Transform.Position);
        using var joined = SceneWorld.Deserialize(original);
        using var late = Multiplayer.Connect(joined, host.Endpoint, invite);
        using var extra = new EngineHost();
        extra.Add(new SceneSimulation(joined, assets, late));
        extra.Start();
        WaitFor(() => late.FindSpawn(id) != null, extra);
        Check(host.Connections == 2 && late.FindSpawn(id) is { Active: false } hidden && hidden.Transform.Local == item.Transform.Local);

        host.Despawn(item);
        var nodes = new GameObject[Multiplayer.MaxSpawned];
        for (int i = 0; i < nodes.Length; i++)
            nodes[i] = host.Spawn(token, pose with { Position = new(i, 0, 0) });
        Reject<InvalidOperationException>(() => host.Spawn(token, pose));
        WaitFor(() => link.SpawnedCount == nodes.Length && late.SpawnedCount == nodes.Length, extra);
        Check(!copy.IsAlive && late.FindSpawn(id) == null && host.FindSpawn(id) == null);
        Check(link.SpawnedCount == nodes.Length && late.SpawnedCount == nodes.Length);
        foreach (var node in nodes)
        {
            uint net = node.Get<NetworkTransform>()!.SpawnId;
            Check(link.FindSpawn(net)!.Transform.Local == node.Transform.Local && late.FindSpawn(net)!.Transform.Local == node.Transform.Local);
        }
        for (int i = 0; i < nodes.Length; i++)
            if (i % 2 == 0) host.Despawn(nodes[i]); else server.Delete(nodes[i]);
        WaitFor(() => link.SpawnedCount == 0 && late.SpawnedCount == 0, extra);
        foreach (var world in new[] { server, joined, client })
            Check(world.Network!.SpawnedCount == 0 && world.Nodes.Count == 3 && !world.Materials.Any());
        Check(assets.ResidentBytes == 0);

        // Change the local prefab while retaining its asset ID. The original game keeps its own cooked catalogue.
        root.Name = "Different version";
        prefab.SavePrefab(root, path);
        builder.Build();
        using var mismatch = new AssetManager(project);
        Check(mismatch.Catalog[token].Revision != assets.Catalog[token].Revision);
        using var foreign = SceneWorld.Deserialize(original);
        using var connection = Multiplayer.Connect(foreign, host.Endpoint, invite);
        using var other = new EngineHost();
        other.Add(new SceneSimulation(foreign, mismatch, connection));
        other.Start();
        Reject<IOException>(() => WaitFor(() => connection.Snapshots != 0, extra, other));
        Check(connection.Snapshots == 0 && host.Connections == 2 && foreign.Nodes.Count == 3);
        host.Spawn(token, pose);
        WaitFor(() => link.SpawnedCount == 1 && late.SpawnedCount == 1, extra);
        Check(host.SpawnedCount == 1 && link.SpawnedCount == 1 && late.SpawnedCount == 1);
        view.Dispose();
        simulation.Dispose();
        Check(server.Network == null && client.Network == null && client.Nodes.Count == 3 && server.Nodes.Count == 3);

        void WaitFor(Func<bool> condition, EngineHost? second = null, EngineHost? third = null)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!condition() && watch.ElapsedMilliseconds < 6000) Pump(3, second, third);
            Check(condition());
        }

        void Pump(int count, EngineHost? second = null, EngineHost? third = null)
        {
            const double dt = 1.0 / 60;
            for (int i = 0; i < count; i++)
            {
                view.Tick(dt);
                second?.Tick(dt);
                third?.Tick(dt);
                simulation.Tick(dt);
                if (i % 3 == 0) Thread.Sleep(1);
            }
        }
    }
}
