using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using BufferRanges;
using RuntimeProfiling;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Rendering;
using Toy3D.Scenes;
using Toy3D.Scripts;
using VulkanMemory;

try
{
#if DEBUG
    if (!args.Contains("--renderdoc") && Toy3D.HotReload.DevelopmentSession.Run(args) is int exitCode) return exitCode;
#endif
    if (args is ["--create-account", var name, var accountPath])
    {
        MatchAccount.Create(name, accountPath);
        Console.WriteLine("[Match] Local identity created. Keep your account file private.");
        return 0;
    }
    if (args is ["--lobby", ..]) return DedicatedServer.Lobby(args);
    if (args is ["--relay", ..]) return DedicatedServer.Relay(args);
    string content = Path.Combine(AppContext.BaseDirectory, "Content");
    bool packaged = File.Exists(Path.Combine(content, ProjectPaths.SettingsFile));
    if (packaged)
        args = ["--project", content, .. args];
    string? documentPath = null;
    ProjectPaths? project = null;
    bool threeD = false;
    bool showcase = args.Length == 0 || args[0] is "--showcase" or "--no-ui";
    bool physics = args is ["--physics", ..];
    if (args is ["--showcase" or "--triangle" or "--physics", ..]) args = args[1..];
    if (showcase || physics)
    {
        documentPath = Path.Combine(AppContext.BaseDirectory, "resources", physics ? "Impact.toy3d" : "Headland.toy3d");
        threeD = true;
    }
    else if (args is ["--project", var root, ..])
    {
        project = new(root);
        threeD = true;
        args = args[2..];
    }
    if (project != null && args is ["--list-scenes"])
    {
        foreach (var entry in AssetCatalog.Open(project).Entries.Where(e => e.Kind == AssetKind.Scene)
            .OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase))
        {
            bool startup = string.Equals(entry.Path, project.Settings.StartupScene, StringComparison.OrdinalIgnoreCase);
            Console.WriteLine($"{(startup ? "*" : " ")} {entry.Path}");
        }
        return 0;
    }
    if (!physics && args is ["--scene", var path, ..])
    {
        if (project != null && (packaged || !Directory.Exists(project.Sources)))
            project = project.WithStartupScene(path);
        else
        {
            documentPath = project == null ? path : ProjectPaths.Resolve(project.Sources, path);
            threeD = !SceneLoading.IsTriangle(documentPath);
            if (threeD) project ??= SceneLoading.FindProject(documentPath);
        }
        args = args[2..];
    }
    else if (!physics && project == null && args is ["--demo", ..])
    {
        threeD = true;
        args = args[1..];
    }
    string? mode = null, invite = null, account = null;
    string playlist = "default";
    System.Net.IPEndPoint? endpoint = null;
    if (args is ["--queue", var lobby, "--account", var player, ..])
    {
        if (project == null) throw new ArgumentException("Choose a networked project.");
        mode = args[0];
        account = player;
        invite = lobby;
        args = args[4..];
        if (args is ["--playlist", var queue, ..])
        {
            playlist = queue;
            args = args[2..];
        }
    }
    else if (args is ["--join-room", var invitation, ..])
    {
        if (!threeD) throw new ArgumentException("Choose a 3D project.");
        mode = args[0];
        invite = invitation;
        args = args[2..];
    }
    else if (args is ["--host" or "--join" or "--server" or "--host-room" or "--server-room", var address, ..])
    {
        if (!threeD || !System.Net.IPEndPoint.TryParse(address, out endpoint) || endpoint.Port == 0)
            throw new ArgumentException("Choose a 3D project and IP:port.");
        mode = args[0];
        args = args[2..];
        if (args is ["--invite", var file, ..])
        {
            invite = file;
            args = args[2..];
        }
        bool room = mode is "--host-room" or "--server-room";
        if (room && invite == null) throw new ArgumentException("A room requires --invite new.toyinvite.");
        if (mode is "--server" or "--server-room")
        {
            if (project == null || documentPath != null) throw new ArgumentException("Dedicated server requires a startup project.");
            return DedicatedServer.Run(project, endpoint, args, invite, room);
        }
    }
    SplitLayout? split = null;
    if (args is ["--split", ..])
    {
        if (!threeD || mode != null) throw new ArgumentException("Split screen requires a local 3D scene.");
        bool stacked = args is [_, "stacked", ..];
        split = stacked ? SplitLayout.Stacked : SplitLayout.SideBySide;
        args = args[(stacked ? 2 : 1)..];
    }
    bool hideUI = args is ["--no-ui", ..];
    if (hideUI) args = args[1..];
    var strategy = BufferAlgorithms.Tlsf;
    if (args is ["--allocator", ..])
    {
        strategy = args.Length > 1 ? args[1] switch
        {
            "tlsf" => BufferAlgorithms.Tlsf,
            "first-fit" => BufferAlgorithms.FirstFit,
            "linear" => BufferAlgorithms.Linear,
            "buddy" => BufferAlgorithms.Buddy,
            _ => throw new ArgumentException("Expected --allocator tlsf|first-fit|linear|buddy."),
        } : throw new ArgumentException("Missing --allocator value.");
        args = args[2..];
    }
    var keywords = new List<string>();
    while (args.Length > 0 && args[0].StartsWith("-D", StringComparison.Ordinal))
    {
        keywords.Add(args[0][2..]);
        args = args[1..];
    }
    var capture = CaptureRun.Parse(args);
    if (!threeD && capture?.RenderDocPath != null) throw new ArgumentException("Choose a 3D scene for --renderdoc.");
    using var session = new ProfileSession();
    Run(capture, new FrameProfiler(session.Profiler), strategy, keywords, documentPath, threeD, project,
        !hideUI && (capture is null or { RenderDocPath: not null } || showcase || physics), physics, mode, endpoint, invite, split, account, playlist);
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception);
    return Environment.ExitCode = 1;
}

