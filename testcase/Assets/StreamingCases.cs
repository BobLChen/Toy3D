using System.Diagnostics;
using System.Numerics;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class StreamingCases
{
    public static void Run()
    {
        using var temp = new TestDirectory();
        var paths = ProjectPaths.Create(temp.Root, "Streaming district");
        var build = new ProjectBuilder(paths);
        using var source = new SceneWorld();
        var tile = source.CreateMesh(Primitive.Cube);
        tile.Name = "Courtyard";
        source.Add<Collider>(tile);
        var lamp = source.CreateMesh(Primitive.Sphere, tile.Get<MeshRenderer>()!.Material, tile);
        source.Add<LocalLight>(lamp);
        lamp.Transform.Position = Vector3.UnitY;
        source.SavePrefab(tile, Path.Combine(paths.Sources, "Tile.prefab"));
        source.Add<CharacterMotor>(lamp);
        source.SavePrefab(tile, Path.Combine(paths.Sources, "Actor.prefab"));
        var catalog = build.Build().Catalog;
        var id = catalog["Tile.prefab"].Id;
        using var original = new SceneWorld();
        var camera = original.Create("Observer");
        original.Settings.MainCamera = original.Add<Camera>(camera);
        var marker = original.Create("Block");
        marker.Transform.Position = new(20, 0, 0);
        var authored = original.Add<StreamingCell>(marker);
        authored.Prefab = id;
        authored.LoadDistance = 4;
        authored.UnloadMargin = 2;
        var scene = Path.Combine(paths.Sources, "Main.toy3d");
        original.Save(scene);
        paths.Configure(paths.Settings with { StartupScene = "Main.toy3d" });
        string cooked = Path.Combine(temp.Root, "Runtime");
        build.Cook(cooked);
        var player = new ProjectPaths(cooked);
        using var assets = new AssetManager(player, 0);
        Check(!Directory.Exists(player.Sources) && assets.Catalog["Main.toy3d"].Dependencies.SequenceEqual([id]));
        SceneWorld Open()
        {
            using var lease = assets.Acquire(assets.Catalog["Main.toy3d"].Id);
            return SceneWorld.Deserialize(lease.Value);
        }
        using var world = Open();
        using var host = new EngineHost();
        var session = new GameSession(world, assets, player, temp.Root);
        host.Add(session);
        host.Start();
        var manager = world.Streaming;
        var cell = world.Find<StreamingCell>(authored.Id)!;
        var observer = world.Settings.MainCamera!.Node;
        void Tick() => host.Tick(1.0 / 60);
        void Until(Func<bool> ready)
        {
            var start = Stopwatch.StartNew();
            while (!ready() && start.Elapsed.TotalSeconds < 5)
            {
                Tick();
                Thread.Sleep(1);
            }
            if (!ready()) throw new InvalidOperationException("Timed out waiting for cell. " + cell.Error);
        }
        Tick();
        Check(manager.Count == 1 && manager.Loaded == 0 && manager.Pending == 0 && assets.ResidentBytes == 0);
        var away = world.Create("Cut");
        var cameraTrack = world.Add<Timeline>(away);
        cameraTrack.PlayOnStart = false;
        var remote = world.Add<Camera>(away);
        away.Transform.Position = marker.Transform.Position;
        cameraTrack.SetCut(1, remote);
        Tick();
        cameraTrack.Seek(1);
        Until(() => cell.State == CellState.Loaded);
        Check(world.Settings.MainCamera!.Node == observer && world.ActiveCamera == remote && manager.Loaded == 1);
        cameraTrack.Seek(0);
        Until(() => cell.State == CellState.Unloaded);
        Check(world.ActiveCamera?.Node == observer && manager.Loaded == 0);
        world.Delete(away);
        Tick();
        for (int i = 0; i < 24; i++)
        {
            observer.Transform.Position = new(16, 100, 0);
            var before = world.Serialize();
            Until(() => cell.State == CellState.Loaded);
            Tick();
            var root = cell.Instance!;
            Check(root.Parent == cell.Node && root.World.Translation == marker.World.Translation);
            Check(world.Nodes.Count == 4 && world.Materials.Count() == 1 && world.Physics.ActorCount == 1);
            Check(world.Physics.Raycast(new(20, 3, 0), -Vector3.UnitY, 10, out var hit) && hit.Collider.Node == root);
            Check(world.Serialize().SequenceEqual(before));
            if (i == 0)
            {
                session.Save(1);
                world.Save(Path.Combine(temp.Root, "snapshot.toy3d"));
                Check(File.ReadAllBytes(Path.Combine(temp.Root, "snapshot.toy3d")).SequenceEqual(before));
            }
            observer.Transform.Position = new(14, 100, 0);
            Tick();
            Check(cell.Instance == root && root.IsAlive);
            observer.Transform.Position = new(13.99f, 0, 0);
            Tick();
            Tick();
            Check(!root.IsAlive && manager.Loaded == 0 && world.Physics.ActorCount == 0 && !world.Materials.Any());
            Check(world.Nodes.Count == 2 && manager.Pending == 0 && assets.ResidentBytes == 0);
        }

        observer.Transform.Position = new(20, 25, 0);
        cell.Planar = false;
        Tick();
        Check(cell.State == CellState.Unloaded);
        cell.Observer = cell.Node;
        cell.Prefab = assets.Catalog["Actor.prefab"].Id;
        Until(() => cell.State == CellState.Failed);
        Check(cell.Error != null && world.Nodes.Count == 2 && assets.ResidentBytes == 0);
        cell.Prefab = Guid.NewGuid();
        Tick();
        Check(cell.State == CellState.Failed);
        cell.Prefab = id;
        Until(() => cell.State == CellState.Loaded);
        cell.Enabled = false;
        Tick();
        Check(world.Nodes.Count == 2 && manager.Count == 0 && manager.Loaded == 0);

        var cells = new List<StreamingCell>();
        for (int i = 0; i < 32; i++)
        {
            var node = world.Create($"District {i}");
            node.Transform.Position = new(i * 2, 0, 0);
            var district = world.Add<StreamingCell>(node);
            district.Prefab = id;
            cells.Add(district);
        }
        Tick();
        Check(manager.Pending == SceneStreaming.MaxPending && cells[10].State == CellState.Loading &&
            cells[31].State == CellState.Queued);
        int previous = 0;
        Until(() =>
        {
            if (manager.Loaded > previous + 1 || manager.Pending > SceneStreaming.MaxPending)
                throw new InvalidOperationException("Cell budget exceeded.");
            previous = manager.Loaded;
            return previous == cells.Count;
        });
        Tick();
        Check(world.Physics.ActorCount == cells.Count && world.Materials.Count() == cells.Count);
        world.Delete(cells[4].Node);
        Tick();
        Check(manager.Loaded == 31 && manager.Count == 31);
        for (int i = 0; i < 32; i++)
        {
            observer.Transform.Position = i % 2 == 0 ? new(2000, 0, 0) : Vector3.Zero;
            Tick();
            Check(manager.Pending <= SceneStreaming.MaxPending);
        }
        observer.Transform.Position = new(2000, 0, 0);
        Until(() => manager.Pending == 0);
        Tick();
        Check(manager.Loaded == 0 && assets.ResidentBytes == 0 && !world.Materials.Any());

        session.Load(1);
        Until(() => session.World != world && session.World.Streaming.Loaded == 1);
        Tick();
        Check(session.World.Nodes.Count == 4 && session.World.Physics.ActorCount == 1);
        Check(session.World.Find<StreamingCell>(authored.Id)!.Instance?.Name == "Courtyard");

        // Stop while a worker is inside OpenRead. It must never attach the late result or keep a cache lease.
        using var gate = new DelayedStore(new ProjectAssetStore(player));
        using var delayed = new AssetManager(assets.Catalog, gate);
        using var transient = Open();
        using var engine = new EngineHost();
        transient.Settings.MainCamera!.Node.Transform.Position = new(20, 0, 0);
        engine.Add(new SceneSimulation(transient, delayed));
        engine.Start();
        engine.Tick(0);
        try
        {
            Check(gate.Entered.Wait(3000));
            // The worker remains blocked while the observer crosses the
            // boundary. A returning observer must reuse that exact read.
            var moving = transient.Settings.MainCamera.Node;
            var pending = transient.Find<StreamingCell>(authored.Id)!;
            for (int i = 0; i < 32; i++)
            {
                moving.Transform.Position = Vector3.Zero;
                engine.Tick(1.0 / 60);
                Check(pending.State == CellState.Unloaded && transient.Streaming.Pending == 1);
                moving.Transform.Position = marker.Transform.Position;
                engine.Tick(1.0 / 60);
                Check(pending.State == CellState.Loading && transient.Streaming.Pending == 1);
            }
            pending.Prefab = assets.Catalog["Actor.prefab"].Id;
            engine.Tick(1.0 / 60);
            Check(transient.Streaming.Pending == 2);
            pending.Prefab = id;
            engine.Tick(1.0 / 60);
            Check(transient.Streaming.Pending == 2);
            engine.Dispose();
            Check(transient.Streaming.Pending == 0 && transient.Nodes.Count == 2);
        }
        finally { gate.Continue.Set(); }
        Check(SpinWait.SpinUntil(() => delayed.ResidentCount == 0 && delayed.ResidentBytes == 0, 3000));
        authored.LoadDistance = float.NaN;
        Reject<InvalidDataException>(() => original.Serialize());
        authored.LoadDistance = 1;
        authored.Prefab = Guid.NewGuid();
        original.Save(scene);
        Reject<InvalidDataException>(() => build.Build());
    }

    private sealed class DelayedStore(IAssetStore source) : IAssetStore, IDisposable
    {
        public readonly ManualResetEventSlim Entered = new(), Continue = new();

        public Stream OpenRead(AssetRecord record)
        {
            Entered.Set();
            if (!Continue.Wait(5000)) throw new IOException("Worker timeout.");
            return source.OpenRead(record);
        }

        public void Dispose() { Entered.Dispose(); Continue.Dispose(); }
    }
}
