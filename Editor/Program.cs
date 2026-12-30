using Avalonia;
using Avalonia.Vulkan;

namespace Toy3D.Editor;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
#if DEBUG
        if (HotReload.DevelopmentSession.Run(args) is int exitCode) return exitCode;
#endif
        if (args.Contains("--renderdoc")) Toy3D.Vulkan.RenderDocCapture.Enable();
        int result = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return Environment.ExitCode == 0 ? result : Environment.ExitCode;
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Vulkan] })
        .With(new X11PlatformOptions { RenderingMode = [X11RenderingMode.Vulkan] })
        .With(new VulkanOptions
        {
            VulkanInstanceCreationOptions = { ApplicationName = "Toy3D Editor", VulkanVersion = new Version(1, 4, 0) },
            VulkanDeviceCreationOptions = { PreferDiscreteGpu = true },
        })
        .LogToTrace();
}
