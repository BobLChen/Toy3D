using System.Numerics;
using RuntimeProfiling;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;
using static Tests;

internal static class SplitCases
{
    public static void Views(string? directory)
    {
        using var assets = new AssetManager(budgetBytes: 0);
        using var scene = new SceneWorld();
        var cameras = new Camera[4];
        var cards = new GameObject[4];
        Vector4[] colors = [new(1, 0, 0, 1), new(0, 1, 0, 1), new(0, 0, 1, 1), new(1, 1, 0, 1)];
        var material = scene.CreateMaterial("Swatch");
        material.Keywords = ["UNLIT"];
        for (int i = 0; i < 4; ++i)
        {
            var camera = cameras[i] = scene.Add<Camera>(scene.Create($"Camera {i}"));
            camera.Node.Transform.Position = new(20 * i, 0, 4);
            camera.Orthographic = true;
            camera.Height = 2;
            var card = cards[i] = scene.CreateMesh(Primitive.Quad, material);
            card.Get<MeshRenderer>()!.TintOverride = colors[i];
            card.Transform.Position = new(20 * i, 0, 0);
            card.Transform.Scale = new(10, 10, 1);
        }
        var main = scene.Settings.MainCamera = cameras[0];
        var rig = scene.Add<SplitScreen>(main.Node);
        rig.FollowPlayers = false;
        rig.Camera2 = cameras[1].Node;
        rig.Camera3 = cameras[2].Node;
        rig.Camera4 = cameras[3].Node;
        using var frame = new SceneFrame(assets);
        using var gpu = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        gpu.ProfilePasses = true;
        Console.WriteLine($"[GPU] {gpu.DeviceName}");
        using var odd = new FloatRenderTarget(gpu, 321, 185);
        using var even = new FloatRenderTarget(gpu, 320, 184);
        void Draw(FloatRenderTarget target, int count, string? name = null)
        {
            int w = target.Width, h = target.Height;
            frame.Build(scene, (float)w / h);
            Check(frame.ViewCount == count);
            var data = target.DrawScene(frame).ToArray();
            Check(gpu.Statistics.Instances == count && gpu.Statistics.DrawCalls == (count == 1 ? 1 : count * 2));
            Check(gpu.LastPassTimings.ToArray().Count(t => t.Name.StartsWith("View ")) == (count == 1 ? 0 : count));
            Check(gpu.LastGraph.Any(p => p.Name == "Split screen") == (count > 1));
            Check(gpu.CompletedGraphs.Length == (count == 1 ? 1 : count + 1));
            Check(gpu.CompletedGraphs[0].Graph.Composite == (count > 1));
            foreach (var profile in gpu.CompletedGraphs)
            {
                Check(profile.Graph.Passes.Count == profile.Timings.Length);
                for (int j = 0; j < profile.Timings.Length; j++)
                    Check(profile.Timings.Span[j].Name == profile.Graph.Passes[j].Name);
            }
            int pixels = 0;
            for (int i = 0; i < count; ++i)
            {
                var v = frame.Viewport(i);
                var graph = gpu.CompletedGraphs[count == 1 ? 0 : i + 1].Graph;
                Check(graph.Width == (int)(w * (v.X + v.Z)) - (int)(w * v.X));
                Check(graph.Height == (int)(h * (v.Y + v.W)) - (int)(h * v.Y));
                Check(!graph.Composite && graph.Passes.Any(p => p.Name == "Forward"));
                Check(frame.View(i).Camera.World == cameras[i].Node.World);
                Check(frame.View(i).PickIndexBudget == frame.PickIndexBudget);
                Check(frame.Pick(new(v.X + v.Z / 2, v.Y + v.W / 2)) == cards[i].Id);
                for (int y = (int)(h * v.Y); y < (int)(h * (v.Y + v.W)); y++)
                for (int x = (int)(w * v.X); x < (int)(w * (v.X + v.Z)); x++)
                {
                    var actual = data[y * w + x];
                    if (!(Vector4.Distance(actual, colors[i]) < 0.001f))
                        throw new InvalidOperationException($"Tile {i}, pixel {x},{y}: {actual} expected {colors[i]}");
                    pixels++;
                }
            }
            Check(pixels == w * h);
            if (name != null && directory != null) VisibilityCases.Save(directory, name, data, w, h);
        }

        frame.PickIndexBudget = 512 * 1024;
        Draw(odd, 4, "four");
        frame.PickIndexBudget = 0;
        Check(frame.View(3).PickIndexBudget == 0);
        ulong four = gpu.Statistics.ImageBytes;
        Check(frame.Pick(new(-0.1f, 0)) == null && frame.Pick(Vector2.One) == null);
        Reject<ArgumentOutOfRangeException>(() => frame.Viewport(-1));
        gpu.SwitchStrategy(BufferAlgorithms.Buddy);
        Draw(even, 4);
        cameras[3].Enabled = false;
        Draw(odd, 3);
        rig.Layout = SplitLayout.Stacked;
        Draw(odd, 3, "three");
        rig.Camera3 = rig.Camera2;
        Draw(odd, 2);
        frame.SplitOverride = SplitLayout.SideBySide;
        Draw(even, 2);
        frame.SplitOverride = SplitLayout.Single;
        Draw(odd, 1);
        Check(gpu.Statistics.ImageBytes < four / 2);
        frame.SplitOverride = null;
        frame.Build(scene, 1, main.View(1));
        Check(frame.ViewCount == 1);
        Draw(odd, 2);
        rig.Camera2!.Active = false;
        Draw(odd, 1);
        frame.Dispose();
        Check(assets.ResidentCount == 0);
    }

