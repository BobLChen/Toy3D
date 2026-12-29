using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using RuntimeProfiling;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Toy3D;

try
{
    var capture = CaptureRun.Parse(args);
    using var session = new ProfileSession();
    Run(capture, new FrameProfiler(session.Profiler));
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception);
    return 1;
}

static void Run(CaptureRun? capture, FrameProfiler frames)
{
    var options = WindowOptions.DefaultVulkan;
    options.Title = "Toy3D Vulkan Triangle";
    options.Size = new Vector2D<int>(960, 540);
    options.FramesPerSecond = 60;
    options.UpdatesPerSecond = 60;

    using var window = Window.Create(options);
    window.Initialize();

    using var renderer = new TriangleRenderer(window, frames);
    window.Render += renderer.Render;
    window.FramebufferResize += renderer.FramebufferResized;

    Console.WriteLine($"Toy3D | {RuntimeInformation.FrameworkDescription} | {renderer.DeviceName}");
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
