using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Toy3D;

try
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
            window.DoEvents();
            if (!window.IsClosing)
            {
                window.DoUpdate();
                window.DoRender();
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
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception);
    return 1;
}
