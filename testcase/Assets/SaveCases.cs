using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class SaveCases
{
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
