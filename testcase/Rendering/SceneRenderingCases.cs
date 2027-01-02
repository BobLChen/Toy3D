using System.Numerics;
using RuntimeProfiling;
using Silk.NET.Input;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;
using static Tests;
using F = Toy3D.Scenes.RenderFeature;

internal static class SceneRenderingCases
{
    public static void Cells(string? directory)
    {
        const int w = 768, h = 432;
        using var temp = new TestDirectory();
        var project = Toy3D.Assets.Build.StarterProject.Create(temp.Root);
        using var assets = new AssetManager(project, 0);
        using var world = SceneLoading.Startup(project, assets);
        var cube = world.Nodes.Single(n => n.Get<MeshFilter>()?.Shape == Primitive.Cube);
        world.Delete(cube);
        var cell = world.Add<StreamingCell>(world.Create("District"));
        cell.Prefab = assets.Catalog["Cube.prefab"].Id;
        cell.Observer = world.Create("Player");
        cell.LoadDistance = 10;
        cell.UnloadMargin = 2;
        cell.Observer.Transform.Position = new(13, 0, 0);
        using var frame = new SceneFrame(assets);
        using var gpu = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(gpu, w, h);
        using var engine = new Toy3D.Core.EngineHost();
        engine.Add(new SceneSimulation(world, assets));
        engine.Start();
        engine.Tick(0);
        Vector4[] Draw(string name)
        {
            frame.Build(world, (float)w / h);
            var pixels = target.DrawScene(frame, 4).ToArray();
            Console.WriteLine($"Cell {name}: alpha {pixels.Min(v => v.W)}..{pixels.Max(v => v.W)}, invalid {pixels.Count(v => !float.IsFinite(v.LengthSquared()))}");
            if (directory != null) VisibilityCases.Save(directory, name, pixels, w, h);
            Check(pixels.All(p => float.IsFinite(p.LengthSquared()) && MathF.Abs(p.W - 1f) < 1e-5f));
            return pixels;
        }
        var distant = Draw("distant");
        cell.Observer.Transform.Position = new(9, 0, 0);
        for (int i = 0; i < 3000 && cell.State != CellState.Loaded; i++)
        {
            engine.Tick(0);
            Thread.Sleep(1);
        }
        Check(cell.Instance?.Name == "Cube" && cell.Error == null);
        var loaded = Draw("resident");
        int changed = loaded.Zip(distant, (a, b) => Vector4.Distance(a, b)).Count(d => d > 0.1f);
        Console.WriteLine($"Streaming cell changed {changed} pixels.");
        Check(changed > 1000);
        cell.Observer.Transform.Position = new(11, 0, 0);
        engine.Tick(0);
        Check(Draw("retained").SequenceEqual(loaded));
        cell.Observer.Transform.Position = new(13, 0, 0);
        engine.Tick(0);
        Check(cell.Instance == null && Draw("evicted").SequenceEqual(distant));
    }

    public static void CameraCuts(string? directory)
    {
        const int w = 960, h = 540;
        using var temp = new TestDirectory();
        string game = Path.Combine(temp.Root, "Game");
        new Toy3D.Assets.Build.ProjectBuilder(new ProjectPaths("Examples/Relay")).Cook(game);
        var project = new ProjectPaths(game);
        using var assets = new AssetManager(project);
        using var world = SceneLoading.Startup(project, assets);
        var camera = world.Settings.MainCamera!;
        var hero = world.Nodes.First(n => n.Get<CharacterMotor>() is { PlayerInput: true });
        var focus = hero.World.Translation;
        var eye = focus + new Vector3(2.7f, 2, 4);
        var close = world.Add<Camera>(world.Create("Close up"));
        close.Node.Transform.Local = Toy3D.Core.Geometry.Transform3.FromMatrix(
            Matrix4x4.CreateWorld(eye, focus - eye, Vector3.UnitY));
        close.FieldOfViewDegrees = 41;
        var director = world.Add<Timeline>(world.Create("Edit"));
        director.SetCut(1, close);
        var follow = world.Add<Camera>(world.Create("Follow"));
        follow.Node.Transform.Local = camera.Node.Transform.Local;
        follow.Node.Transform.Position += Vector3.UnitX;
        follow.FieldOfViewDegrees = camera.FieldOfViewDegrees;
        director.SetCut(2.75, follow);
        director.SetCut(3, camera);
        using var frame = new SceneFrame(assets);
        using var gpu = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(gpu, w, h);
        using var engine = new Toy3D.Core.EngineHost();
        engine.Add(new SceneSimulation(world, assets));
        engine.Start();
        Vector4[] Draw(double time, Camera expected, string name)
        {
            director.Seek(time);
            frame.Build(world, (float)w / h);
            Check(frame.Camera.World == expected.Node.World && world.Settings.MainCamera == camera);
            var pixels = target.DrawScene(frame).ToArray();
            if (directory != null) VisibilityCases.Save(directory, name, pixels, w, h);
            Check(pixels.All(p => float.IsFinite(p.LengthSquared()) && p.W == 1));
            return pixels;
        }
        var wide = Draw(0, camera, "wide");
        var detail = Draw(1, close, "detail");
        // Match the 16-frame Halton jitter phase without disabling temporal AA.
        // The last cut moves less than the generic distance threshold, so the lens ID must invalidate history.
        target.DrawScene(frame, 13);
        Draw(2.75, follow, "follow");
        var back = Draw(3, camera, "back");
        double change = CoastFixture.Difference(wide, detail), restored = CoastFixture.Difference(wide, back);
        Console.WriteLine($"[Cuts] delta {change:F5} restored {restored:F5}");
        Check(change > 0.025 && restored < 0.01);
        var single = Draw(2, close, "scrub");
        Check(CoastFixture.Difference(detail, single) < 0.01);

        var motion = world.Add<TimelineTrack>(close.Node);
        motion.Director = director.Node;
        motion.Capture(1);
        motion.Capture(2.5);
        motion.SetValue(1, TimelineChannel.PositionX, eye.X + 1.6f);
        motion.SetValue(1, TimelineChannel.FieldOfView, 65);
        motion.SetEasing(0, TimelineChannel.PositionX, new(1f / 3, 0, 2f / 3, 0));
        motion.SetEasing(0, TimelineChannel.FieldOfView, new(1f / 3, 1, 2f / 3, 1));
        director.Rebind();
        var zoom = Draw(1.75, close, "channels");
        Check(Math.Abs(frame.Camera.World.Translation.X - eye.X - 0.2f) < 1e-5f);
        Check(Math.Abs(close.FieldOfViewDegrees - 62) < 1e-5f);
        double reframed = CoastFixture.Difference(detail, zoom);
        Console.WriteLine($"[Channels] 0.20 m pan, 62 degree lens, delta {reframed:F5}");
        Check(reframed > 0.02);
    }

