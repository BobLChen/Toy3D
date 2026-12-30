using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Toy3D.Vulkan;

/// <summary>Scoped to one device and resolution. Creation and evaluation record commands on the rendering queue.</summary>
internal sealed unsafe class DlssSession : IDisposable
{
    private nint _session;
    public bool Available => _session != 0 && Failure == null;
    public string? Failure { get; private set; }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct View(ImageTarget image, Format format)
    {
        public readonly ulong Image = image.Image.Handle;
        public readonly ulong Handle = image.View.Handle;
        public readonly Format Format = format;
        public readonly uint Width = image.Extent.Width, Height = image.Extent.Height;
    }

    public DlssSession(VulkanContext context)
    {
        string path = AppContext.BaseDirectory;
        context.Api.GetPhysicalDeviceProperties(context.PhysicalDevice, out var properties);
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64 || properties.VendorID != 0x10de)
            Failure = "DLSS needs an NVIDIA adapter and the Windows x64 bridge.";
        else if (!File.Exists(Path.Combine(path, "Toy3DNGX.dll")) || !File.Exists(Path.Combine(path, "nvngx_dlss.dll")))
            Failure = "DLSS SDK absent. Run Tools/Dlss/Build.ps1 and rebuild.";
        else if (!context.SupportsNgxExtensions)
            Failure = "NGX device extensions unavailable in the selected Vulkan profile.";
        else
        {
            try
            {
                var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Toy3D", "NGX");
                Directory.CreateDirectory(cache);
                uint result = DlssOpen(context.Instance.Handle, context.PhysicalDevice.Handle, context.Device.Handle, path, cache, out _session);
                if (result != 1 || _session == 0) Failure = $"NGX startup failed (0x{result:X8}).";
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException
                or IOException or UnauthorizedAccessException)
            {
                Failure = $"DLSS bridge unavailable ({ex.GetType().Name}).";
            }
        }
        if (Failure != null) Console.WriteLine($"[DLSS] {Failure}");
    }

    public bool Resolve(CommandBuffer command, ImageTarget[] targets, int output, Vector2 jitter, float dt, bool reset)
    {
        if (!Available) return false;
        const Format hdr = Format.R16G16B16A16Sfloat;
        View* views = stackalloc View[4]
        {
            new(targets[16], hdr), new(targets[12], Format.D32Sfloat),
            new(targets[13], Format.R16G16Sfloat), new(targets[output], hdr),
        };
        uint result = DlssResolve(_session, command.Handle, views, jitter.X, jitter.Y, Math.Max(1, dt * 1000), reset ? 1 : 0);
        if (result == 1) return true;
        Failure = $"NGX evaluation failed (0x{result:X8}).";
        Console.WriteLine($"[DLSS] {Failure}");
        return false;
    }

    public void Dispose()
    {
        if (_session == 0) return;
        DlssClose(_session);
        _session = 0;
    }

    private const string Library = "Toy3DNGX";
    private const DllImportSearchPath Search = DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32;
    [DllImport(Library, ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(Search)]
    private static extern uint DlssOpen(nint instance, nint gpu, nint device, string path, string cache, out nint session);

    [DllImport(Library, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(Search)]
    private static extern uint DlssResolve(nint session, nint command, View* views, float x, float y, float dt, int reset);

    [DllImport(Library, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(Search)]
    private static extern void DlssClose(nint session);
}
