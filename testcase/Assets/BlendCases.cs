using System.Numerics;
using System.Text.Json;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class BlendCases
{
    public static void Run()
    {
        using var temp = new TestDirectory();
        var project = ProjectPaths.Create(temp.Root, "Clips");
        var builder = new ProjectBuilder(project);
        var json = new JsonSerializerOptions(ProjectPaths.Json) { IncludeFields = true };
        void Clip(string name, double duration, float x, Vector4 rotation)
        {
            var data = new ModelAnimation(3, 3 + duration, [
                new(0, TrackType.Position, "", [new(3, default, 0), new(3 + duration, new(x, 0, 0, 0), 0)]),
                new(0, TrackType.Rotation, "", [new(3, rotation, 0)])])
                { Events = [new(3 + duration * 0.5, name)] };
            File.WriteAllBytes(Path.Combine(project.Sources, name + ".anim"), JsonSerializer.SerializeToUtf8Bytes(data, json));
        }
        Clip("Idle", 1, 0, Vector4.UnitW);
        Clip("Walk", 2, 4, Vector4.UnitY);
        Clip("Run", 0.5, 12, Vector4.UnitW);
        Clip("Unused", 1, 0, Vector4.UnitW);
        var catalog = builder.Build().Catalog;
        using var original = new SceneWorld();
        var item = original.Create("Blend");
        var animator = original.Add<AnimationPlayer>(item);
        Guid a = catalog["Idle.anim"].Id, b = catalog["Walk.anim"].Id, c = catalog["Run.anim"].Id;
        animator.BlendClips = [a, b, c];
        animator.Thresholds = [0, 1, 1];
        Reject<InvalidDataException>(() => original.Serialize());
        animator.Thresholds = [0, 1];
        Reject<InvalidDataException>(() => original.Serialize());
        animator.Thresholds = [0, 1, 3];
        original.Save(Path.Combine(project.Sources, "Main.toy3d"));
        project.Configure(project.Settings with { StartupScene = "Main.toy3d" });
        var output = Path.Combine(temp.Root, "Game");
        builder.Cook(output);
        using var assets = new AssetManager(new ProjectPaths(output), 0);
        Check(!assets.Catalog.TryGet("Unused.anim", out _) && assets.Catalog["Main.toy3d"].Dependencies.Length == 3);
        using var world = SceneWorld.Deserialize(original.Serialize());
        var player = world.Find<AnimationPlayer>(animator.Id)!;
        var transform = player.Node.Transform;
        Check(player.BlendClips.SequenceEqual([a, b, c]) && player.Thresholds.SequenceEqual([0f, 1f, 3f]));
        using (var engine = new EngineHost())
        {
            engine.Add(new SceneSimulation(world, assets));
            engine.Start();
            Check(assets.ResidentCount == 1 && player.ActiveClip == a && player.UpperClip == Guid.Empty);
            player.Pause(true);
            player.Seek(0.5);
            transform.Scale = new(4);
            player.SetParameter(0.5f);
            Check(assets.ResidentCount == 2 && player.ActiveClip == a && player.UpperClip == b && player.UpperWeight == 0.5f);
            Check(player.Duration == 1.5 && player.Time == 0.75 && transform.Position.X == 1);
            Check(Math.Abs(transform.Rotation.Y - 0.7071068f) < 0.0001f && transform.Scale == new Vector3(4));
            player.SetParameter(1);
            Check(assets.ResidentCount == 1 && player.ActiveClip == b && player.Time == 1 && transform.Position.X == 2);
            player.SetParameter(2);
            Check(assets.ResidentCount == 2 && player.UpperClip == c && player.Time == 0.625 && transform.Position.X == 4);
            player.SetParameter(2000);
            Check(assets.ResidentCount == 1 && player.ActiveClip == c && player.Time == 0.25 && transform.Position.X == 6);
            player.SetParameter(-1);
            Check(assets.ResidentCount == 1 && player.ActiveClip == a && player.Time == 0.5 && transform.Position.X == 0);
            Reject<ArgumentOutOfRangeException>(() => player.SetParameter(float.NaN));
            player.SetParameter(0.75f);
            player.Seek(0);
            var events = new List<string>();
            player.Cue += events.Add;
            player.Pause(false);
            for (int i = 0; i < 4; i++) engine.Tick(0.25);
            Check(events.SequenceEqual(["Walk"]));
            player.Driver = BlendDriver.Horizontal;
            world.Input.Set("Key.D", 1);
            engine.Tick(0);
            Check(player.ActiveClip == b && assets.ResidentCount == 1);
            player.Play(c, 0.25f);
            Check(!player.Blending && player.ActiveClip == c && player.UpperClip == Guid.Empty);
            engine.Tick(0.25);
            Check(transform.Position.X == 6 && events.SequenceEqual(["Walk", "Run"]));
            player.PlayBlend(0.1f);
            Check(player.Blending && player.ActiveClip == b);
            for (int i = 0; i < 60; i++)
            {
                player.SetParameter(i % 2 == 0 ? 0.25f : 2.5f);
                Check(assets.ResidentCount == 2 && Math.Abs(player.Time) < 1e-8);
            }
        }
        Check(assets.ResidentCount == 0 && assets.ResidentBytes == 0);
    }
}
