using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Toy3D;

try
{
    var capture = CaptureRun.Parse(args);
    var trace = RenderTrace.Log;
    if (trace.IsEnabled())
    {
        trace.Session(Stopwatch.Frequency);
    }
    using var gc = trace.IsEnabled() ? new RuntimeGcListener() : null;
    long presented = Run(capture, trace);
    if (trace.IsEnabled())
    {
        trace.CaptureFinished(presented, GC.GetTotalAllocatedBytes(), trace.Errors);
    }
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception);
    return 1;
}

static long Run(CaptureRun? capture, RenderTrace trace)
{
    var options = WindowOptions.DefaultVulkan;
    options.Title = "Toy3D Vulkan Triangle";
    options.Size = new Vector2D<int>(960, 540);
    options.FramesPerSecond = 60;
    options.UpdatesPerSecond = 60;

    using var window = Window.Create(options);
    window.Initialize();

    using var renderer = new TriangleRenderer(window);
    window.Render += renderer.Render;
    window.FramebufferResize += renderer.FramebufferResized;

    Console.WriteLine($"Toy3D | {RuntimeInformation.FrameworkDescription} | {renderer.DeviceName}");
    ExceptionDispatchInfo? frameError = null;
    window.Run(() =>
    {
        try
        {
            window.IsEventDriven = window.WindowState == WindowState.Minimized;
            var before = trace.IsEnabled() ? Stopwatch.GetTimestamp() : 0;
            window.DoEvents();
            if (!window.IsClosing)
            {
                var afterEvents = before != 0 ? Stopwatch.GetTimestamp() : 0;
                window.DoUpdate();
                if (before != 0)
                {
                    trace.Poll(before, afterEvents);
                }
                window.DoRender();
                capture?.Advance(window, renderer.FramesPresented);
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
    return renderer.FramesPresented;
}
