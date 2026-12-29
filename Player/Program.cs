using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using BufferRanges;
using RuntimeProfiling;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Toy3D;
using Toy3D.Scripts;
using VulkanMemory;

try
{
#if DEBUG
    if (Toy3D.HotReload.DevelopmentSession.Run(args) is int exitCode) return exitCode;
#endif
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
    var defines = new Dictionary<string, int>(StringComparer.Ordinal);
    while (args.Length > 0 && args[0].StartsWith("-D", StringComparison.Ordinal))
    {
        if (args[0][2..].Split('=') is not [var name, var text] ||
            !int.TryParse(text, CultureInfo.InvariantCulture, out var value) || !defines.TryAdd(name, value))
            throw new ArgumentException($"Invalid or duplicate macro '{args[0]}'.");
        args = args[1..];
    }
    var capture = CaptureRun.Parse(args);
    using var session = new ProfileSession();
    Run(capture, new FrameProfiler(session.Profiler), strategy, defines);
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception);
    return Environment.ExitCode = 1;
}

static void Run(CaptureRun? capture, FrameProfiler frames, AllocationStrategy strategy, IReadOnlyDictionary<string, int> defines)
{
    var variant = TriangleRenderer.LoadVariant(defines);
    var options = WindowOptions.DefaultVulkan;
    options.Title = "Toy3D Vulkan Triangle";
    options.Size = new Vector2D<int>(960, 540);
    options.FramesPerSecond = 60;
    options.UpdatesPerSecond = 60;

    using var window = Window.Create(options);
    window.Initialize();

    using var renderer = TriangleRenderer.CreateForWindow(
        window.VkSurface ?? throw new InvalidOperationException("The window has no Vulkan surface provider."), frames, strategy, variant);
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
    var updates = new ConcurrentQueue<Action>();
    using var scene = new SceneScript(updates.Enqueue, _ => { },
        (message, error) => (error ? Console.Error : Console.Out).WriteLine($"[Scripts] {message}"));
    window.Render += _ =>
    {
        while (updates.TryDequeue(out var update)) update();
        renderer.Transform = scene.Evaluate(TriangleTransform.Identity, window.Time, preview: false);
        if (nextVariant)
        {
            var definition = renderer.Shader.Definition;
            var index = (renderer.Variant.Index + 1) % definition.VariantCount;
            renderer.SelectVariant(TriangleRenderer.LoadVariant(definition.Variant(index).Defines));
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