    public static void Relay(string? directory)
    {
        const int w = 1280, h = 720;
        using var temp = new TestDirectory();
        string game = Path.Combine(temp.Root, "Game");
        var source = new ProjectPaths("Examples/Relay");
        new Toy3D.Assets.Build.ProjectBuilder(source).Cook(game);
        var project = new ProjectPaths(game);
        using var assets = new AssetManager(project);
        using var world = SceneLoading.Startup(project, assets);
        using var frame = new SceneFrame(assets);
        using var gpu = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(gpu, w, h);
        var gameSession = new GameSession(world, assets, project, temp.Root);
        using var hud = new ObjectiveHud(world, null, gameSession);
        using var engine = new Toy3D.Core.EngineHost();
        engine.Add(gameSession);
        DesktopSettings? applied = null;
        using var menu = new GameMenu(gameSession, new(world.Input, temp.Root), engine, v => applied = v, () => { });
        engine.Start();
        var player = world.Nodes.Single(n => n.Get<CharacterMotor>() is { PlayerInput: true, InputPlayer: 1 });
        var partner = world.Nodes.Single(n => n.Get<CharacterMotor>() is { PlayerInput: true, InputPlayer: 2 });
        var partnerStart = partner.World.Translation;
        var patrol = world.Nodes.Single(n => n.Get<NavigationAgent>() != null);
        var start = patrol.World.Translation;
        var pulse = world.Nodes.First(n => n.Name == "Pulse" && n.Get<AnimationPlayer>() != null);
        var arms = world.Nodes.Where(n => n.Parent == player && n.Name == "Manipulator")
            .Select(n => n.Get<AnimationPlayer>()!).ToArray();
        Check(arms.Length == 2 && arms.All(a => a.Blending && a.UpperClip == Guid.Empty));
        var offset = pulse.Transform.Position;
        Check(assets.Catalog.Entries.Count() == 6 && !Directory.Exists(project.Sources));
        Check(world.Nodes.Count(n => n.Get<Collectible>() != null) == 4);
        Vector4[] Draw(string name)
        {
            frame.Build(gameSession.World, (float)w / h);
            if (menu.Visible) menu.AddTo(frame, w, h);
            else hud.AddTo(frame, w, h);
            var pixels = target.DrawScene(frame, 4).ToArray();
            Check(pixels.All(p => float.IsFinite(p.LengthSquared()) && p.W == 1));
            if (directory != null) VisibilityCases.Save(directory, name, pixels, w, h);
            return pixels;
        }
        var lamps = world.Nodes.Select(n => n.Get<LocalLight>()).OfType<LocalLight>().ToArray();
        foreach (var lamp in lamps) lamp.Enabled = false;
        var dark = Draw("unlit");
        Check(frame.LocalLightCount == 0);
        foreach (var lamp in lamps) lamp.Enabled = true;
        var lit = Draw("start");
        Check(frame.LocalLightCount == 4 && lit.Zip(dark, (a, b) => a.X - b.X > 0.08f).Count(x => x) > 200);
        foreach (var lamp in lamps) lamp.Type = LocalLightType.Spot;
        var aimed = Draw("spots");
        Check(lit.Zip(aimed, (a, b) => a.X - b.X > 0.08f).Count(x => x) > 200);
        foreach (var lamp in lamps) lamp.Type = LocalLightType.Point;
        var pipeline = world.Nodes.Select(n => n.Get<Coast>()).OfType<Coast>().Single();
        pipeline.SetFeature(F.Deferred, false);
        var forward = Draw("forward");
        foreach (var lamp in lamps) lamp.Enabled = false;
        var unlitForward = Draw("forward-off");
        Check(forward.Zip(unlitForward, (a, b) => a.X - b.X > 0.08f).Count(x => x) > 200);
        foreach (var lamp in lamps) lamp.Enabled = true;
        pipeline.SetFeature(F.Deferred, true);
        world.Input.Set("Key.S", 1);
        for (int i = 0; i < 56; i++) engine.Tick(1.0 / 60);
        world.Input.Reset();
        Check(player.World.Translation.Z > 3.5f);
        Check(world.Nodes.Count(n => n.Get<Collectible>() != null && n.Active) == 3);
        Check(Vector3.Distance(start, patrol.World.Translation) > 0.8f);
        Check(pulse.Transform.Position != offset);
        Check(arms.All(a => a.UpperWeight is > 0.60f and < 0.65f));
        Check(arms[0].Node.Transform.Rotation.X * arms[1].Node.Transform.Rotation.X < -0.0001f);
        var sound = player.Get<AudioSource>()!;
        sound.Play();
        float[] samples = new float[48000];
        world.Audio.Mix(samples);
        Check(samples.Any(x => Math.Abs(x) > 0.05) && !sound.Playing);
        Draw("pickup");
        Check(frame.LocalLightCount == 3 && player.Get<ParticleEmitter>()!.Live.Length == 32);
        Check(!menu.GamepadButton(1, ButtonName.A));
        Check(menu.GamepadButton(1, ButtonName.Start));
        Check(menu.Visible && engine.Paused);
        Draw("pause");
        Check(menu.GamepadButton(1, ButtonName.DPadDown) && menu.Canvas.Focused == "slot/0");
        Check(menu.GamepadButton(1, ButtonName.DPadUp) && menu.Canvas.Focused == "resume");
        Check(menu.GamepadButton(1, ButtonName.DPadUp) && menu.Canvas.Focused == "controls");
        void Click(string id)
        {
            Vector2 point = menu.Canvas.BoundsOf(id)!.Value.Center;
            menu.Canvas.Move(point);
            Check(menu.Canvas.Down(point));
            menu.Canvas.Up(point);
            frame.Build(gameSession.World, (float)w / h);
            menu.AddTo(frame, w, h);
        }
        string Bind(string name) => "bind/" + Array.FindIndex(world.Input.Bindings, b => b.Control == name);
        Check(menu.GamepadButton(1, ButtonName.A));
        Draw("controls");
        Check(menu.Canvas.BoundsOf("device/0").HasValue);
        Click(Bind("Key.Space"));
        Check(menu.CaptureControl("Key.F8"));
        Check(menu.CaptureControl("Key.ControlRight"));
        Draw("conflict");
        Click("cancelSwap");
        Click(Bind("Key.Space"));
        Check(menu.CaptureControl("Key.ControlRight"));
        Draw("confirm");
        Click("swap");
        Check(world.Input.KeyName("Jump") == "Space");
        Click(Bind("Key.E"));
        Check(menu.CaptureControl("Mouse.Right"));
        Draw("mouse");
        Click("device/1");
        Click("player/3");
        Click(Bind("Pad4.A"));
        Check(menu.GamepadButton(3, ButtonName.B) && menu.CaptureControl("Pad4.LeftY") &&
            menu.GamepadButton(4, ButtonName.B));
        Draw("pad");
        Click(Bind("Pad4.LeftX"));
        Check(menu.CaptureControl("Pad4.RightX"));
        Check(menu.GamepadButton(4, ButtonName.B));
        Draw("cancelled");
        Check(menu.Visible && engine.Paused);
        Click("applyControls");
        Check(world.Input.KeyName("Jump") == "R Ctrl" && world.Input.KeyName("Jump", player: 2) == "Space");
        world.Input.Set("Pad4.B", 1);
        Check(world.Input.Held("Jump", 4) && !world.Input.Held("Jump", 3));
        world.Input.Reset();
        menu.Toggle();
        Draw("remapped");
        menu.Toggle();
        Draw("return");
        Click("controls");
        Click("defaults");
        Click("back");
        Check(world.Input.KeyName("Jump") == "R Ctrl");
        Click("save");
        Check(SpinWait.SpinUntil(() => !gameSession.Saving, TimeSpan.FromSeconds(10)));
        Draw("saved");
        Check(gameSession.HasSave(1));
        if (OperatingSystem.IsWindows())
        {
            // Hold the previous slot open without delete sharing to make replacement fail.
            var path = Directory.EnumerateFiles(temp.Root, "Slot-1.save", SearchOption.AllDirectories).Single();
            var previous = File.ReadAllBytes(path);
            using var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            string oldName = world.Settings.Name;
            world.Settings.Name = "Unsaved changes";
            Click("save");
            Click("save");
            Check(SpinWait.SpinUntil(() => !gameSession.Saving, TimeSpan.FromSeconds(10)));
            Draw("save-failed");
            world.Settings.Name = oldName;
            Check(menu.Visible && engine.Paused && File.ReadAllBytes(path).AsSpan().SequenceEqual(previous));
            Check(!Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.tmp").Any());
        }
        Click("save");
        Check(!gameSession.Saving);
        Draw("overwrite");
        Click("save");
        Check(SpinWait.SpinUntil(() => !gameSession.Saving, TimeSpan.FromSeconds(10)));
        Draw("replaced");
        Click("language/1");
        Click("controls");
        Draw("controls-zh");
        Click("player/2");
        Click("device/1");
        Draw("pad-zh");
        Click("back");
        Click("layout/3");
        Click("apply");
        Check(applied is { Speakers: SpeakerLayout.Surround714, Headphones: false } &&
            world.Audio.PreferredLayout == SpeakerLayout.Surround714);
        SpeakerLayout[] fallback = [SpeakerLayout.Surround714, SpeakerLayout.Surround71,
            SpeakerLayout.Surround51, SpeakerLayout.Stereo];
        for (int i = 0; i < fallback.Length; i++)
            Check(WaveDevice.Candidates(fallback[i]).SequenceEqual(fallback.AsSpan(i)));
        Draw("heights");
        Click("layout/4");
        Click("apply");
        Check(applied is { Headphones: true, Speakers: SpeakerLayout.Stereo } && world.Audio.Headphones);
        Draw("headphones");
        Click("layout/2");
        Click("output");
        Check(menu.Canvas.MenuOpen);
        menu.Canvas.Key(Toy3D.UI.UiKey.Enter);
        Click("fps");
        menu.Canvas.Key(Toy3D.UI.UiKey.Down);
        menu.Canvas.Key(Toy3D.UI.UiKey.Enter);
        Click("apply");
        Check(applied is { Language: "zh", FrameLimit: 90, Speakers: SpeakerLayout.Surround71, Headphones: false });
        Draw("preferences");
        player.Transform.Position = Vector3.One;
        Click("load");
        engine.Tick(0);
        Check(!menu.Visible && !engine.Paused && gameSession.World != world);
        Check(gameSession.World.Audio.PreferredLayout == SpeakerLayout.Surround71);
        Check(gameSession.World.Input.KeyName("Jump") == "R Ctrl");
        Check(gameSession.World.Find<GameObject>(player.Id)!.World.Translation.Z > 3.5f);
        Check(gameSession.World.Nodes.Count(n => n.Get<Collectible>() != null && n.Active) == 3);
        Draw("restored");
        gameSession.World.Input.Set("Key.Up", 1);
        for (int i = 0; i < 56; i++) engine.Tick(1.0 / 60);
        gameSession.World.Input.Reset();
        Check(gameSession.World.Find<GameObject>(partner.Id)!.World.Translation.Z < partnerStart.Z - 3.5f);
        Check(gameSession.World.Nodes.Count(n => n.Get<Collectible>() != null && n.Active) == 2);
        Draw("coop");
        gameSession.Restart();
        engine.Tick(0);
        Check(gameSession.World.Nodes.Count(n => n.Get<Collectible>() != null && n.Active) == 4);
        menu.Toggle();
        Draw("defaults");
        Click("controls");
        Click("defaults");
        Click("applyControls");
        Check(world.Input.KeyName("Jump") == "Space" && world.Input.KeyName("Jump", player: 2) == "R Ctrl");
        menu.Toggle();
        Console.WriteLine($"[Relay] {gpu.DeviceName} · {engine.Time.FixedStep} steps · {gameSession.World.Physics.ActorCount} actors");
    }

    public static void Physics(string? directory)
    {
        const int w = 1280, h = 720;
        using var world = SceneWorld.Load("Examples/Physics/Assets/Impact.toy3d");
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var gpu = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(gpu, w, h);
        using var engine = new Toy3D.Core.EngineHost();
        var blocks = world.Nodes.Where(n => n.Get<RigidBody>() != null && n.Get<Collider>()?.Shape == ColliderShape.Box)
            .ToDictionary(n => n, n => n.Transform.Position);
        var ball = world.Nodes.Single(n => n.Name == "Striker");
        using var demo = new ImpactDemo(world, engine);
        var start = ball.Transform.Position;
        engine.Add(new SceneSimulation(world));
        engine.Start();
        Check(world.Physics.ActorCount == 27 && blocks.Count == 25);
        Vector4[] Draw(string name)
        {
            frame.Build(world, (float)w / h);
            demo.AddTo(frame, w, h);
            var pixels = target.DrawScene(frame, 4).ToArray();
            Check(pixels.All(p => float.IsFinite(p.LengthSquared()) && p.W == 1));
            if (directory != null) VisibilityCases.Save(directory, name, pixels, w, h);
            return pixels;
        }
        var before = Draw("ready");
        demo.TogglePause();
        engine.Tick(1);
        Check(world.Physics.Steps == 0 && ball.Transform.Position == start);
        demo.Step();
        Check(world.Physics.Steps == 1 && ball.Transform.Position != start);
        demo.TogglePause();
        const int impactStep = 38;
        for (int i = 1; i < impactStep; i++) engine.Tick(1.0 / 60);
        var after = Draw("impact");
        Check(demo.Hits > 0 && ball.Transform.Position.Z < 2);
        int moving = blocks.Count(p => Vector3.Distance(p.Key.Transform.Position, p.Value) > 0.1f);
        int changed = 0;
        for (int i = 0; i < after.Length; i++)
            if (Vector4.DistanceSquared(before[i], after[i]) > 0.02f) changed++;
        Console.WriteLine($"[Physics] {gpu.DeviceName} · {demo.Hits} ball contacts · {moving} moved blocks · {changed} changed pixels");
        Check(moving >= 8 && changed > w * h / 40);
        for (int i = impactStep; i < 240; i++) engine.Tick(1.0 / 60);
        Check(blocks.All(p => p.Key.Transform.Position.Y > 0.2f));
        Draw("settled");
        demo.Replay();
        Check(demo.Hits == 0 && ball.Transform.Position == start && blocks.All(p => p.Key.Transform.Position == p.Value));
        for (int i = 0; i < impactStep; i++) engine.Tick(1.0 / 60);
        Check(demo.Hits > 0 && ball.Transform.Position.Z < 2);
    }

    public static void Prism(string? directory)
    {
        const int w = 1536, h = 864;
        var project = new ProjectPaths("Examples/Physics");
        new Toy3D.Assets.Build.ProjectBuilder(project).Build();
        using var assets = new AssetManager(project);
        using var world = SceneWorld.Load(Path.Combine(project.Sources, "Prism.toy3d"));
        using var frame = new SceneFrame(assets);
        using var gpu = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(gpu, w, h);
        using var engine = new Toy3D.Core.EngineHost();
        world.Nodes.Single(n => n.Get<CoastFilm>() != null).Get<CoastFilm>()!.Reconstruction = Reconstruction.Native;
        var prism = world.Nodes.Single(n => n.Get<Breakable>() != null).Get<Breakable>()!;
        Vector4[] Draw(SceneWorld scene, string name)
        {
            frame.Build(scene, (float)w / h);
            var pixels = target.DrawScene(frame, 4).ToArray();
            Check(pixels.All(p => float.IsFinite(p.LengthSquared()) && p.W == 1));
            if (directory != null) VisibilityCases.Save(directory, name, pixels, w, h);
            return pixels;
        }
        engine.Add(new SceneSimulation(world, assets));
        engine.Start();
        var intact = Draw(world, "prism");
        Check(frame.Pick(new(0.5f, 0.5f)) == prism.Node.Id);
        for (int i = 0; i < 60 && !prism.Broken; i++) engine.Tick(1.0 / 60);
        Check(prism.Broken);
        for (int i = 0; i < 10; i++) engine.Tick(1.0 / 60);
        var shattered = Draw(world, "shattered");
        Check(world.Physics.CollisionMeshCount == 18);
        using var copy = SceneWorld.Deserialize(world.Serialize());
        using var playback = new Toy3D.Core.EngineHost();
        playback.Add(new SceneSimulation(copy, assets));
        playback.Start();
        var loaded = Draw(copy, "loaded");
        prism.Repair();
        var fixedMesh = Draw(world, "repaired");
        Check(frame.Pick(new(0.5f, 0.5f)) == prism.Node.Id);
        static int Changes(Vector4[] a, Vector4[] b)
        {
            int count = 0;
            for (int i = 0; i < a.Length; i++)
                if (Vector4.DistanceSquared(a[i], b[i]) > 0.03f) count++;
            return count;
        }
        int changed = Changes(intact, shattered), error = Changes(shattered, loaded), repaired = Changes(shattered, fixedMesh);
        Console.WriteLine($"[Prism] {gpu.DeviceName} · {changed} changed pixels · {error} on reload · {repaired} on repair");
        Check(changed > 20000 && repaired > 20000 && error < w * h / 100);
    }

    public static void Pennant(string? directory)
    {
        const int w = 1080, h = 864;
        var project = new ProjectPaths("Examples/Physics");
        new Toy3D.Assets.Build.ProjectBuilder(project).Build();
        using var assets = new AssetManager(project);
        using var world = SceneWorld.Load(Path.Combine(project.Sources, "Pennant.toy3d"));
        using var frame = new SceneFrame(assets);
        using var gpu = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(gpu, w, h);
        using var engine = new Toy3D.Core.EngineHost();
        var cloth = world.Nodes.Select(n => n.Get<Cloth>()).Single(c => c != null)!;
        Vector4[] Draw(string name)
        {
            frame.Build(world, (float)w / h);
            var pixels = target.DrawScene(frame, 4).ToArray();
            Check(pixels.All(p => float.IsFinite(p.LengthSquared()) && p.W == 1));
            if (directory != null) VisibilityCases.Save(directory, name, pixels, w, h);
            return pixels;
        }
        var edit = Draw("source");
        engine.Add(new SceneSimulation(world, assets));
        engine.Start();
        Check(cloth.Imported && cloth.Positions.Length == 1485);
        var rest = Draw("pinned");
        Check(frame.Pick(new(0.5f, 0.5f)) == cloth.Node.Id);
        for (int i = 0; i < 55; i++) engine.Tick(1.0 / 60);
        var live = Draw("pennant");
        int points = cloth.Positions.Length;
        int cut = cloth.CutSurface(Vector3.UnitX, cloth.RestCenter.X);
        Check(cut > 20 && cloth.Positions.Length > points);
        for (int i = 0; i < 35; i++) engine.Tick(1.0 / 60);
        var split = Draw("cut");
        cloth.Reset();
        var reset = Draw("reset");
        int Different(Vector4[] a, Vector4[] b)
        {
            int n = 0;
            for (int i = 0; i < a.Length; i++) if (Vector4.DistanceSquared(a[i], b[i]) > 0.03f) n++;
            return n;
        }
        int initial = Different(edit, rest), wind = Different(rest, live), torn = Different(live, split), restored = Different(rest, reset);
        Console.WriteLine($"[Pennant] {gpu.DeviceName} · {cut} cut edges · pixels on start {initial}, wind {wind}, cut {torn}, reset {restored}");
        Check(initial < w * h / 30 && wind > 10000 && torn > 5000 && restored < w * h / 100);
    }

    public static void Fabric(string? directory)
    {
        const int w = 1280, h = 720;
        using var world = SceneWorld.Load("Examples/Physics/Assets/Fabric.toy3d");
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var gpu = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(gpu, w, h);
        using var engine = new Toy3D.Core.EngineHost();
        var cloth = world.Nodes.Select(n => n.Get<Cloth>()).Single(c => c != null)!;
        var wall = world.Nodes.Select(n => n.Get<Breakable>()).Single(c => c != null)!;
        Vector4[] Draw(string name)
        {
            frame.Build(world, (float)w / h);
            var pixels = target.DrawScene(frame, 4).ToArray();
            Check(pixels.All(p => float.IsFinite(p.LengthSquared()) && p.W == 1));
            if (directory != null) VisibilityCases.Save(directory, name, pixels, w, h);
            return pixels;
        }
        var editor = Draw("rest");
        engine.Add(new SceneSimulation(world, assets));
        engine.Start();
        cloth.SelfDistance = 0.025f;
        var pinned = cloth.Positions[0];
        var before = Draw("hanging");
        int initialMismatch = 0;
        for (int i = 0; i < editor.Length; i++)
            if (Vector4.DistanceSquared(editor[i], before[i]) > 0.025f) initialMismatch++;
        Check(initialMismatch < w * h / 100);
        for (int i = 0; i < 50; i++) engine.Tick(1.0 / 60);
        var after = Draw("fracture");
        Check(wall.Broken && world.Nodes.Count(n => n.Parent == wall.Debris) == 36);
        Check(cloth.Positions[0] == pinned && cloth.Positions[^1].Z > 0.5f);
        int fabric = 0, debris = 0;
        for (int i = 0; i < after.Length; i++)
        {
            if (Vector4.DistanceSquared(before[i], after[i]) <= 0.025f) continue;
            if (i % w < w * 0.43) fabric++;
            if (i % w > w * 0.55) debris++;
        }
        Console.WriteLine($"[Fabric] {gpu.DeviceName} · {fabric} changed pixels on left, {debris} on right");
        Check(fabric > 5000 && debris > 10000);
        for (int i = 50; i < 180; i++) engine.Tick(1.0 / 60);
        Draw("fragments");
        Check(world.Nodes.Where(n => n.Parent == wall.Debris).All(n => n.World.Translation.Y > 0.1f));

        wall.Repair();
        wall.FractureLevels = 3;
        wall.Columns = wall.Rows = 2;
        wall.Threshold = 100000;
        wall.DebrisSeconds = 0;
        var solid = Draw("repaired");
        for (int level = 0; level < 3; level++)
        {
            foreach (var group in world.Nodes.Select(n => n.Get<Breakable>()).OfType<Breakable>().Where(b => !b.Broken).ToArray())
                group.Fracture();
            engine.Tick(1.0 / 60);
        }
        for (int i = 0; i < 8; i++) engine.Tick(1.0 / 60);
        var shards = Draw("hierarchy");
        Check(world.Nodes.Count(n => SceneWorld.IsDescendant(n, wall.Debris!) && n.Get<Collider>() is { Enabled: true }) == 64);
        int changed = 0;
        for (int i = 0; i < shards.Length; i++)
            if (i % w > w / 2 && Vector4.DistanceSquared(solid[i], shards[i]) > 0.025f) changed++;
        Check(changed > 5000);
        Console.WriteLine($"[Fabric] Three fracture levels, 64 active pieces, {changed} changed pixels on right");
        wall.Repair();
        engine.Tick(1.0 / 60);
        Check(world.Nodes.Count(n => n.Get<Breakable>() != null) == 1);

        var curtain = Draw("whole");
        var probe = new Vector2(414f / w, 225f / h);
        bool covered = frame.Pick(probe) == cloth.Node.Id;
        int particles = cloth.Positions.Length;
        Check(cloth.Cut(cloth.Columns / 2, 0, cloth.Columns / 2, cloth.Rows) == cloth.Rows);
        Check(cloth.Positions.Length == particles + cloth.Rows + 1);
        for (int i = 0; i < 32; i++) engine.Tick(1.0 / 60);
        var ripped = Draw("torn");
        Check(frame.Pick(probe) != cloth.Node.Id, "Pointer hits the background through the gap");
        Check(frame.Pick(new(350f / w, 260f / h)) == cloth.Node.Id && frame.Pick(new(510f / w, 260f / h)) == cloth.Node.Id,
            "Both halves remain pickable");
        int removed = 0;
        for (int i = 0; i < ripped.Length; i++)
            if (i % w < w * 0.45 && Vector4.DistanceSquared(curtain[i], ripped[i]) > 0.025f) removed++;
        Console.WriteLine($"[Fabric] {cloth.TornEdges} torn edges, {removed} left-side pixels changed");
        Check(removed > 3000);
        cloth.Reset();
        var restored = Draw("restored");
        Check(cloth.Positions.Length == particles && cloth.TornEdges == 0);
        Check(covered && frame.Pick(probe) == cloth.Node.Id, "Picking recovered after reset");
        Check(restored.Where((_, i) => i % w < w * 0.4).Zip(before.Where((_, i) => i % w < w * 0.4))
            .Count(pair => Vector4.DistanceSquared(pair.First, pair.Second) > 0.025f) < w * h / 500);
    }

    public static void RoundTrip()
    {
        using var scene = new SceneWorld();
        var node = scene.Create("Rendering");
        var settings = scene.Add<Coast>(node);
        var effects = scene.Add<CoastEffects>(node);
        Check(!settings.Terrain && !settings.Beacon && effects.Emitter == Vector3.Zero &&
            effects.DistortionSource == Vector3.Zero && effects.SprayCenter == Vector2.Zero);
        effects.SprayCenter = new(0.5f, -3.75f);
        effects.SprayRadius = 0.25f;
        var ids = Enum.GetValues<F>().Where(f => f != F.None).ToArray();
        foreach (var feature in ids)
        {
            settings.DebugFeature = feature;
            settings.SetFeature(feature, false);
            var bytes = scene.Serialize();
            using var copy = SceneWorld.Deserialize(bytes);
            var stored = copy.Nodes.Single().Get<Coast>()!;
            var spray = copy.Nodes.Single().Get<CoastEffects>()!;
            Check(stored.DebugFeature == feature && stored.DisabledFeatures.SequenceEqual([feature]));
            Check(ids.All(f => stored.IsEnabled(f) == (f != feature)));
            Check(spray.SprayRadius == effects.SprayRadius && spray.SprayCenter == effects.SprayCenter);
            Check(copy.Serialize().SequenceEqual(bytes));
            settings.SetFeature(feature, true);
        }
        using var legacy = SceneWorld.Load("Examples/Headland/Assets/Headland.toy3d");
        var old = legacy.Nodes.Select(n => n.Get<Coast>()).Single(c => c != null)!;
        var fx = legacy.Nodes.Select(n => n.Get<CoastEffects>()).Single(c => c != null)!;
        Check(old.Terrain && old.Beacon && fx.SprayCenter == new Vector2(-10, -18) && fx.SprayRadius == 9.1f);
        Check(fx.Emitter == new Vector3(-15.55f,9.72f,-17.3f) && fx.DistortionSource == new Vector3(-10,18.87f,-18));
        old.Terrain = old.Beacon = false;
        fx.SprayCenter = Vector2.Zero;
        using var reopened = SceneWorld.Deserialize(legacy.Serialize());
        Check(reopened.Nodes.Any(n => n.Get<Coast>() is { Terrain: false, Beacon: false }));
        Check(reopened.Nodes.Any(n => n.Get<CoastEffects>()?.SprayCenter == Vector2.Zero));
    }

    public static void OrdinaryScene(string? directory)
    {
        using var scene = new SceneWorld();
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var device = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        const int w = 513, h = 289, center = w*h/2;
        using var target = new FloatRenderTarget(device, w, h);
        var camera = scene.Add<Camera>(scene.Create("Camera"));
        camera.Node.Transform.Position = new(0,0,4);
        scene.Settings.MainCamera = camera;
        var node = scene.Create("Rendering");
        var settings = scene.Add<Coast>(node);
        var film = scene.Add<CoastFilm>(node);
        var lighting = scene.Add<CoastLighting>(node);
        var sky = scene.Add<SunAndSky>(node);
        sky.Hour = 11;
        film.Reconstruction = Reconstruction.Native;
        film.AutoExposure = false;
        film.FilmGrain = 0;
        lighting.Shadows = ShadowFilter.RayTraced;
        lighting.RayGI = true;
        lighting.Occlusion = AmbientOcclusion.RayTraced;
        Vector4[] Draw()
        {
            frame.Build(scene, (float)w/h);
            var image = target.DrawScene(frame).ToArray();
            Check(image.All(p => float.IsFinite(p.LengthSquared()) && p.W == 1));
            return image;
        }
        var background = Draw();
        Check(device.ResidentPages == 0 && device.RayTriangles == 0 && device.Statistics.Instances == 0);
        Check(!device.MeshShading && !device.VariableRateShading && device.ActiveCoast is { HardwareRays: false });
        Check(!device.Streaming && device.GrassClusters == 0 && device.Impostors == 0 && device.VisiblePages == 0);
        Check(device.Landscape!.TerrainBuffer.Size == 16);
        settings.View = CoastView.Depth;
        Check(Draw().All(p => p == Vector4.UnitW));
        var material = scene.CreateMaterial("Tile");
        material.Tint = new(0.93f,0.12f,0.05f,1);
        var cube = scene.CreateMesh(Primitive.Cube, material);
        settings.View = CoastView.Albedo;
        var color = Draw();
        Check(color[center].X > 0.9 && color[center].Y < 0.13 && color[0] == Vector4.UnitW);
        Check(device.Statistics is { Instances: 1, Triangles: 12 });
        Check(device.RayTriangles == (device.SupportsPathTracing ? 12 : 0));
        var capacity = device.Statistics.BufferCapacity;
        var rendererBytes = device.Landscape!.BufferBytes;
        Check(device.Landscape.DrawCommands.Size < 512 * 1024);
        Console.WriteLine($"[Views] scene commands {device.Landscape.DrawCommands.Size} B, renderer {rendererBytes} B");
        settings.View = CoastView.Beauty;
        var beauty = Draw();
        Check(Vector4.Distance(beauty[center],background[center]) > 0.05);
        if (directory != null) VisibilityCases.Save(directory,"UserScene",beauty,w,h);
        var renderer = device.Landscape;
        ulong dry = renderer.DrawCommands.Size;
        sky.Weather = Weather.Rain;
        var wet = Draw();
        ulong rainy = renderer.DrawCommands.Size;
        Check(device.Landscape == renderer && rainy > dry && renderer.ActiveSprites > 0);
        Check(CoastFixture.Difference(wet, beauty) > 0.0001);
        sky.Weather = Weather.Clear;
        Check(CoastFixture.Difference(Draw(), beauty) < 0.0001, "No stale sprites after the rain");
        Check(renderer.ActiveSprites == 0 && renderer.BusiestTile == 0);
        for (int i = 1; i < 119; ++i) target.DrawScene(frame);
        Check(renderer.DrawCommands.Size == rainy);
        Check(CoastFixture.Difference(Draw(), beauty) < 0.0001);
        Check(renderer.DrawCommands.Size == dry && device.Landscape == renderer);
        Console.WriteLine($"[Views] particle bins, dry {dry} B, rain {rainy} B, dry again {renderer.DrawCommands.Size} B");
        sky.Weather = Weather.Rain;
        Draw();
        Check(renderer.DrawCommands.Size == rainy && renderer.ActiveSprites > 0);
        sky.Weather = Weather.Clear;
        material.Transparent = true;
        material.Tint = material.Tint with { W = 0.5f };
        var transparent = Draw();
        Check(device.RayTriangles == 0 && !device.ActiveCoast!.Value.HardwareRays);
        Check(Vector4.Distance(transparent[center],background[center]) > 0.01);
        Check(Vector4.Distance(transparent[center],beauty[center]) > 0.01);
        material.Transparent = false;
        material.Tint = material.Tint with { W = 1 };
        settings.SetFeature(F.Deferred,false);
        Draw();
        Check(device.ActiveCoast is { Deferred: false, Shadows: ShadowFilter.PCSS });
        settings.SetFeature(F.Deferred,true);
        settings.Terrain = true;
        Draw();
        Check(device.ResidentPages == CoastTerrain.Capacity && device.Statistics.BufferCapacity > capacity);
        Console.WriteLine($"[Check] {device.DeviceName} · scene pools {capacity} B, with terrain {device.Statistics.BufferCapacity} B");
        settings.Beacon = true;
        settings.Terrain = false;
        Draw();
        Check(device.ResidentPages == 0 && (!device.SupportsPathTracing || device.RayTriangles > 12));
        settings.Beacon = false;
        var restored = Draw();
        Console.WriteLine($"[Check] Restored scene {device.Statistics}, renderer {rendererBytes} -> {device.Landscape!.BufferBytes} B");
        Check(device.Landscape!.BufferBytes == rendererBytes && device.Statistics.Instances == 1);
        // Shared upload storage retains at most one empty 1 MB page after a large upload.
        Check(device.Statistics.BufferCapacity <= capacity + 1024 * 1024);
        Check(CoastFixture.Difference(restored, beauty) < 0.0001);
        scene.Delete(cube);
        Check(CoastFixture.Difference(Draw(), background) < 0.0001 && device.RayTriangles == 0);
        settings.Enabled = false;
        Draw();
        Check(device.ActiveCoast == null && device.Landscape == null);
        settings.Enabled = true;
        Check(CoastFixture.Difference(Draw(), background) < 0.0001);

        camera.Orthographic = true;
        camera.Height = 6;
        settings.View = CoastView.Motion;
        var card = scene.CreateMesh(Primitive.Cube, scene.CreateMaterial("Motion reference"));
        card.Transform.Scale = new(3,3,0.25f);
        lighting.Occlusion = AmbientOcclusion.Off;
        lighting.RayGI = false;
        lighting.Shadows = ShadowFilter.Hard;
        foreach (var mode in new[] { Reconstruction.TAA, Reconstruction.TAAU })
        {
            film.Reconstruction = mode;
            film.Scale = 0.63f;
            float peak = 0;
            foreach (int distance in new[] { 2, 32, 128 })
            {
                card.Transform.Position = new(0,0,4-distance);
                Draw();
                for (int i = 0; i < 16; i++)
                {
                    var value = Draw()[center];
                    float error = Vector2.Distance(new(value.X, value.Y), new(0.5f)) / 25;
                    peak = Math.Max(peak, error * w);
                }
            }
            Console.WriteLine($"[Check] Orthographic {mode} at 2, 32, 128 m, static velocity error <= {peak:F5} px");
            Check(peak < 0.02f);
        }

        // Each parallel ray starts at a different height, with identical distance to the plane.
        film.Reconstruction = Reconstruction.Native;
        camera.Height = 20;
        camera.Node.Transform.Position = new(0,14,4);
        card.Transform.Scale = new(40,22,0.25f);
        card.Transform.Position = new(0,14,-124.125f);
        settings.View = CoastView.Depth;
        var depth = Draw();
        settings.DebugFeature = F.HeightFog;
        var fog = Draw();
        double maxFog = 0;
        for (int row = 1; row < h; row += 7)
        {
            float y = 14 + camera.Height * (0.5f - (row + 0.5f)/h);
            double expected = 1 - Math.Exp(-0.00185 * sky.HeightFog * Math.Exp(-0.028*y) * 128);
            foreach (int col in new[] { 1, w/2, w-2 })
            {
                Check(Math.Abs(depth[w*row+col].X - (1-Math.Exp(-128.0/65))) < 0.001);
                maxFog = Math.Max(maxFog, Math.Abs(fog[w*row+col].Y - expected));
            }
        }
        Console.WriteLine($"[Check] Orthographic height fog max error {maxFog:F6}");
        Check(maxFog < 0.001);
    }

    public static void MeshOrder(string? directory)
    {
        using var scene = new SceneWorld();
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var device = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        const int size = 128;
        using var target = new FloatRenderTarget(device, size, size);
        var camera = scene.Add<Camera>(scene.Create("Camera"));
        camera.Node.Transform.Position = new(0, 0, 4);
        scene.Settings.MainCamera = camera;
        var settings = scene.Create("Settings");
        var world = scene.Add<Coast>(settings);
        world.Animate = false;
        world.View = CoastView.Albedo;
        var film = scene.Add<CoastFilm>(settings);
        film.Reconstruction = Reconstruction.Native;
        film.AutoExposure = false;
        film.FilmGrain = 0;
        var mat = scene.CreateMaterial("Coplanar");
        int count = 0;
        Vector4[] Draw(bool indirect)
        {
            world.SetFeature(F.GPUDriven, indirect);
            frame.Build(scene, 1);
            var image = target.DrawScene(frame).ToArray();
            Check(device.Landscape!.IndirectInstances == (indirect ? frame.OpaqueCount : 0));
            return image;
        }

        int mismatches = 0;
        foreach (int length in new[] { 31, 32, 33, 63, 64, 65, 257, 1025, 2049 })
        {
            for (; count < length; count++)
            {
                var box = scene.CreateMesh(Primitive.Cube, mat);
                box.Get<MeshRenderer>()!.TintOverride = new(count == 0 ? 1 : 0, count / 1024f, (count % 64) / 64f, 1);
            }
            world.SetFeature(F.OcclusionCulling, false);
            var cpu = Draw(false);
            Check(cpu[(size * size + size) / 2] != cpu[0]);
            var colors = new HashSet<Vector4>();
            float error = 0;
            for (int i = 0; i < 8; ++i)
            {
                world.SetFeature(F.OcclusionCulling, i >= 4);
                var gpu = Draw(true);
                colors.Add(gpu[(size * size + size) / 2]);
                error = Math.Max(error, MaxError(cpu, gpu));
                if (directory != null && i == 0) VisibilityCases.Save(directory, $"Order{length}", gpu, size, size);
            }
            Console.WriteLine($"[Mesh order] {count} instances, {colors.Count} colors, max error {error:F6}");
            if (error > 1e-4f) mismatches++;
        }
        Check(mismatches == 0);
    }

    public static void MeshVisibility(string? directory, string? profile = null)
    {
        using var scene = new SceneWorld();
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var device = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf, profile);
        const int w = 513, h = 289;
        using var target = new FloatRenderTarget(device, w, h);
        var camera = scene.Add<Camera>(scene.Create("Camera"));
        camera.Node.Transform.Position = new(0,0,4);
        scene.Settings.MainCamera = camera;
        var node = scene.Create("Settings");
        var world = scene.Add<Coast>(node);
        var film = scene.Add<CoastFilm>(node);
        film.Reconstruction = Reconstruction.Native;
        film.FilmGrain = 0;
        film.AutoExposure = false;
        var mat = scene.CreateMaterial("Instances");
        var wall = scene.CreateMesh(Primitive.Cube, mat);
        wall.Transform.Scale = new(2.5f, 2.5f, 0.1f);
        wall.Get<MeshRenderer>()!.TintOverride = new(0.9f,0.15f,0.05f,1);
        var sphere = scene.CreateMesh(Primitive.Sphere, mat);
        sphere.Transform.Position = new(2.1f,0,0.3f);
        sphere.Transform.Scale = new(0.3f);
        sphere.Get<MeshRenderer>()!.TintOverride = new(0.14f,0.9f,0.1f,1);
        var cubes = new List<GameObject>();
        for (int i = 0; i < 4096; i++)
        {
            var box = scene.CreateMesh(Primitive.Cube, mat);
            box.Transform.Position = i < 2048
                ? new((i%64-31.5f)*0.037f,(i/64-15.5f)*0.064f,-2.2f)
                : new(12 + i%64, i/64-32, -3);
            box.Transform.Scale = new(0.027f,0.047f,0.03f);
            box.Get<MeshRenderer>()!.TintOverride = new(i%7/7f,0.42f,i%19/19f,1);
            cubes.Add(box);
        }

        Vector4[] Draw(bool gpu)
        {
            world.SetFeature(F.GPUDriven, gpu);
            frame.Build(scene,(float)w/h);
            var pixels = target.DrawScene(frame).ToArray();
            Check(pixels.All(p => float.IsFinite(p.LengthSquared()) && p.W == 1));
            Check(device.Landscape!.IndirectInstances == (gpu ? frame.OpaqueCount : 0));
            return pixels;
        }
        world.View = CoastView.Albedo;
        var cpu = Draw(false);
        Check(device.Statistics is { Instances: 2050, Culled: 2048 });
        var gpu = Draw(true);
        Console.WriteLine($"[Check] {profile ?? "default"} {device.Statistics.Instances} visible, {device.OccludedInstances} occluded, {device.Statistics.Culled} culled, max error {MaxError(cpu,gpu):F6}");
        Check(device.Statistics is { Instances: 2, Culled: 4096 } && device.OccludedInstances == 2048);
        Check(MaxError(cpu,gpu) < 0.0001);
        Check(gpu.Any(p => p.Y>0.8f && p.X<0.2f));
        if (directory != null) VisibilityCases.Save(directory,"MeshCulling",gpu,w,h);
        world.SetFeature(F.HiZ,false);
        var full = Draw(true);
        Check(MaxError(cpu,full) < 0.0001 && device.OccludedInstances > 0);
        world.SetFeature(F.HiZ,true);
        world.SetFeature(F.OcclusionCulling,false);
        Check(MaxError(cpu,Draw(true)) < 0.0001 && device.Statistics.Instances == 2050);
        world.SetFeature(F.FrustumCulling,false);
        Check(MaxError(cpu,Draw(true)) < 0.0001 && device.Statistics.Instances == 4098);
        world.SetFeature(F.OcclusionCulling,true);
        world.SetFeature(F.FrustumCulling,true);
        wall.Transform.Position = new(12,0,0);
        Check(MaxError(Draw(false), Draw(true)) < 0.0001 && device.Statistics.Instances == 2049);
        Check(device.OccludedInstances == 0);
        wall.Transform.Position = default;
        wall.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.64f);
        camera.Orthographic = true;
        Check(MaxError(Draw(false),Draw(true)) < 0.0001);
        camera.Orthographic = false;
        for (int i=0; i<8; i++)
        {
            camera.Node.Transform.Position = new(i*0.35f-1.2f,0,4);
            world.SetFeature(F.RenderGraph, i%2==0);
            Check(MaxError(Draw(false),Draw(true)) < 0.0001, $"Compaction mismatch at step {i}.");
        }
        world.View = CoastView.Beauty;
        world.DebugFeature = F.GPUDriven;
        var view = Draw(true);
        Check(CoastFixture.Difference(view,Draw(false)) > 0.00001);
        if (directory != null) VisibilityCases.Save(directory,"MeshCommands",view,w,h);
        world.DebugFeature = F.None;
        foreach (var box in cubes) box.Active = false;
        Draw(true);
        ulong before = device.Landscape!.DrawCommands.Size;
        target.DrawScene(frame,120);
        Check(device.Landscape.DrawCommands.Size < before && device.Landscape.IndirectInstances == 2);
        foreach (var box in cubes) box.Active = true;
        Draw(true);
        Check(device.Landscape.DrawCommands.Size == before && device.Landscape.IndirectInstances == 4098);
    }

    private static float MaxError(Vector4[] a, Vector4[] b)
    {
        float error = 0;
        for (int i = 0; i < a.Length; i++) error = Math.Max(error, Vector4.Distance(a[i], b[i]));
        return error;
    }
}
