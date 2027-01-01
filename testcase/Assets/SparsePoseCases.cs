using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class SparsePoseCases
{
    public static void Run()
    {
        const int count = 4096, first = 10000;
        using var temp = new TestDirectory();
        var project = ProjectPaths.Create(Path.Combine(temp.Root, "Project"), "Sparse");
        var builder = new ProjectBuilder(project);
        var model = builder.Import(ModelFixture.Create(Path.Combine(temp.Root, "Model")));
        var json = new JsonSerializerOptions(ProjectPaths.Json) { IncludeFields = true };
        void Clip(string name, int offset, int length)
        {
            var tracks = Enumerable.Range(first + offset, length).Select(id =>
                new ModelTrack(id, TrackType.Position, "",
                    [new(0, new(4, 0, 0, 0), 0), new(1, new(8, 0, 0, 0), 0)])).ToArray();
            File.WriteAllBytes(Path.Combine(project.Sources, name + ".anim"),
                JsonSerializer.SerializeToUtf8Bytes(new ModelAnimation(0, 1, tracks), json));
        }
        Clip("Left", 0, 8);
        Clip("Right", 4, 8);
        Clip("All", 0, count);
        Clip("Empty", count, 1);
        var catalog = builder.Build().Catalog;
        using var assets = new AssetManager(project);
        var left = catalog["Left.anim"].Id;
        var right = catalog["Right.anim"].Id;
        var all = catalog["All.anim"].Id;
        var empty = catalog["Empty.anim"].Id;
        using var world = new SceneWorld();
        var root = world.Create("Root");
        var player = world.Add<AnimationPlayer>(root);
        player.Model = model.Id;
        player.PlayOnStart = false;
        var nodes = new GameObject[count];
        for (int i = 0; i < count; i++)
        {
            var node = nodes[i] = world.Create("Joint", root);
            node.Transform.ModelElement = first + i;
            node.Transform.Position = Vector3.UnitZ;
        }
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(world, assets));
        long setup = GC.GetAllocatedBytesForCurrentThread();
        engine.Start();
        setup = GC.GetAllocatedBytesForCurrentThread() - setup;
        Console.WriteLine($"[Pose] start {count} bindings, {setup} B");
        var step = new FrameTime(0, 1.0 / 128, 0, 0, 0);
        void MeasurePose(Guid clip, int bound)
        {
            player.Play(clip);
            for (int i = 0; i < 16; ++i) player.Update(step);
            long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
            for (int i = 0; i < 256; ++i) player.Update(step);
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"[Pose] {bound}/{count} joints, 256 frames, {ms:F3} ms, {bytes} B");
            Check(bytes == 0);
            for (int i = 0; i < count; i++)
                Check(nodes[i].Transform.Position == (i < bound ? new Vector3(4.5f, 0, 0) : Vector3.UnitZ));
        }
        void Switch(int iterations)
        {
            for (int i = 0; i < iterations; i++)
            {
                player.Play(i % 2 == 0 ? left : right, 0.25f);
                player.Update(new(0, 0.125, 0, 0, 0));
                player.Play(empty);
            }
        }
        Switch(32);
        long beforeSwitch = GC.GetAllocatedBytesForCurrentThread();
        long switchStart = Stopwatch.GetTimestamp();
        Switch(2048);
        long switchEnd = Stopwatch.GetTimestamp();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - beforeSwitch;
        Console.WriteLine($"[Pose] 4096 sparse clip changes, {Stopwatch.GetElapsedTime(switchStart, switchEnd).TotalMilliseconds:F2} ms, {allocated} B");
        Check(allocated <= 4096 * 32);
        Check(nodes.All(n => n.Transform.Position == Vector3.UnitZ));

        nodes[8].Transform.Position = new(0, 2, -1);
        nodes[8].Transform.Scale = new(3);
        player.Play(right, 0.5f);
        Check(nodes[8].Transform.Position == new Vector3(0, 2, -1));
        player.Update(new(0, 0.25, 0, 0, 0));
        Check(nodes[8].Transform.Position == new Vector3(2.5f, 1, -0.5f) && nodes[8].Transform.Scale == new Vector3(3));
        player.Play(empty);
        Check(nodes[8].Transform.Position == Vector3.UnitZ && nodes[8].Transform.Scale == new Vector3(3));

        MeasurePose(empty, 0);
        MeasurePose(left, 8);
        MeasurePose(all, count);
        MeasurePose(left, 8);

        nodes[0].Transform.Scale = new(2);
        nodes[12].Transform.Position = Vector3.UnitY;
        player.Play(right, 0.25f);
        player.Update(new(0, 0.125, 0, 0, 0));
        Check(nodes[0].Transform.Position == new Vector3(2.25f, 0, 0.5f));
        Check(nodes[4].Transform.Position == new Vector3(4.5f, 0, 0));
        Check(nodes[8].Transform.Position == new Vector3(2.25f, 0, 0.5f));
        player.Play(left, 0.25f);
        player.Update(new(0, 0.25, 0, 0, 0));
        Check(nodes[0].Transform.Position == new Vector3(5, 0, 0) && nodes[0].Transform.Scale == new Vector3(2));
        Check(nodes[8].Transform.Position == Vector3.UnitZ && nodes[12].Transform.Position == Vector3.UnitY);
        nodes[8].Transform.Position = Vector3.UnitX;
        player.Seek(0.5);
        Check(nodes[8].Transform.Position == Vector3.UnitX && nodes[0].Transform.Position == new Vector3(6, 0, 0));
        player.BlendClips = [left, right, empty];
        player.Thresholds = [0, 1, 2];
        // A blend may first reach an incoming joint halfway through a fade.
        // Preserve its pose at transition start, even if gameplay moves it meanwhile.
        player.PlayBlend(0.5f);
        player.Update(new(0, 0.25, 0, 0, 0));
        nodes[8].Transform.Position = new(15);
        player.SetParameter(1);
        Check(nodes[8].Transform.Position == new Vector3(3, 0, 0));
        player.Parameter = 0;
        player.PlayBlend();
        player.SetParameter(0.5f);
        Check(nodes[0].Transform.Position == new Vector3(2, 0, 0.5f));
        Check(nodes[4].Transform.Position == new Vector3(4, 0, 0));
        Check(nodes[8].Transform.Position == new Vector3(2, 0, 0.5f));
        player.SetParameter(1);
        Check(nodes[0].Transform.Position == Vector3.UnitZ);
        player.SetParameter(2);
        Check(nodes[8].Transform.Position == Vector3.UnitZ);
        nodes[8].Transform.Position = new Vector3(-1);
        player.SetParameter(0);
        Check(nodes[8].Transform.Position == new Vector3(-1));
        player.Thresholds = [];
        player.BlendPoints = [Vector2.Zero, Vector2.UnitX, Vector2.UnitY];
        player.PlayBlend();
        player.SetPoint(new(0.25f, 0.25f));
        Check(Vector3.Distance(nodes[0].Transform.Position, new(2, 0, 0.5f)) < 1e-5f);
        Check(Vector3.Distance(nodes[4].Transform.Position, new(3, 0, 0.25f)) < 1e-5f);
        Check(Vector3.Distance(nodes[8].Transform.Position, new(1, 0, 0.75f)) < 1e-5f);
        world.Delete(nodes[0]);
        player.Play(right);
        Check(nodes[1].Transform.Position == Vector3.UnitZ && nodes[8].Transform.Position == new Vector3(4, 0, 0));
        player.Play(empty);
        Check(nodes[8].Transform.Position == Vector3.UnitZ && nodes[12].Transform.Position == Vector3.UnitY);
    }
}
