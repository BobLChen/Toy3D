using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class MotionCases
{
    public static void Run()
    {
        using var temp = new TestDirectory();
        var project = ProjectPaths.Create(temp.Root, "Motion search");
        var builder = new ProjectBuilder(project);
        var json = new JsonSerializerOptions(ProjectPaths.Json) { IncludeFields = true };
        void Save(string name, ModelAnimation data) => File.WriteAllBytes(Path.Combine(project.Sources, name + ".anim"),
            JsonSerializer.SerializeToUtf8Bytes(data, json));
        static ModelAnimation Swing(float sign) => new(3, 5, [
            new(0, TrackType.Position, "", [new(3, -Vector4.UnitY, 0), new(4, Vector4.UnitY, 0), new(5, -Vector4.UnitY, 0)]),
            new(0, TrackType.Rotation, "", [new(3, Vector4.UnitW * sign, 0), new(4, new Vector4(0, 0.6f, 0, 0.8f) * sign, 0),
                new(5, Vector4.UnitW * sign, 0)])]) { Events = [new(4.6, "heel")] };
        static ModelAnimation Move(Vector4 near, Vector4 end) => new(2, 3,
            [new(0, TrackType.Position, "", [new(2, default, 0), new(2.2, near, 0), new(3, end, 0)])]);
        Save("A", Swing(1));
        Save("B", Swing(-1));
        Save("Idle", Move(default, default));
        Save("Right", Move(0.4f * Vector4.UnitX, 2 * Vector4.UnitX));
        Save("Forward", Move(-0.4f * Vector4.UnitZ, -2 * Vector4.UnitZ));
        Save("Turn", Move(-0.4f * Vector4.UnitZ, new(1.6f, 0, -0.4f, 0)));
        Save("Long", new(0, 601, []));
        Save("Limit", new(0, 600, []));
        Save("Steady", new(0, 480, [new(0, TrackType.Position, "",
            [new(0, default, 0), new(240, Vector4.UnitY, 0), new(480, default, 0)])]));
        Save("Empty", new(0, 0, []));
        var catalog = builder.Build().Catalog;
        Guid Id(string name) => catalog[name + ".anim"].Id;
        using var original = new SceneWorld();
        var actor = original.Create("Runner");
        actor.Transform.Position = new(8, 0, -12);
        var author = original.Add<AnimationPlayer>(actor);
        author.MotionMatching = true;
        Reject<InvalidDataException>(() => original.Serialize());
        author.BlendClips = [Id("A"), Id("B")];
        author.Thresholds = [0, 2];
        author.PoseWeight = -1;
        Reject<InvalidDataException>(() => original.Serialize());
        author.PoseWeight = 0.5f;
        author.MotionRoot = -2;
        Reject<InvalidDataException>(() => original.Serialize());
        author.MotionRoot = -1;
        author.BlendSeconds = 0;
        original.Save(Path.Combine(project.Sources, "Main.toy3d"));
        project.Configure(project.Settings with { StartupScene = "Main.toy3d" });
        string cooked = Path.Combine(temp.Root, "Cooked");
        builder.Cook(cooked);
        using var shipping = new AssetManager(new ProjectPaths(cooked), 0);
        using var world = SceneWorld.Deserialize(original.Serialize());
        var player = world.Find<AnimationPlayer>(author.Id)!;
        using (var engine = new EngineHost())
        {
            engine.Add(new SceneSimulation(world, shipping));
            engine.Start();
            Check(player.IndexedPoses == 120 && player.MotionMatching && player.MotionRoot == -1);
            Check(player.PoseWeight == 0.5f && player.ActiveClip == Id("A") && player.MotionClipIndex == 0);
            Check(shipping.ResidentCount == 1 && !shipping.Catalog.TryGet("Idle.anim", out _));
            for (int i = 0; i < 64; i++)
            {
                double phase = i % 2 == 0 ? 0.5 : 1.5;
                player.Seek(phase - 1.0 / 30);
                engine.Tick(1.0 / 30);
                float speed = i % 2 == 0 ? 2 : 0;
                player.SetParameter(speed);
                Check(player.ActiveClip == Id(speed == 2 ? "B" : "A") && Math.Abs(player.Time - phase) < 1e-6);
                Check(player.MotionScores(player.MotionClipIndex)[(int)(phase * 30)] + 0.01 <
                    player.MotionScores(player.MotionClipIndex)[(int)((2 - phase) * 30)]);
                Check(player.UpperClip == Guid.Empty && player.ThirdClip == Guid.Empty && shipping.ResidentCount == 1);
            }
            int hits = 0;
            player.Cue += name => { if (name == "heel") hits++; };
            for (int i = 0; i < 120; i++) engine.Tick(1.0 / 60);
            Check(hits == 1 && player.MotionTransitions == 65);
            player.Pause(true);
            player.Seek(0.5);
            player.SetParameter(2);
            Check(!player.Playing && player.ActiveClip == Id("B"));
            player.Play(Id("A"));
            Check(player.IndexedPoses == 0 && player.MotionBytes == 0 && !player.Blending);
            player.PlayBlend();
            Check(player.MotionSearches == 1 && player.IndexedPoses == 120);
        }
        Check(shipping.ResidentCount == 0 && player.IndexedPoses == 0);

        author.Thresholds = [];
        author.BlendClips = [Id("Idle"), Id("Forward"), Id("Right"), Id("Turn")];
        // Swap the point labels. With MotionRoot the requested velocity must select by the actual track.
        author.BlendPoints = [Vector2.Zero, new(2, 0), new(0, 2), new(1, 1)];
        author.MotionRoot = 0;
        using var assets = new AssetManager(project, 0);
        using var directional = SceneWorld.Deserialize(original.Serialize());
        player = directional.Find<AnimationPlayer>(author.Id)!;
        using (var engine = new EngineHost())
        {
            engine.Add(new SceneSimulation(directional, assets));
            engine.Start();
            Check(player.ActiveClip == Id("Idle") && assets.ResidentCount == 1);
            player.SetPoint(new(0, 2));
            Check(player.ActiveClip == Id("Forward"));
            player.FutureInput = new(1.2f, 0.8f);
            player.SetPoint(new(0, 2));
            Check(player.ActiveClip == Id("Turn") && Math.Abs(player.Time) < 1e-6);
            player.FutureInput = null;
            player.SetPoint(new(2, 0));
            Check(player.ActiveClip == Id("Right"));
            for (int i = 0; i < 200; i++)
            {
                engine.Tick(1.0 / 60);
                Check(player.Node.Transform.Position == new Vector3(8, 0, -12) && assets.ResidentCount == 1);
            }
            var ids = player.BlendClips;
            foreach (var invalid in new[] { Id("Long"), Id("Empty"), Guid.NewGuid() })
            {
                player.BlendClips = [Id("Idle"), invalid, Id("Right"), Id("Turn")];
                Reject<InvalidDataException>(() => player.SetPoint(default));
                Check(player.ActiveClip == Id("Right") && player.IndexedPoses == 120 && assets.ResidentCount == 1);
            }
            player.BlendClips = [Id("Limit"), Id("Limit"), Id("Forward"), Id("Right")];
            Reject<InvalidDataException>(() => player.SetPoint(default));
            player.BlendClips = ids;
            player.MotionRoot = 37;
            Reject<InvalidDataException>(() => player.SetPoint(default));
            player.MotionRoot = 0;
            player.FutureInput = new(float.NaN, 0);
            Reject<ArgumentOutOfRangeException>(() => player.SetPoint(default));
            player.FutureInput = null;
            assets.Reload();
            player.SetPoint(new(0, 2));
            Check(player.MotionSearches == 1 && player.ActiveClip == Id("Forward"));
            player.Pause(true);
            for (int i = 0; i < 128; i++) player.SetPoint(new(0, 2));
            int before = player.MotionSearches;
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            long begin = Stopwatch.GetTimestamp();
            for (int i = 0; i < 4096; i++) player.SetPoint(new(0, 2));
            double us = Stopwatch.GetElapsedTime(begin).TotalMicroseconds / 4096;
            long allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
            Console.WriteLine($"[Motion] {player.IndexedPoses} poses, {player.MotionBytes} B indexed, {us:F2} us/query, {allocated} B for 4096 searches");
            Check(allocated == 0 && player.MotionSearches - before == 4096);
            Check(player.ActiveClip == Id("Forward") && assets.ResidentCount == 1);
            CompareSearch(player);
            player.MotionMatching = false;
            player.SetPoint(new(0.1f, 0.2f));
            Check(player.IndexedPoses == 0 && player.ThirdClip != Guid.Empty);
        }
        Check(assets.ResidentCount == 0);

        author.BlendClips = [Id("Steady"), Id("Limit")];
        author.Thresholds = [0, 2];
        author.BlendPoints = [];
        author.MotionRoot = -1;
        using var large = SceneWorld.Deserialize(original.Serialize());
        player = large.Find<AnimationPlayer>(author.Id)!;
        using (var engine = new EngineHost())
        {
            engine.Add(new SceneSimulation(large, assets));
            engine.Start();
            player.Pause(true);
            for (int i = 0; i < 16; i++) player.SetParameter(0);
            Check(player.MotionClipIndex == 0 && player.IndexedPoses == 32400);
            long initial = player.MotionBytes;
            long before = GC.GetAllocatedBytesForCurrentThread();
            long begin = Stopwatch.GetTimestamp();
            for (int i = 0; i < 1024; i++) player.SetParameter((i % 17) * 0.02f);
            double us = Stopwatch.GetElapsedTime(begin).TotalMicroseconds / 1024;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"[Motion] {player.IndexedPoses} poses, {initial} B before diagnostics, {us:F3} us/query, {bytes} B for 1024 searches");
            Check(bytes == 0 && player.MotionClipIndex == 0 && player.MotionBytes == initial && assets.ResidentCount == 1);
            Check(initial < player.IndexedPoses * 60L);
            int frame = Math.Min(14399, (int)(player.Time / (480d / 14400)));
            // Diagnostics describe the last query even after the live playback settings change.
            player.PoseWeight = 0;
            player.Speed = 8;
            Check(player.MotionScores(0).Length == 14400 && player.MotionBytes == initial + 14400L * sizeof(double));
            Check(player.MotionScores(0)[frame] == player.MotionCost);
            Check(player.MotionScores(0)[0] != player.MotionScores(0)[7200]);
            long withScores = initial + player.IndexedPoses * sizeof(double);
            Check(player.MotionScores(1).Length == 18000 && player.MotionBytes == withScores);
            player.PoseWeight = 0.5f;
            player.Speed = 1;
            player.SetParameter(2);
            Check(player.MotionClipIndex == 1 && player.MotionScores(1)[0] + 0.0025 == player.MotionCost);
            Check(player.MotionBytes == withScores);
        }
        Check(assets.ResidentCount == 0);
    }

    private static void CompareSearch(AnimationPlayer player)
    {
        const double step = 1.0 / 30;
        var random = new Random(8103);
        for (int trial = 0; trial < 256; trial++)
        {
            int playing = player.MotionClipIndex;
            double time = random.NextDouble();
            player.Seek(time);
            player.FutureInput = new(random.NextSingle() * 4 - 1, random.NextSingle() * 4 - 1);
            player.Speed = trial % 5;
            player.PoseWeight = trial % 3;
            player.SetPoint(new(random.NextSingle() * 4 - 1, random.NextSingle() * 4 - 1));
            int expected = playing;
            double phase = time;
            double best = player.MotionScores(playing)[(int)(time / step)];
            for (int clip = 0; clip < player.BlendClips.Length; clip++)
            {
                var scores = player.MotionScores(clip);
                for (int f = 0; f < scores.Length; f++)
                {
                    double score = scores[f] + 0.0025;
                    if (score >= best || clip == playing && Math.Abs(f * step - time) < 0.1) continue;
                    expected = clip;
                    phase = f * step;
                    best = score;
                }
            }
            Check(player.MotionClipIndex == expected && Math.Abs(player.Time - phase) < 1e-12);
            Check(best == player.MotionCost);
        }
        player.FutureInput = null;
        player.Speed = 1;
        player.PoseWeight = 0.5f;
    }
}
