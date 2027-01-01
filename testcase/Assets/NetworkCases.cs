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

    private sealed class Unavailable(ProjectPaths project) : IAssetStore
    {
        private readonly ProjectAssetStore _source = new(project);
        public Guid Missing;

        public int Reads, Failures;

        public Stream OpenRead(AssetRecord record)
        {
            Reads++;
            if (record.Id != Missing) return _source.OpenRead(record);
            Failures++;
            throw new IOException("Prefab temporarily unavailable.");
        }
    }

    public static void FailedUpdate()
    {
        using var temp = new TestDirectory();
        var project = ProjectPaths.Create(temp.Root, "Replication");
        using var prefab = new SceneWorld();
        var body = prefab.CreateMesh(Primitive.Sphere);
        prefab.Add<NetworkTransform>(body).SmoothingSeconds = 0;
        prefab.SavePrefab(body, Path.Combine(project.Sources, "One.prefab"));
        body.Name = "Two";
        prefab.SavePrefab(body, Path.Combine(project.Sources, "Two.prefab"));
        var catalog = new ProjectBuilder(project).Build().Catalog;
        var store = new Unavailable(project);
        using var assets = new AssetManager(project, 0);
        using var remote = new AssetManager(catalog, store, 0);
        var one = catalog["One.prefab"].Id;
        var two = catalog["Two.prefab"].Id;
        using var server = new SceneWorld();
        var player = server.Create("Player");
        server.Add<CharacterMotor>(player).Enabled = false;
        var network = server.Add<NetworkTransform>(player);
        network.SmoothingSeconds = 0;
        network.PredictMovement = false;
        network.PlayerSlot = 1;
        using var client = SceneWorld.Deserialize(server.Serialize());
        using var host = Multiplayer.Host(server, new(IPAddress.Loopback, 0));
        using var link = Multiplayer.Connect(client, host.Endpoint);
        using var sender = new EngineHost();
        using var receiver = new EngineHost();
        sender.Add(new SceneSimulation(server, assets, host));
        receiver.Add(new SceneSimulation(client, remote, link));
        sender.Start();
        receiver.Start();
        const double step = 1d / 60;
        void PumpUntil(Func<bool> ready)
        {
            var now = System.Diagnostics.Stopwatch.StartNew();
            while (!ready() && now.ElapsedMilliseconds < 4000)
            {
                receiver.Tick(step);
                sender.Tick(step);
                Thread.Sleep(1);
            }
            Check(ready());
        }

        var old = host.Spawn(one, Transform3.Identity);
        uint id = old.Get<NetworkTransform>()!.SpawnId;
        PumpUntil(() => link.FindSpawn(id) != null);
        var local = link.FindSpawn(id)!;
        var surface = client.Materials.Single();
        var start = client.Nodes[0].Transform.Local;
        host.Despawn(old);
        // Add one valid replica before the unavailable one.
        var replacement = host.Spawn(one, Transform3.Identity);
        var other = host.Spawn(two, Transform3.Identity);
        player.Transform.Position = new(17, 3, -1);
        store.Reads = 0;
        store.Missing = two;
        PumpUntil(() => link.DeferredSnapshots > 0);
        long accepted = link.Snapshots;
        ulong acknowledged = link.LastAcknowledged;
        PumpUntil(() => link.DeferredSnapshots >= 3);
        Check(link.ReplicaLoadError == "Prefab temporarily unavailable.");
        Check(store.Failures == link.DeferredSnapshots && store.Reads == store.Failures + 1);
        Check(link.Snapshots == accepted && link.LastAcknowledged == acknowledged);
        Check(link.Statistics.DeferredSnapshots == link.DeferredSnapshots && link.Statistics.Spawned == 1);
        Check(local.IsAlive && link.FindSpawn(id) == local && link.SpawnedCount == 1);
        Check(client.Nodes.Count == 2 && client.Materials.Single() == surface && remote.ResidentCount == 0);
        receiver.Tick(step);
        Check(client.Nodes[0].Transform.Local == start);
        Check(link.Connections == 1);
        store.Missing = default;
        PumpUntil(() => link.SpawnedCount == 2);
        Check(store.Reads == store.Failures + 3);
        Check(link.ReplicaLoadError == null && link.Snapshots > accepted && link.LastAcknowledged > acknowledged);
        Check(!local.IsAlive && !surface.IsAlive && client.Nodes.Count == 3 && client.Materials.Count() == 2);
        Check(link.FindSpawn(replacement.Get<NetworkTransform>()!.SpawnId) != null);
        Check(link.FindSpawn(other.Get<NetworkTransform>()!.SpawnId)?.Name == "Two");
        Check(client.Nodes[0].Transform.Local == player.Transform.Local);

        host.Despawn(replacement);
        host.Despawn(other);
        var actors = new GameObject[Multiplayer.MaxSpawned];
        for (int i = 0; i < actors.Length; i++)
            actors[i] = host.Spawn(one, Transform3.Identity with { Position = new(i, 1, 2) });
        store.Reads = 0;
        long before = GC.GetAllocatedBytesForCurrentThread();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        PumpUntil(() => link.SpawnedCount == actors.Length);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Replicas] {actors.Length} instances, {store.Reads} reads, {allocated} B, {timer.Elapsed.TotalMilliseconds:F2} ms including loopback");
        Check(store.Reads == 1 && remote.ResidentCount == 0);
        var surfaces = new HashSet<Material>();
        foreach (var actor in actors)
        {
            var copy = link.FindSpawn(actor.Get<NetworkTransform>()!.SpawnId)!;
            Check(copy.Transform.Local == actor.Transform.Local);
            var material = copy.Get<MeshRenderer>()!.Material!;
            Check(material.Exposure == 1 && surfaces.Add(material));
            material.Exposure = 2;
            host.Despawn(actor);
        }
        PumpUntil(() => link.SpawnedCount == 0);
        Check(client.Nodes.Count == 1 && !client.Materials.Any() && surfaces.All(m => !m.IsAlive));

        // A newer authoritative snapshot can drop an unavailable type entirely.
        long errors = link.DeferredSnapshots;
        store.Missing = two;
        var transient = host.Spawn(two, Transform3.Identity);
        PumpUntil(() => link.DeferredSnapshots > errors);
        host.Despawn(transient);
        var recovered = host.Spawn(one, Transform3.Identity);
        PumpUntil(() => link.FindSpawn(recovered.Get<NetworkTransform>()!.SpawnId) != null);
        Check(link.ReplicaLoadError == null && client.Materials.Count() == 1 && remote.ResidentCount == 0);
    }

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
        var stats = link.Statistics;
        Check(stats.Secure == secure && stats.Spawned == 1 && stats.SentBytes > 0 && stats.ReceivedBytes > 0);
        Check(host.Statistics.Secure == secure && host.Statistics is { SentBytes: > 0, ReceivedBytes: > 0 });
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