static void Run(CaptureRun? capture, FrameProfiler frames, AllocationStrategy strategy,
    IReadOnlyCollection<string> keywords, string? documentPath, bool threeD, ProjectPaths? project, bool showUI, bool physics,
    string? mode, System.Net.IPEndPoint? endpoint, string? invite, SplitLayout? split, string? account, string playlist)
{
    using var document = threeD ? null : new TriangleDocument();
    using var assets = threeD ? new AssetManager(project) : null;
    using var world = !threeD ? null : documentPath != null ? SceneWorld.Load(documentPath) :
        project != null ? SceneLoading.Startup(project, assets!) : SceneWorld.Demo();
    using var frame = threeD ? new SceneFrame(assets!, ProjectRenderPipeline.Asset) : null;
    if (frame != null) frame.SplitOverride = split;
    if (documentPath != null) document?.Load(documentPath);
    if (keywords.Count > 0)
    {
        document?.SelectKeywords(keywords);
        if (world != null) foreach (var mat in world.Materials) mat.Keywords = [.. keywords];
    }
    if (project != null) Console.WriteLine($"[Game] {project.Settings.Name} · {world!.Settings.Name}");
    if (world != null && project != null) world.Input.Load(project);
    var controls = world?.Settings.GameMenu == true && project != null && documentPath == null
        ? new ControlProfile(world.Input, GameSession.ProfileDirectory(assets!.Catalog[project.Settings.StartupScene!].Id))
        : null;
    using var network = mode switch
    {
        "--host" => Multiplayer.Host(world!, endpoint!, invite),
        "--join" => Multiplayer.Connect(world!, endpoint!, invite),
        "--host-room" => Multiplayer.HostRoom(world!, endpoint!, invite!),
        "--join-room" => Multiplayer.JoinRoom(world!, invite!),
        "--queue" => Match(),
        _ => null,
    };
    Multiplayer Match()
    {
        using var quit = new CancellationTokenSource();
        void Cancel(object? sender, ConsoleCancelEventArgs e) { e.Cancel = true; quit.Cancel(); }
        Console.CancelKeyPress += Cancel;
        try
        {
            Console.WriteLine("[Match] Searching for up to 60 seconds. Ctrl+C to cancel.");
            return Multiplayer.QueueAsync(world!, invite!, account!, playlist, assets, quit.Token).GetAwaiter().GetResult();
        }
        finally { Console.CancelKeyPress -= Cancel; }
    }
    if (network?.PartnerName != null)
        Console.WriteLine($"[Match] {network.AccountName} · {(network.Server ? "host" : "guest")} · playing with {network.PartnerName}");
    else if (network != null) Console.WriteLine($"[Network] {mode} {network.Endpoint} · {(network.Secure ? "TLS invitation" : "trusted LAN")}");
    bool controlled = world?.Nodes.Any(n => n.Get<CharacterMotor>() != null || n.Get<Vehicle>() != null) == true;
    var game = network == null && controls != null ? new GameSession(world!, assets!, project!) : null;
    var coast = controlled || game != null ? null : CoastControls.Create(world);
    using var objectives = world?.Nodes.Any(n => n.Get<Collectible>() != null) == true ? new ObjectiveHud(world, network, game) : null;
    var options = WindowOptions.DefaultVulkan;
    var title = threeD ? $"Toy3D  ·  {project?.Settings.Name ?? world?.Settings.Name ?? "3D Scene"}" : "Toy3D Vulkan Triangle";
    options.Title = title;
    options.Size = coast == null && !controlled ? new Vector2D<int>(960, 540) : new Vector2D<int>(1600, 900);
    if (world?.Settings is { PathTracing: true, MainCamera.AspectRatio: > 0 } settings)
    {
        float aspect = settings.MainCamera.AspectRatio;
        options.Size = new(Math.Max(1, (int)MathF.Round(1024 * Math.Min(1, aspect))),
            Math.Max(1, (int)MathF.Round(1024 / Math.Max(1, aspect))));
    }
    options.FramesPerSecond = 60;
    options.UpdatesPerSecond = 60;
    if (game != null)
    {
        options.Size = new(game.Settings.Width, game.Settings.Height);
        options.FramesPerSecond = game.Settings.FrameLimit;
        options.WindowState = game.Settings.Fullscreen ? WindowState.Fullscreen : WindowState.Normal;
    }

    using var window = Window.Create(options);
    window.Initialize();

    var surface = window.VkSurface ?? throw new InvalidOperationException("The window has no Vulkan surface provider.");
    using var renderer = document == null ? null : TriangleRenderer.CreateForWindow(surface, frames, strategy, document.Variant);
    using var scene = world == null ? null : SceneRenderer.CreateForWindow(surface, frames, strategy);
    if (capture?.RenderDocPath != null) Toy3D.Vulkan.RenderDocCapture.CheckLayer();
    using var engine = new EngineHost(log: entry =>
        (entry.Severity == LogSeverity.Error ? Console.Error : Console.Out).WriteLine($"[{entry.Category}] {entry.Message}"));
    using var demo = physics ? new ImpactDemo(world!, engine) : null;
    using var panel = showUI && !physics && coast != null ? new RenderPanel(world!, coast.Controls, scene!.IsCanvasPointVisible) : null;
    bool nextVariant = false;
    using var input = window.CreateInput();
    if (panel != null) PanelInput.Connect(panel, input, window);
    using var menu = game == null || !showUI ? null : new GameMenu(game, controls!, engine, settings =>
    {
        window.WindowState = settings.Fullscreen ? WindowState.Fullscreen : WindowState.Normal;
        if (!settings.Fullscreen) window.Size = new(settings.Width, settings.Height);
        window.FramesPerSecond = settings.FrameLimit;
    }, window.Close);
    using var gameInput = world == null ? null : new GameInput(world.Input, input, window, menu);
    foreach (var keyboard in input.Keyboards)
    {
        keyboard.KeyDown += (device, key, _) =>
        {
            if (menu != null && (key == Key.Escape || menu.Visible)) return;
            if (demo != null && capture == null)
            {
                if (key == Key.R) demo.Replay();
                if (key == Key.Space) demo.TogglePause();
                if (key == Key.Period) demo.Step();
            }
            if (panel != null && PanelInput.HandleKey(panel, device, key)) return;
            if (capture == null && coast?.Press(key) == true) panel?.Canvas.Invalidate();
            if (key == Key.F8 && capture == null && frame != null && network == null)
            {
                var rig = (game?.World ?? world!).Settings.MainCamera?.Node.Get<SplitScreen>();
                if (controlled || rig != null)
                {
                    var layout = frame.SplitOverride ?? (rig is { Enabled: true } ? rig.Layout : SplitLayout.Single);
                    frame.SplitOverride = layout switch
                    {
                        SplitLayout.Single => SplitLayout.SideBySide,
                        SplitLayout.SideBySide => SplitLayout.Stacked,
                        _ => SplitLayout.Single,
                    };
                }
            }
            if (key == Key.V) nextVariant = true;
            strategy = key switch
            {
                Key.F1 => BufferAlgorithms.Tlsf,
                Key.F2 => BufferAlgorithms.FirstFit,
                Key.F3 => BufferAlgorithms.Linear,
                Key.F4 => BufferAlgorithms.Buddy,
                _ => strategy,
            };
        };
    }
    if (world != null)
    {
        world.Audio.OutputEnabled = true;
        if (game != null) engine.Add(game);
        else engine.Add(new SceneSimulation(world, assets, network));
    }
    else engine.Add(new PlayerScene(document!, renderer!));
    engine.Start();
    if (demo != null) Console.WriteLine("[Physics] R replay · Space pause/resume · Period step");
    double previous = 0;
    window.Render += _ =>
    {
        double now = window.Time;
        double delta = Math.Max(0, now - previous);
        if (coast != null && capture == null && input.Keyboards.Count > 0 && panel?.BlocksCamera != true)
            coast.Fly(input.Keyboards[0], (float)delta, panel?.Canvas.Focused?.StartsWith("parameter/", StringComparison.Ordinal) != true);
        engine.Tick(delta);
        if (network?.MatchEnded == true)
        {
            Console.WriteLine("[Match] Partner left or connection lost.");
            window.Close();
            return;
        }
        previous = now;
        if (nextVariant && renderer != null)
        {
            var definition = renderer.Shader.Definition;
            var index = (renderer.Variant.Index + 1) % definition.VariantCount;
            renderer.SelectVariant(document!.SelectKeywords(definition.Variant(index).EnabledKeywords));
            nextVariant = false;
        }
        if (strategy != (scene?.Strategy ?? renderer!.Strategy))
        {
            renderer?.SwitchStrategy(strategy);
            scene?.SwitchStrategy(strategy);
            ShowStrategy();
        }
        var size = window.FramebufferSize;
        if (window.WindowState == WindowState.Minimized || size.X <= 0 || size.Y <= 0) return;
        if (scene == null) renderer!.RenderWindow(size);
        else
        {
            using (frames.Profiler.Begin("BuildScene")) frame!.Build(game?.World ?? world!, (float)size.X / size.Y);
            if (panel != null)
            {
                using var scope = frames.Profiler.Begin("BuildUI");
                panel.AddTo(frame, size.X, size.Y, scene.ActiveCoast, (float)size.X / Math.Max(1, window.Size.X));
            }
            if (showUI) demo?.AddTo(frame, size.X, size.Y);
            if (showUI && menu?.Visible != true) objectives?.AddTo(frame, size.X, size.Y);
            menu?.AddTo(frame, size.X, size.Y);
            if (capture?.Due(scene.FramesPresented) == true)
            {
                scene.CaptureFrame(frame, size.X, size.Y, capture.RenderDocPath!);
                Console.WriteLine($"[RenderDoc] Frame {scene.FramesPresented} · {capture.RenderDocPath}");
            }
            else scene.Render(frame, size.X, size.Y);
        }
    };
    window.Closing += () =>
    {
        if (network != null)
        {
            Console.WriteLine($"[Network] Slot {network.LocalSlot} · snapshots {network.Snapshots}");
            CaptureRun.ReportNetwork(network.Statistics);
        }
        if (capture is { RenderDocPath: null } && (game?.World ?? world) is { } active)
        {
            if (frame != null)
                Console.WriteLine($"[Instances] {frame.InstanceQueueBytes} B CPU queue reserved across {frame.ViewCount} view(s)");
            if (active.Physics.LastStep is { Step: > 0 } step) CaptureRun.ReportPhysics(step);
            CaptureRun.ReportAudio(active.Audio.Statistics);
            CaptureRun.ReportParticles(active.GetCpuParticleStatistics(), scene?.LastParticles ?? default);
        }
    };
    window.FramebufferResize += _ =>
    {
        renderer?.RequestResize();
        scene?.RequestResize();
    };

    void ShowStrategy()
    {
        window.Title = $"{title} [{strategy.Name}]";
        Console.WriteLine($"[Buffer allocator] {strategy.Name} (F1 TLSF, F2 First Fit, F3 Linear, F4 Buddy)");
    }

    Console.WriteLine($"Toy3D | {RuntimeInformation.FrameworkDescription} | {scene?.DeviceName ?? renderer!.DeviceName}");
    ShowStrategy();
    ExceptionDispatchInfo? frameError = null;
    window.Run(() =>
    {
        try
        {
            window.IsEventDriven = window.WindowState == WindowState.Minimized;
            using (frames.MeasureEvents())
            {
                window.DoEvents();
            }
            if (!window.IsClosing)
            {
                using (frames.MeasureUpdate())
                {
                    window.DoUpdate();
                }
                window.DoRender();
                capture?.Advance(window, scene?.FramesPresented ?? renderer!.FramesPresented, frames.Profiler);
            }
        }
        catch (Exception exception)
        {
            // GLFW can invoke this loop from a native refresh callback.
            frameError = ExceptionDispatchInfo.Capture(exception);
            window.Close();
        }
    });
    frameError?.Throw();
    if (capture?.RenderDocPath is { } path && !File.Exists(path))
        throw new IOException("Player closed before the requested frame was captured.");
    if (!physics && coast != null && scene != null)
        Console.WriteLine($"[{world!.Settings.Name}] {scene.ResidentPages} pages · {scene.OccludedInstances} occluded · " +
            $"{scene.GrassClusters} grass tufts · {scene.Impostors} impostors · DLSS={scene.DlssActive} · {scene.GeneratedFrames} generated");
    if (demo != null) Console.WriteLine($"[Physics] {world!.Physics.ActorCount} actors · {world.Physics.Steps} steps · {demo.Hits} ball contacts");
    if (scene != null) Console.WriteLine($"[Scene] {scene.FramesPresented} frames · {frame!.ViewCount} view(s) · {scene.Statistics}");
}

internal sealed class PlayerScene(TriangleDocument document, TriangleRenderer renderer) : IEngineModule
{
    private SceneScript? _script;

    public void Start(EngineHost engine) =>
        _script = new SceneScript(engine.Post, _ => { }, (message, error) =>
            engine.Log(error ? LogSeverity.Error : LogSeverity.Info, "Scripts", message));

    public void Update(in FrameTime time)
    {
        renderer.Visible = document.Triangle.Visible;
        renderer.Transform = _script!.Evaluate(document.Triangle.Transform(), time.ElapsedSeconds, preview: false);
    }

    public void Stop() => _script?.Dispose();
}