    public static void Relay(string? directory)
    {
        const int w = 1280, h = 720;
        using var temp = new TestDirectory();
        string game = Path.Combine(temp.Root, "Game");
        new Toy3D.Assets.Build.ProjectBuilder(new ProjectPaths("Examples/Relay")).Cook(game);
        var project = new ProjectPaths(game);
        using var assets = new AssetManager(project);
        using var world = SceneLoading.Startup(project, assets);
        using var frame = new SceneFrame(assets) { SplitOverride = SplitLayout.SideBySide };
        using var gpu = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(gpu, w, h);
        using var engine = new Toy3D.Core.EngineHost();
        var session = new GameSession(world, assets, project, temp.Root);
        engine.Add(session);
        using var hud = new ObjectiveHud(world, null, session);
        using var menu = new GameMenu(session, new(world.Input, temp.Root), engine, _ => { }, () => { });
        engine.Start();

        void Draw(string name)
        {
            long steps = world.Physics.Steps;
            frame.Build(world, (float)w / h);
            Check(frame.ViewCount == 2);
            for (int i = 0; i < 2; ++i)
            {
                var player = world.Nodes.Single(n => n.Get<CharacterMotor>() is { PlayerInput: true } motor && motor.InputPlayer == i + 1);
                Check(Math.Abs(Vector3.Distance(frame.View(i).Camera.World.Translation, player.World.Translation) - SplitScreen.DefaultDistance) < 0.001f);
            }
            if (menu.Visible) menu.AddTo(frame, w, h);
            else hud.AddTo(frame, w, h);
            var pixels = target.DrawScene(frame, 4).ToArray();
            Check(pixels.All(p => float.IsFinite(p.LengthSquared()) && p.W == 1));
            Check(world.Physics.Steps == steps);
            Check(gpu.LastGraph.Select(p => p.Name).SequenceEqual(["Split screen", "UI", "Output"]));
            Check(gpu.Statistics is { DrawCalls: > 6, Instances: > 4, ImageBytes: > 0 });
            if (directory != null) VisibilityCases.Save(directory, name, pixels, w, h);
        }
        engine.Tick(1.0 / 60);
        Draw("split");
        world.Input.Set("Key.S", 1);
        world.Input.Set("Key.Up", 1);
        for (int i = 0; i < 34; ++i) engine.Tick(1.0 / 60);
        world.Input.Reset();
        Draw("moving");
        frame.SplitOverride = SplitLayout.Stacked;
        Draw("stacked");
        menu.Toggle();
        Draw("pause");
        frame.SplitOverride = SplitLayout.Single;
        frame.Build(world, (float)w / h);
        target.DrawScene(frame);
        Check(gpu.ActiveCoast != null && frame.ViewCount == 1);
    }
}
