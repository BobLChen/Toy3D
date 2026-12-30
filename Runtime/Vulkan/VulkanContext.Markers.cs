using System.Text;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.EXT;
using static Toy3D.Vulkan.VulkanApi;

namespace Toy3D.Vulkan;

internal sealed unsafe partial class VulkanContext
{
    private delegate* unmanaged<CommandBuffer, DebugUtilsLabelEXT*, void> _beginLabel;
    private delegate* unmanaged<CommandBuffer, void> _endLabel;

    private HashSet<string> GetInstanceExtensions(byte* layerName)
    {
        var extensions = Enumerate<ExtensionProperties>("vkEnumerateInstanceExtensionProperties",
            (count, list) => Api.EnumerateInstanceExtensionProperties(layerName, count, list), optional: true);
        return ReadExtensionNames(extensions);
    }

    private Result CreateInstance(in InstanceCreateInfo original, out Instance instance)
    {
        if (!RenderDocCapture.Enabled || !GetInstanceExtensions(null).Contains(ExtDebugUtils.ExtensionName))
            return Api.CreateInstance(in original, null, out instance);
        var info = original;
        int count = checked((int)info.EnabledExtensionCount);
        for (int i = 0; i < count; ++i)
            if (System.Runtime.InteropServices.Marshal.PtrToStringUTF8((nint)info.PpEnabledExtensionNames[i]) == ExtDebugUtils.ExtensionName)
                return Api.CreateInstance(in original, null, out instance);
        fixed (byte* debug = "VK_EXT_debug_utils\0"u8)
        fixed (nint* names = new nint[count + 1])
        {
            new ReadOnlySpan<nint>(original.PpEnabledExtensionNames, count).CopyTo(new Span<nint>(names, count));
            names[count] = (nint)debug;
            info.PpEnabledExtensionNames = (byte**)names;
            info.EnabledExtensionCount++;
            return Api.CreateInstance(in info, null, out instance);
        }
    }

    private void InitializeLabels()
    {
        if (!RenderDocCapture.Enabled) return;
        _beginLabel = (delegate* unmanaged<CommandBuffer, DebugUtilsLabelEXT*, void>)(nint)
            Api.GetInstanceProcAddr(_instance, "vkCmdBeginDebugUtilsLabelEXT");
        _endLabel = (delegate* unmanaged<CommandBuffer, void>)(nint)
            Api.GetInstanceProcAddr(_instance, "vkCmdEndDebugUtilsLabelEXT");
    }

    public readonly struct Label(VulkanContext? context, CommandBuffer command) : IDisposable
    {
        public void Dispose()
        {
            if (context != null) context._endLabel(command);
        }
    }

    public Label Mark(CommandBuffer command, string name)
    {
        if (_beginLabel == null || _endLabel == null) return default;
        byte* utf8 = stackalloc byte[256];
        int length = Encoding.UTF8.GetBytes(name.AsSpan(0, Math.Min(name.Length, 85)), new Span<byte>(utf8, 255));
        utf8[length] = 0;
        var label = new DebugUtilsLabelEXT { SType = StructureType.DebugUtilsLabelExt, PLabelName = utf8 };
        _beginLabel(command, &label);
        return new(this, command);
    }
}
