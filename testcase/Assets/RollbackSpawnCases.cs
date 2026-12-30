using System.Net;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Core;
using Toy3D.Core.Geometry;
using Toy3D.Core.Reflection;
using Toy3D.Scenes;
using static Tests;

[EngineType("DelayedSpawnProbe")]
public sealed class DelayedSpawnProbe : ScriptComponent
{
    [EngineProperty] public Guid Left { get; set; }
    [EngineProperty] public Guid Right { get; set; }

    public override void FixedUpdate(in FrameTime time)
    {
        if (time.FixedStep != 3) return;
        Node.Scene.Network!.Spawn(Node.Transform.Position.X > 0 ? Right : Left, Transform3.Identity);
    }
}

internal static class RollbackSpawnCases
{
    public static void Run()
    {
        using var temp = new TestDirectory();
        var project = StarterProject.Create(temp.Root);
        using var prefab = new SceneWorld();
        var item = prefab.CreateMesh(Primitive.Cube);
        foreach (string name in new[] { "Left", "Right" })
        {
            item.Name = name;
            prefab.SavePrefab(item, Path.Combine(project.Sources, name + ".prefab"));
        }
        new ProjectBuilder(project).Build();
        using var assets = new AssetManager(project, 0);
        using var initial = new SceneWorld();
        initial.Schema.Types.Register<DelayedSpawnProbe>();
        initial.Settings.Gravity = default;
        var actor = initial.Create("Runner");
        initial.Add<CharacterMotor>(actor).Layers = 0;
        initial.Add<NetworkTransform>(actor).PlayerSlot = 1;
        var script = initial.Add<DelayedSpawnProbe>(actor);
        script.Left = assets.Catalog["Left.prefab"].Id;
        script.Right = assets.Catalog["Right.prefab"].Id;
        using var server = Multiplayer.Host(initial, new(IPAddress.Loopback, 0));
        using var host = new EngineHost();
        var round = new Multiplayer.RollbackServer(server, 15, assets);
        host.Add(round);
        host.Start();
        using var client = SceneWorld.Deserialize(initial.Serialize(), initial.Schema);
        using var link = Multiplayer.Connect(client, server.Endpoint);
        using var peer = new EngineHost();
        peer.Add(new SceneSimulation(client, assets, link));
        peer.Start();
        const double dt = 1.0 / 60;
        peer.Tick(dt);
        for (int i = 0; i < 5; i++) host.Tick(dt);
        Check(round.World.Network!.FindSpawn(1)?.Name == "Left");
        client.Input.Set("Key.D", 1);
        peer.Tick(dt);
        var before = link.FindSpawn(1);
        Check(before?.Name == "Left");
        for (int i = 0; i < 4; i++) peer.Tick(dt);
        host.Tick(dt);
        Check(round.Corrections == 1 && round.World.Network!.FindSpawn(1) == null);
        Check(round.World.Network!.FindSpawn(2)?.Name == "Right");
        host.Tick(dt);
        peer.Tick(dt);
        Check(!before!.IsAlive && link.FindSpawn(1) == null && link.SpawnedCount == 1);
        Check(link.FindSpawn(2)?.Name == "Right" && link.LastAcknowledged == 6);
        peer.Dispose();
        host.Dispose();
        Check(assets.ResidentBytes == 0);
    }
}
