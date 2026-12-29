using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using BufferRanges;
using RuntimeProfiling;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Toy3D;
using Toy3D.Core;
using Toy3D.Scripts;
using VulkanMemory;

try
{
#if DEBUG
    if (Toy3D.HotReload.DevelopmentSession.Run(args) is int exitCode) return exitCode;
#endif
    string? documentPath = null;
    if (args is ["--scene", var path, ..])
    {
        documentPath = path;
        args = args[2..];
    }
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
    using var session = new ProfileSession();
    Run(capture, new FrameProfiler(session.Profiler), strategy, keywords, documentPath);
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception);
    return Environment.ExitCode = 1;
}

static void Run(CaptureRun? capture, FrameProfiler frames, AllocationStrategy strategy,
    IReadOnlyCollection<string> keywords, string? documentPath)
{
    using var document = new TriangleDocument();
    if (documentPath != null) document.Load(documentPath);
    if (keywords.Count > 0) document.SelectVariant(TriangleRenderer.LoadVariant(keywords));
    var options = WindowOptions.DefaultVulkan;
    options.Title = "Toy3D Vulkan Triangle";
    options.Size = new Vector2D<int>(960, 540);
    options.FramesPerSecond = 60;
    options.UpdatesPerSecond = 60;

    using var window = Window.Create(options);
    window.Initialize();

    using var renderer = TriangleRenderer.CreateForWindow(
        window.VkSurface ?? throw new InvalidOperationException("The window has no Vulkan surface provider."), frames, strategy, document.Variant);
    bool nextVariant = false;
    using var input = window.CreateInput();
    foreach (var keyboard in input.Keyboards)
    {
        keyboard.KeyDown += (_, key, _) => { if (key == Key.V) nextVariant = true; };
        keyboard.KeyDown += (_, key, _) => strategy = key switch
        {
            Key.F1 => BufferAlgorithms.Tlsf,
            Key.F2 => BufferAlgorithms.FirstFit,
            Key.F3 => BufferAlgorithms.Linear,
            Key.F4 => BufferAlgorithms.Buddy,
            _ => strategy,
        };
    }
    using var engine = new EngineHost(log: entry =>
        (entry.Severity == LogSeverity.Error ? Console.Error : Console.Out).WriteLine($"[{entry.Category}] {entry.Message}"));
    engine.Add(new PlayerScene(document, renderer));
    engine.Start();
    double previous = 0;
    window.Render += _ =>
    {
        double now = window.Time;
        engine.Tick(Math.Max(0, now - previous));
        previous = now;
        if (nextVariant)
        {
            var definition = renderer.Shader.Definition;
            var index = (renderer.Variant.Index + 1) % definition.VariantCount;
            document.SelectVariant(TriangleRenderer.LoadVariant(definition.Variant(index).EnabledKeywords));
            renderer.SelectVariant(document.Variant);
            nextVariant = false;
        }
        if (strategy != renderer.Strategy)
        {
            renderer.SwitchStrategy(strategy);
            ShowStrategy();
        }
        if (window.WindowState != WindowState.Minimized) renderer.RenderWindow(window.FramebufferSize);
    };
    window.FramebufferResize += _ => renderer.RequestResize();

    void ShowStrategy()
    {
        window.Title = $"Toy3D Vulkan Triangle [{strategy.Name}]";
        Console.WriteLine($"[Buffer allocator] {strategy.Name} (F1 TLSF, F2 First Fit, F3 Linear, F4 Buddy)");
    }

    Console.WriteLine($"Toy3D | {RuntimeInformation.FrameworkDescription} | {renderer.DeviceName}");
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
                capture?.Advance(window, renderer.FramesPresented, frames.Profiler);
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
