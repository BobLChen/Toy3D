using System.Runtime.InteropServices;
using System.Text;
using Silk.NET.Vulkan;

namespace Toy3D.Vulkan;

/// <summary>Opt-in Windows Vulkan capture. Only talks to a layer already loaded by the Vulkan loader.</summary>
public static unsafe class RenderDocCapture
{
    private static readonly object Gate = new();
    private static bool _capturing;
    public static bool Enabled => OperatingSystem.IsWindows() &&
        Environment.GetEnvironmentVariable("ENABLE_VULKAN_RENDERDOC_CAPTURE") == "1";

    /// <summary>Call before initializing Vulkan in a dedicated capture process.</summary>
    public static void Enable()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("RenderDoc capture requires Windows.");
        Environment.SetEnvironmentVariable("ENABLE_VULKAN_RENDERDOC_CAPTURE", "1");
    }

    public static string CheckDestination(string file)
    {
        string path = Path.GetFullPath(file);
        if (!string.Equals(Path.GetExtension(path), ".rdc", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(path).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !Directory.Exists(Path.GetDirectoryName(path)) || Path.Exists(path))
            throw new IOException("Select a new .rdc file in an existing directory.");
        return path;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string module);

    // Stable function table offsets in renderdoc_app.h, RENDERDOC_API_1_4_0.
    private readonly struct Api(nint* functions)
    {
        public void Template(string path)
        {
            fixed (byte* value = Encoding.UTF8.GetBytes(path + "\0"))
                ((delegate* unmanaged[Cdecl]<byte*, void>)functions[11])(value);
        }

        public string Template() =>
            Marshal.PtrToStringUTF8(((delegate* unmanaged[Cdecl]<nint>)functions[12])()) ?? "";
        public uint Count => ((delegate* unmanaged[Cdecl]<uint>)functions[13])();
        public bool Active => ((delegate* unmanaged[Cdecl]<uint>)functions[20])() != 0;
        public void Start(nint device) => ((delegate* unmanaged[Cdecl]<nint, nint, void>)functions[19])(device, 0);
        public bool End(nint device) => ((delegate* unmanaged[Cdecl]<nint, nint, uint>)functions[21])(device, 0) != 0;
        public void Discard(nint device) => ((delegate* unmanaged[Cdecl]<nint, nint, uint>)functions[24])(device, 0);

        public string PathAt(uint index)
        {
            var get = (delegate* unmanaged[Cdecl]<uint, byte*, uint*, ulong*, uint>)functions[14];
            uint length = 0;
            if (get(index, null, &length, null) == 0 || length is 0 or > 131072)
                throw new IOException("No capture returned by RenderDoc.");
            byte[] path = new byte[length + 1];
            fixed (byte* p = path)
                if (get(index, p, null, null) == 0) throw new IOException("Cannot read capture path.");
            return Encoding.UTF8.GetString(path.AsSpan(0, Array.IndexOf(path, (byte)0)));
        }

        public static Api Open()
        {
            nint module = OperatingSystem.IsWindows() ? GetModuleHandleW("renderdoc.dll") : 0;
            nint* table = null;
            if (module == 0 || !NativeLibrary.TryGetExport(module, "RENDERDOC_GetAPI", out nint address) ||
                ((delegate* unmanaged[Cdecl]<int, nint**, int>)address)(10400, &table) != 1 || table == null)
                throw new NotSupportedException("Enable the installed RenderDoc Vulkan layer before starting Toy3D.");
            return new(table);
        }
    }

    /// <summary>Check after creating the renderer to fail a scripted run before the warmup.</summary>
    public static void CheckLayer() => _ = Api.Open();

    internal static void Record(Instance instance, string file, Action render)
    {
        string path = CheckDestination(file);
        string prefix = Path.Combine(Path.GetDirectoryName(path)!, "Toy3D-" + Guid.NewGuid().ToString("N"));
        lock (Gate)
        {
            var api = Api.Open();
            if (_capturing || api.Active) throw new InvalidOperationException("A RenderDoc capture is already running.");
            uint index = api.Count;
            string previous = api.Template();
            // RENDERDOC_DEVICEPOINTER_FROM_VKINSTANCE uses the dispatch table pointer.
            nint device = *(nint*)instance.Handle;
            _capturing = true;
            try
            {
                api.Template(prefix);
                api.Start(device);
                if (!api.Active) throw new IOException("RenderDoc could not start a capture for this Vulkan instance.");
                try
                {
                    render();
                    if (!api.End(device)) throw new IOException("RenderDoc did not finish writing the capture.");
                }
                catch
                {
                    if (api.Active) api.Discard(device);
                    throw;
                }
                string saved = Path.GetFullPath(api.PathAt(index));
                if (!saved.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(Path.GetDirectoryName(saved), Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase) ||
                    !saved.EndsWith(".rdc", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("RenderDoc returned an unexpected capture path.");
                File.Move(saved, path);
            }
            finally
            {
                _capturing = false;
                api.Template(previous);
            }
        }
    }
}
