using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Core;
using Toy3D.Core.Reflection;
using Toy3D.Scenes;
using static Tests;

internal static class SaveCases
{
    [EngineType("TransitionFault")]
    private sealed class TransitionFault : ScriptComponent
    {
        [EngineProperty] public bool Fail { get; set; }
        [EngineProperty] public bool RejectDisposal { get; set; }
        public int Presses, FixedPresses;
        [ThreadStatic] public static Action? Creating;
        public Action? Destroying;
        protected override void OnCreated() => Creating?.Invoke();
        public override void Start()
        {
            if (!Fail) return;
            Node.Scene.Input.Configure([new("Broken", "Key.D")]);
            Node.Scene.Input.Pointer = default;
            throw new InvalidDataException("Failed startup");
        }

        public override void Update(in FrameTime time)
        {
            if (Node.Scene.Input.Pressed("Jump")) Presses++;
        }

        public override void FixedUpdate(in FrameTime time)
        {
            if (Node.Scene.Input.Pressed("Jump")) FixedPresses++;
        }

        public override void Stop()
        {
            if (Fail) throw new InvalidOperationException("Failed stop");
        }

        protected override void OnDestroyed()
        {
            Destroying?.Invoke();
            if (RejectDisposal) throw new InvalidOperationException("Failed disposal");
        }
    }

    internal static void Packet(GameSession game, EngineHost engine, AssetRecord scene, string root)
    {
        const int slot = 8, header = 60;
        var world = game.World;
        var group = world.Create("存档");
        for (int i = 0; i < 2048; ++i) world.Create($"Item {i}", group);
        var expected = world.Serialize();
        Check(expected.Length > 1024 * 1024);
        for (int i = 0; i < 3; ++i) game.Save(slot);
        const int count = 5;
        Span<double> times = stackalloc double[count];
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < count; ++i)
        {
            long start = Stopwatch.GetTimestamp();
            game.Save(slot);
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        long bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / count;
        times.Sort();
        Console.WriteLine($"[Save] {expected.Length} B payload, {bytes} B allocated per save, median {times[count / 2]:F2} ms");

        Check(bytes < expected.Length / 8);
        var path = Directory.EnumerateFiles(root, "Slot-8.save", SearchOption.AllDirectories).Single();
        var packet = File.ReadAllBytes(path);
        Check(packet.Length == header + expected.Length + SHA256.HashSizeInBytes);
        Check(packet.AsSpan(0, 8).SequenceEqual("T3DSAVE\0"u8) && BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(8)) == 2);
        Check(new Guid(packet.AsSpan(12, 16)) == scene.Id);
        Check(packet.AsSpan(28, 32).SequenceEqual(Convert.FromHexString(scene.Revision)));
        Check(packet.AsSpan(header, expected.Length).SequenceEqual(expected));
        Check(packet.AsSpan(header + expected.Length).SequenceEqual(SHA256.HashData(packet.AsSpan(0, header + expected.Length))));

