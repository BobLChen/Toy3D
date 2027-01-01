using System.Diagnostics;
using System.Numerics;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Core;
using Toy3D.Core.Reflection;
using Toy3D.Scenes;
using static Tests;

internal static class StreamingCases
{
    [EngineType("MaterialLink")]
    private sealed class MaterialLink : ScriptComponent
    {
        [EngineProperty] public Material? Surface { get; set; }
        [EngineProperty] public Material?[] Choices { get; set; } = [];
        [EngineProperty(Transient = true)] public Material? Preview { get; set; }
        public override bool Equals(object? obj) => obj is MaterialLink;
        public override int GetHashCode() => 0;
    }

    private static void VerifySnapshot(SceneWorld world, GameObject root, GameObject observer)
    {
        world.Schema.Types.Register<MaterialLink>();
        var local = world.Add<MaterialLink>(root);
        var link = world.Add<MaterialLink>(observer);
        var material = root.Get<MeshRenderer>()!.Material!;
        link.Preview = material;
        SceneWorld Read() => SceneWorld.Deserialize(world.Serialize(), world.Schema);
        using (var snapshot = Read())
        {
            Check(snapshot.Find<MaterialLink>(local.Id) == null && snapshot.Find<GameObject>(root.Id) == null);
            Check(snapshot.Find<MaterialLink>(link.Id) != null && !snapshot.Materials.Any());
        }
        link.Surface = material;
        using (var snapshot = Read())
            Check(snapshot.Find<MaterialLink>(link.Id)?.Surface?.Id == material.Id && snapshot.Materials.Single().Id == material.Id);
        link.Surface = null;
        link.Choices = [material, null, material];
        using (var snapshot = Read())
        {
            var saved = snapshot.Materials.Single();
            Check(snapshot.Find<MaterialLink>(link.Id)!.Choices.SequenceEqual([saved, null, saved]));
        }
        world.Remove(local);
        world.Remove(link);
        Check(material.IsAlive);

        // An authored material is still part of the scene if only a temporary renderer uses it.
        var authored = world.CreateMaterial("Palette");
        var renderer = root.Get<MeshRenderer>()!;
        renderer.Material = authored;
        using (var snapshot = Read())
            Check(snapshot.Materials.Single().Id == authored.Id);
        renderer.Material = material;
        world.DeleteMaterial(authored);
    }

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
                VerifySnapshot(world, root, observer);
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
        LargeDistrict(assets, id);
        StopOrder(assets, id);
        authored.LoadDistance = float.NaN;
        Reject<InvalidDataException>(() => original.Serialize());
        authored.LoadDistance = 1;
        authored.Prefab = Guid.NewGuid();
        original.Save(scene);
        Reject<InvalidDataException>(() => build.Build());
    }

    [EngineType("StreamingStopProbe")]
    private sealed class StopProbe : ScriptComponent
    {
        public Action? Stopping;
        public override void Stop() => Stopping?.Invoke();
    }

    private static void StopOrder(AssetManager assets, Guid id)
    {
        using var lease = assets.Acquire(id);
        var schema = new SceneSchema();
        schema.Types.Register<StopProbe>();
        foreach (bool shutdown in new[] { false, true })
        {
            using var world = new SceneWorld(schema);
            var observer = world.Create("Observer");
            StreamingCell Add()
            {
                var cell = world.Add<StreamingCell>(world.Create("Marker"));
                cell.Prefab = id;
                cell.Observer = observer;
                return cell;
            }
            var a = Add();
            var b = Add();
            var probe = world.Add<StopProbe>(world.Create("Probe"));
            var c = Add();
            var d = Add();
            using var host = new EngineHost();
            host.Add(new SceneSimulation(world, assets));
            host.Start();
            for (int i = 0; i < 5; i++) host.Tick(0);
            Check(world.Streaming.Loaded == 4);
            int stops = 0;
            probe.Stopping = () =>
            {
                stops++;
                Check(a.Instance is { IsAlive: true } && b.Instance is { IsAlive: true });
                Check(c.Instance == null && d.Instance == null && world.Streaming.Loaded == 2);
                Check(world.Materials.Count() == 2);
            };
            if (shutdown) host.Dispose();
            else
            {
                a.Enabled = b.Enabled = c.Enabled = d.Enabled = probe.Enabled = false;
                host.Tick(0);
            }
            Check(stops == 1 && world.Streaming.Count == 0 && world.Streaming.Loaded == 0 && !world.Materials.Any());
            if (shutdown) continue;

            a.Enabled = b.Enabled = true;
            for (int i = 0; i < 3; i++) host.Tick(0);
            Check(world.Streaming.Loaded == 2);
            world.Reparent(a.Node, b.Instance!, false);
            b.Enabled = false;
            host.Tick(0);
            Check(!a.IsAlive && a.Instance == null && b.Instance == null && !world.Materials.Any());
            Check(world.Streaming.Count == 0 && world.Streaming.Loaded == 0);
        }
    }

    private static void LargeDistrict(AssetManager assets, Guid id)
    {
        const int count = 16384, frames = 32;
        using var lease = assets.Acquire(id);
        using var world = new SceneWorld();
        var observer = world.Create("Observer");
        var link = world.Add<StreamingCell>(world.Create("Reference"));
        link.Enabled = false;
        var cells = new StreamingCell[count];
        for (int i = 0; i < count; i++)
        {
            int distance = (i * 6997 + 917) & (count - 1);
            var node = world.Create("Marker");
            node.Transform.Position = new(distance, 0, 0);
            var cell = cells[distance] = world.Add<StreamingCell>(node);
            cell.Prefab = id;
            cell.Observer = observer;
            cell.LoadDistance = count;
        }
        using var host = new EngineHost();
        host.Add(new SceneSimulation(world, assets));
        host.Start();
        host.Tick(0);
        var manager = world.Streaming;
        Check(manager.Count == count && manager.Pending == SceneStreaming.MaxPending);
        for (int i = 0; i < count; i++) Check(cells[i].State == (i < manager.Pending ? CellState.Loading : CellState.Queued));
        host.Tick(0);
        var first = cells[0].Instance!;
        var material = first.Get<MeshRenderer>()!.Material!;
        var tint = material.Tint;
        first.Transform.Position = new(9, 8, 7);
        material.Tint = Vector4.Zero;
        host.Tick(0);
        var second = cells[1].Instance!;
        var other = second.Get<MeshRenderer>()!.Material!;
        Check(first.Id != second.Id && second.Parent == cells[1].Node && second.Transform.Position == Vector3.Zero);
        Check(first.Children[0].Get<MeshRenderer>()!.Material == material && second.Children[0].Get<MeshRenderer>()!.Material == other);
        Check(material != other && other.Tint == tint && other.Tint != material.Tint);
        host.Tick(0);
        long bytes = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        for (int i = 0; i < frames; i++) host.Tick(0);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds / frames;
        bytes = (GC.GetAllocatedBytesForCurrentThread() - bytes) / frames;
        Check(manager.Loaded == frames + 3 && manager.Pending == SceneStreaming.MaxPending);
        for (int i = 0; i < count; i++)
            Check(cells[i].State == (i < manager.Loaded ? CellState.Loaded :
                i < manager.Loaded + manager.Pending ? CellState.Loading : CellState.Queued));
        link.Observer = first.Children[0];
        observer.Transform.Position = new(count * 3, 0, 0);
        var jit = System.Runtime.JitInfo.GetCompilationTime(currentThread: true);
        var pauses = GC.GetTotalPauseDuration();
        long before = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        host.Tick(0);
        var unload = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long retired = GC.GetAllocatedBytesForCurrentThread() - before;
        jit = System.Runtime.JitInfo.GetCompilationTime(currentThread: true) - jit;
        pauses = GC.GetTotalPauseDuration() - pauses;
        Console.WriteLine($"[Teleport] unload {frames + 3} instances, {unload:F2} ms, {retired} B, " +
            $"thread JIT {jit.TotalMilliseconds:F2} ms, GC pause {pauses.TotalMilliseconds:F2} ms");
        Check(manager.Pending == 0 && manager.Loaded == 0 && !world.Materials.Any() && link.Observer == null);
        Check(cells.All(cell => cell.State == CellState.Unloaded && cell.Instance == null));
        Check(!first.IsAlive && !second.IsAlive && !material.IsAlive && !other.IsAlive);
        double repeated = 0;
        for (int cycle = 0; cycle < 3; cycle++)
        {
            observer.Transform.Position = new(cycle * 3072, 0, 0);
            for (int i = 0; i < frames + 4; i++) host.Tick(0);
            Check(manager.Loaded == frames + 3 && cells[cycle * 3072].Instance != null);
            observer.Transform.Position = new(count * 3, 0, 0);
            before = GC.GetAllocatedBytesForCurrentThread();
            start = Stopwatch.GetTimestamp();
            host.Tick(0);
            repeated += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Check(GC.GetAllocatedBytesForCurrentThread() - before < 65536);
            Check(manager.Loaded == 0 && manager.Pending == 0 && !world.Materials.Any() && world.Nodes.Count == count + 2);
        }
        Console.WriteLine($"[Teleport] repeat unload {repeated / 3:F2} ms");
        for (int i = 0; i < count; i += 2) cells[i].Enabled = false;
        start = Stopwatch.GetTimestamp();
        host.Tick(0);
        var detach = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Check(manager.Count == count / 2);
        for (int i = 0; i < count; i += 2) cells[i].Enabled = true;
        host.Tick(0);
        Check(manager.Count == count);
        // The surviving odd distances were registered first. Re-enabled cells
        // append in scene order and must not jump ahead when all distances tie.
        foreach (var cell in cells) cell.Node.Transform.Position = Vector3.Zero;
        observer.Transform.Position = Vector3.Zero;
        host.Tick(0);
        for (int i = 0; i < SceneStreaming.MaxPending; i++)
            Check(cells[(2 * i * 6997 + 917) & (count - 1)].State == CellState.Loading);
        host.Tick(0);
        Check(cells[917].State == CellState.Loaded && manager.Loaded == 1 && manager.Pending == SceneStreaming.MaxPending);
        for (int i = 0; i < frames + 2; i++) host.Tick(0);
        Check(manager.Loaded == frames + 3);
        foreach (var cell in cells) cell.Enabled = false;
        before = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        host.Tick(0);
        double disable = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long disabledBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(manager.Loaded == 0 && manager.Pending == 0 && manager.Count == 0);
        Check(!world.Materials.Any() && cells.All(c => c.State == CellState.Unloaded && c.Instance == null));
        foreach (var cell in cells) cell.Enabled = true;
        for (int i = 0; i < frames + 4; i++) host.Tick(0);
        Check(manager.Loaded == frames + 3);
        before = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        host.Dispose();
        var stop = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long stopBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Stream stop] {frames + 3} instances, disable {disable:F2} ms {disabledBytes} B, stop {stop:F2} ms {stopBytes} B");
        Check(!world.Materials.Any() && world.Nodes.Count == count + 2);
        Check(manager.Count == 0 && manager.Loaded == 0 && manager.Pending == 0);
        Console.WriteLine($"[District] {count} cells, {ms:F2} ms and {bytes} B/activation, half disabled {detach:F2} ms, stop {stop:F2} ms");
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