        // Workers own the clicked revision even if the next frame changes the scene.
        var save = game.SaveAsync(7, overwrite: false);
        group.Name = "New revision";
        save.GetAwaiter().GetResult();
        Check(!game.Saving && game.HasSave(7));
        Check(File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(path)!, "Slot-7.save")).AsSpan().SequenceEqual(packet));
        Span<double> complete = stackalloc double[count];
        for (int i = 0; i < count; ++i)
        {
            long start = Stopwatch.GetTimestamp();
            var writing = game.SaveAsync(7);
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            writing.GetAwaiter().GetResult();
            complete[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        times.Sort();
        complete.Sort();
        Console.WriteLine($"[Save async] median capture {times[count / 2]:F2} ms, total {complete[count / 2]:F2} ms");
        Reject<IOException>(() => game.SaveAsync(slot, overwrite: false).GetAwaiter().GetResult());
        Check(!game.Saving && File.ReadAllBytes(path).AsSpan().SequenceEqual(packet));

        // A late serialization failure must leave the last good slot and no temporary file.
        var last = world.Nodes[^1];
        last.Name = null!;
        Reject<InvalidDataException>(() => game.Save(slot));
        Reject<InvalidDataException>(() => game.SaveAsync(slot));
        Check(!game.Saving);
        Check(File.ReadAllBytes(path).AsSpan().SequenceEqual(packet));
        Check(!Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "Slot-8.save.*.tmp").Any());
        world.Delete(group);

        // Use a smaller slot immediately after the large one to catch trailing pooled bytes.
        game.Save(9);
        game.Load(slot);
        engine.Tick(0);
        Check(game.World.Serialize().AsSpan().SequenceEqual(expected));
        before = 0;
        for (int i = 0; i < count; ++i)
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            game.Load(slot);
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            before += GC.GetAllocatedBytesForCurrentThread() - allocated;
            engine.Tick(0);
            Check(game.World.Find<GameObject>(group.Id)?.Children.Length == 2048);
        }
        times.Sort();
        Console.WriteLine($"[Load] {expected.Length} B payload, {before / count} B allocated per load, median {times[count / 2]:F2} ms");
        Check(before / count < expected.Length * 5 / 4);
        using (var large = new FileStream(path, FileMode.Create, FileAccess.Write))
            large.SetLength(header + 16 * 1024 * 1024 + SHA256.HashSizeInBytes + 1);
        var active = game.World;
        Reject<InvalidDataException>(() => game.Load(slot));
        Check(!game.Switching && game.World == active);
        game.Load(9);
        engine.Tick(0);
        Check(game.World.Find<GameObject>(group.Id) == null && game.World.Nodes.Count == 1);
    }

    internal static void FailedSwitch(GameSession game, EngineHost host)
    {
        var live = game.World;
        live.Schema.Types.Register<TransitionFault>();
        var observer = live.Add<TransitionFault>(live.Create("In callback"));
        bool attempted = false;
        observer.Destroying = () =>
        {
            attempted = true;
            Reject<InvalidOperationException>(() => host.Tick(0));
            Reject<InvalidOperationException>(host.Dispose);
        };
        live.Delete(observer.Node);
        Check(attempted && host.State == EngineState.Running && live.Session == game);
        var probe = live.Add<TransitionFault>(live.Create("Fault test"));
        probe.Fail = probe.RejectDisposal = true;
        game.Save(2);
        probe.Fail = probe.RejectDisposal = false;
        var input = live.Input;
        input.Reset();
        var bindings = input.Bindings;
        int revision = input.Revision;
        input.Pointer = new(17, 28);
        input.Set("Key.Space", 1);
        input.Set("Key.ControlRight", 1);
        input.Set("Key.ControlRight", 0);
        input.Delta("Mouse.X", 8);
        float delta = input.Axis("LookX");
        Exception? failure = null;
        bool observed = false;
        game.LoadFailed += _ => throw new InvalidOperationException("Broken observer");
        game.LoadFailed += e =>
        {
            failure = e;
            observed = !game.Switching && live.Session == game && game.World == live &&
                input.Pressed("Jump", 2) && input.Released("Jump", 2) && input.Axis("LookX") == delta;
        };
        Task.Run(() =>
        {
            Reject<InvalidOperationException>(() => game.Load(2));
            Reject<InvalidOperationException>(() => game.Save(2));
            Reject<InvalidOperationException>(() => game.OpenScene("Second.toy3d"));
        }).GetAwaiter().GetResult();
        Check(!game.Switching && !game.Saving);
        int activations = 0;
        TransitionFault.Creating = () =>
        {
            ++activations;
            Check(game.Switching && host.State == EngineState.Running);
            Reject<InvalidOperationException>(() => game.OpenScene("Second.toy3d"));
            Reject<InvalidOperationException>(() => game.Save(2));
            Reject<InvalidOperationException>(game.Stop);
            Reject<InvalidOperationException>(host.Dispose);
            Reject<InvalidOperationException>(() => host.Tick(0));
        };
        try { game.Load(2); }
        finally { TransitionFault.Creating = null; }
        Check(activations == 1 && game.Switching && game.World == live);
        host.Tick(0);
        Check(observed && delta > 0 && host.State == EngineState.Running);
        Check(failure is AggregateException errors &&
            errors.Flatten().InnerExceptions.Select(e => e.Message).Order().SequenceEqual(["Failed disposal", "Failed startup", "Failed stop"]));
        Check(live.Input == input && input.Revision == revision && input.Bindings.SequenceEqual(bindings));
        Check(input.Pointer == new Vector2(17, 28) && input.Held("Jump") && !input.Pressed("Jump"));
        Check(input.Axis("LookX") == 0 && probe.Presses == 1 && probe.FixedPresses == 0);
        host.Tick(1.0 / 60);
        host.Tick(1.0 / 60);
        Check(probe.Presses == 1 && probe.FixedPresses == 1);
        input.Set("Key.Space", 0);
        Check(input.Released("Jump") && !input.Held("Jump"));

        // A retiring scene's cleanup must not abort an already started replacement.
        probe.RejectDisposal = true;
        bool notified = false;
        void RejectNotice() => throw new InvalidOperationException("Broken scene listener");
        void Changed() => notified = game.World != live && game.World.Session == game && !game.Switching;
        game.Changed += RejectNotice;
        game.Changed += Changed;
        try
        {
            game.OpenScene("Second.toy3d");
            host.Tick(0);
        }
        finally
        {
            game.Changed -= RejectNotice;
            game.Changed -= Changed;
        }
        Check(notified);
        Check(game.World != live && game.World.Session == game && game.World.Input == input);
        Check(!probe.IsAlive && !game.Switching && host.State == EngineState.Running);
    }

    internal static void StopDuringLoad(GameSession game, EngineHost host)
    {
        var live = game.World;
        var probe = live.Add<TransitionFault>(live.Create("Pending disposal"));
        probe.RejectDisposal = true;
        game.Save(3);
        probe.RejectDisposal = false;
        var pendingWrite = game.SaveAsync(9);
        game.Load(3);
        Check(game.Switching && game.World == live);
        try { host.Dispose(); throw new Exception("Missing queued disposal failure."); }
        catch (AggregateException errors)
        {
            Check(errors.Flatten().InnerExceptions.Single().Message == "Failed disposal");
        }
        Check(!game.Switching && host.State == EngineState.Stopped);
        Check(pendingWrite.IsCompletedSuccessfully && game.HasSave(9));
        Check(!probe.IsAlive && live.Session == null && live.Assets == null);
    }

    public static void Launch()
    {
        using var temp = new TestDirectory();
        var source = StarterProject.Create(Path.Combine(temp.Root, "Source"));
        var levels = Directory.CreateDirectory(Path.Combine(source.Sources, "Levels"));
        using (var next = new SceneWorld())
        {
            next.Settings.Name = "Alternate";
            next.Create("Treasure");
            next.Save(Path.Combine(levels.FullName, "Start.toy3d"));
        }
        string game = Path.Combine(temp.Root, "Cooked");
        new ProjectBuilder(source).Cook(game);
        var original = new ProjectPaths(game);
        string settings = Path.Combine(game, ProjectPaths.SettingsFile);
        var before = File.ReadAllBytes(settings);
        var selected = original.WithStartupScene("levels\\START.toy3d");
        Check(!Directory.Exists(original.Sources) && selected.Settings.StartupScene == "Levels/Start.toy3d");
        Check(original.Settings.StartupScene == source.Settings.StartupScene);
        foreach (var invalid in new[] { "", "../Start.toy3d", "Levels/../Start.toy3d", settings, "Missing.toy3d", "Cube.prefab" })
            Reject<InvalidDataException>(() => original.WithStartupScene(invalid));
        using var assets = new AssetManager(selected);
        using var data = assets.Acquire(assets.Catalog[selected.Settings.StartupScene!].Id);
        using var world = SceneWorld.Deserialize(data.Value);
        using var host = new EngineHost();
        var session = new GameSession(world, assets, selected, temp.Root);
        host.Add(session);
        host.Start();
        session.Save(1);
        Check(session.HasSave(1) && !new GameSession(world, assets, original, temp.Root).HasSave(1));
        session.OpenScene(original.Settings.StartupScene!);
        host.Tick(0);
        Check(session.ScenePath == original.Settings.StartupScene);
        session.Restart();
        host.Tick(0);
        Check(session.World.Settings.Name == "Alternate" && session.ScenePath == selected.Settings.StartupScene);
        Check(before.SequenceEqual(File.ReadAllBytes(settings)));
    }

    public static void Upgrade()
    {
        using var temp = new TestDirectory();
        var project = ProjectPaths.Create(Path.Combine(temp.Root, "Source"), "Transfer");
        var path = Path.Combine(project.Sources, "Level.toy3d");
        var builder = new ProjectBuilder(project);
        using var scene = new SceneWorld();
        var item = scene.Create("Reward");
        var runner = scene.Create("Runner");
        var body = scene.Add<RigidBody>(runner);
        var extra = scene.Create("Untracked");
        scene.Save(path);
        project.Configure(project.Settings with { StartupScene = "Level.toy3d" });
        var record = builder.Build().Catalog["Level.toy3d"];
        using (var old = SceneWorld.Load(path))
        using (var assets = new AssetManager(project, 0))
        using (var engine = new EngineHost())
        {
            var game = new GameSession(old, assets, project, temp.Root);
            engine.Add(game);
            engine.Start();
            old.Find<GameObject>(item.Id)!.Active = false;
            old.Find<GameObject>(runner.Id)!.Transform.Position = new(1, 2, 3);
            old.Find<RigidBody>(body.Id)!.LinearVelocity = Vector3.UnitY;
            old.Find<RigidBody>(body.Id)!.AngularVelocity = Vector3.UnitZ;
            old.Find<GameObject>(extra.Id)!.Active = false;
            game.Save(1);
        }
        string file = Directory.EnumerateFiles(temp.Root, "Slot-1.save", SearchOption.AllDirectories).Single();
        var source = File.ReadAllBytes(file);
        Check(BinaryPrimitives.ReadInt32LittleEndian(source.AsSpan(8)) == 2);
        var policy = scene.Add<SaveTransfer>(runner);
        policy.LocalPose = policy.BodyVelocity = true;
        scene.Add<SaveTransfer>(item);
        var addition = scene.Create("New logic");
        scene.Add<Spin>(addition);
        scene.Settings.CompatibleSaves = ["invalid"];
        Reject<InvalidDataException>(() => scene.Serialize());
        scene.Settings.CompatibleSaves = [record.Revision, record.Revision.ToLowerInvariant()];
        Reject<InvalidDataException>(() => scene.Serialize());
        scene.Settings.CompatibleSaves = [];
        Test(false);
        scene.Settings.CompatibleSaves = [record.Revision];
        scene.Reparent(runner, extra);
        Test(false);
        scene.Reparent(runner, null);
        Test(true);

        void Test(bool compatible)
        {
            scene.Save(path);
            builder.Build();
            using var assets = new AssetManager(project, 0);
            using var initial = SceneWorld.Load(path);
            using var engine = new EngineHost();
            var session = new GameSession(initial, assets, project, temp.Root);
            engine.Add(session);
            engine.Start();
            if (!compatible)
            {
                Reject<InvalidDataException>(() => session.Load(1));
                Check(session.World == initial && !session.Switching && assets.ResidentBytes == 0);
                return;
            }
            var corrupt = source.ToArray();
            corrupt[^40] ^= 1;
            File.WriteAllBytes(file, corrupt);
            Reject<InvalidDataException>(() => session.Load(1));
            Check(session.World == initial && !session.Switching);
            File.WriteAllBytes(file, source);
            session.Load(1);
            engine.Tick(0);
            var current = session.World;
            Check(current != initial && !current.Find<GameObject>(item.Id)!.Active);
            Check(current.Find<GameObject>(extra.Id)!.Active && current.Find<GameObject>(addition.Id)!.Get<Spin>() != null);
            Check(current.Find<GameObject>(runner.Id)!.Transform.Position == new Vector3(1, 2, 3));
            var velocity = current.Find<RigidBody>(body.Id)!;
            Check(velocity.LinearVelocity == Vector3.UnitY && velocity.AngularVelocity == Vector3.UnitZ);
            Check(File.ReadAllBytes(file).SequenceEqual(source));
            session.Save(2);
            session.Load(2);
            engine.Tick(0);
            Check(session.World != current && !session.World.Find<GameObject>(item.Id)!.Active);
        }
    }

    public static void Relay(string installed)
    {
        using var temp = new TestDirectory();
        var previous = new ProjectPaths(Path.Combine(installed, "Content"));
        using var old = new AssetManager(previous, 0);
        var original = old.Catalog["Relay.toy3d"];
        using var payload = old.Acquire(original.Id);
        var document = JsonNode.Parse(payload.Value)!;
        var objects = document["objects"]!.AsArray();
        var scout = objects.First(n => (string?)n!["type"] == "GameObject" && (string?)n["name"] == "Scout")!;
        string id = (string)scout["id"]!;
        var pose = objects.First(n => (string?)n!["type"] == "Transform" && (string?)n["data"]!["Node"] == id)!;
        pose["data"]!["Position"] = new JsonArray(2, 1, 3);
        var trigger = objects.First(n => (string?)n!["type"] == "Collectible")!;
        var collectible = objects.Single(n => (string?)n!["id"] == (string?)trigger["data"]!["Node"])!;
        collectible["data"]!["Active"] = false;
        var contents = JsonSerializer.SerializeToUtf8Bytes(document);
        var bytes = new byte[60 + contents.Length];
        "T3DSAVE\0"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), 1);
        original.Id.TryWriteBytes(bytes.AsSpan(12));
        Convert.FromHexString(original.Revision).CopyTo(bytes, 28);
        contents.CopyTo(bytes, 60);
        string folder = Directory.CreateDirectory(Path.Combine(temp.Root, "Toy3D", original.Id.ToString("N"))).FullName;
        string file = Path.Combine(folder, "Slot-1.save");
        File.WriteAllBytes(file, bytes);

        string next = Path.Combine(temp.Root, "Game");
        new ProjectBuilder(new ProjectPaths("Examples/Relay")).Cook(next);
        var project = new ProjectPaths(next);
        using var assets = new AssetManager(project, 0);
        using var current = assets.Acquire(original.Id);
        using var world = SceneWorld.Deserialize(current.Value);
        using var engine = new EngineHost();
        var game = new GameSession(world, assets, project, temp.Root);
        engine.Add(game);
        engine.Start();
        game.Load(1);
        engine.Tick(0);
        Check(game.World != world && game.World.Find<GameObject>(Guid.Parse(id))!.Transform.Position == new Vector3(2, 1, 3));
        Check(game.World.Nodes.Count(n => n.Get<Collectible>() != null && !n.Active) == 1);
        Check(game.World.Nodes.Count(n => n.Get<AnimationPlayer>() is { Blending: true }) == 6);
        Check(File.ReadAllBytes(file).SequenceEqual(bytes));
        game.Save(2);
        game.Load(2);
        engine.Tick(0);
        Check(game.World.Nodes.Count(n => n.Get<Collectible>() != null && !n.Active) == 1);
    }
}
