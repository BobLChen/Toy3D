using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using static Toy3D.Vulkan.VulkanApi;

namespace Toy3D.Vulkan;

internal sealed unsafe partial class VulkanContext
{
    private sealed record DeviceCandidate(
        PhysicalDevice Device, string Name, uint GraphicsFamily, uint PresentFamily,
        HashSet<string> Extensions, int ProfileIndex, bool IsDiscrete, bool Compute);

    private DeviceCandidate SelectPhysicalDevice()
    {
        var devices = Enumerate<PhysicalDevice>("vkEnumeratePhysicalDevices",
            (count, list) => Api.EnumeratePhysicalDevices(_instance, count, list));

        return devices.Select(InspectDevice)
            .OfType<DeviceCandidate>()
            .OrderBy(candidate => candidate.ProfileIndex)
            .ThenByDescending(candidate => candidate.IsDiscrete)
            .FirstOrDefault() ?? throw new InvalidOperationException(
                $"A Vulkan {_profileConfiguration.ApiVersionText} device matching the target and a configured profile is required.");
    }

    private DeviceCandidate? InspectDevice(PhysicalDevice device)
    {
        Api.GetPhysicalDeviceProperties(device, out var properties);
        if (properties.ApiVersion < _profileConfiguration.ApiVersion || !MatchesAdapter(device) ||
            !TryFindQueues(device, out var graphicsFamily, out var presentFamily, out var graphicsFlags))
        {
            return null;
        }

        if (Surface.Handle != 0)
        {
            uint formatCount = 0;
            Check(_surfaceApi.GetPhysicalDeviceSurfaceFormats(device, Surface, ref formatCount, null),
                "vkGetPhysicalDeviceSurfaceFormatsKHR");
            if (formatCount == 0) return null;
        }

        var name = Marshal.PtrToStringUTF8((nint)properties.DeviceName) ?? "Vulkan GPU";
        var extensions = ReadExtensionNames(Enumerate<ExtensionProperties>("vkEnumerateDeviceExtensionProperties",
            (count, list) => Api.EnumerateDeviceExtensionProperties(device, (byte*)null, count, list)));
        var features = default(VulkanFeatureChain);
        VulkanFeatureChain.Link(&features, extensions);
        Api.GetPhysicalDeviceFeatures2(device, &features.Core);

        var mesh = new PhysicalDeviceMeshShaderPropertiesEXT { SType = StructureType.PhysicalDeviceMeshShaderPropertiesExt };
        var vulkan14 = new PhysicalDeviceVulkan14Properties
        {
            SType = StructureType.PhysicalDeviceVulkan14Properties,
            PNext = extensions.Contains(VulkanFeatureChain.MeshShaderExtension) ? &mesh : null,
        };
        var properties2 = new PhysicalDeviceProperties2 { SType = StructureType.PhysicalDeviceProperties2, PNext = &vulkan14 };
        Api.GetPhysicalDeviceProperties2(device, &properties2);
        var limits = new VulkanLimits(properties.Limits.MaxBoundDescriptorSets,
            properties.Limits.TimestampComputeAndGraphics, mesh.MaxMeshWorkGroupInvocations, vulkan14.MaxPushDescriptors);

        for (var i = 0; i < _profileConfiguration.Profiles.Length; i++)
        {
            var profile = _profileConfiguration.Profiles[i];
            if (profile.Features.Contains(VulkanFeature.RayQuery) &&
                (graphicsFlags & QueueFlags.ComputeBit) == 0) continue;
            var missing = profile.MissingRequirement(extensions, &features, limits);
            if (missing is null)
            {
                return new DeviceCandidate(device, name, graphicsFamily, presentFamily, extensions, i,
                    properties.DeviceType == PhysicalDeviceType.DiscreteGpu, (graphicsFlags & QueueFlags.ComputeBit) != 0);
            }
            Console.WriteLine($"[Vulkan profiles] {name} does not satisfy {profile.Name}: {missing}.");
        }
        return null;
    }

    private bool MatchesAdapter(PhysicalDevice device)
    {
        if (_adapter == null) return true;
        var id = new PhysicalDeviceIDProperties { SType = StructureType.PhysicalDeviceIDProperties };
        var info = new PhysicalDeviceProperties2 { SType = StructureType.PhysicalDeviceProperties2, PNext = &id };
        Api.GetPhysicalDeviceProperties2(device, &info);
        if (_adapter.Luid != null && id.DeviceLuidvalid)
            return new ReadOnlySpan<byte>(id.DeviceLuid, (int)Vk.LuidSize).SequenceEqual(_adapter.Luid);
        return _adapter.Uuid != null &&
               new ReadOnlySpan<byte>(id.DeviceUuid, (int)Vk.UuidSize).SequenceEqual(_adapter.Uuid);
    }

    private bool TryFindQueues(PhysicalDevice device, out uint graphics, out uint present, out QueueFlags graphicsFlags)
    {
        graphicsFlags = default;
        graphics = present = Vk.QueueFamilyIgnored;
        uint count = 0;
        Api.GetPhysicalDeviceQueueFamilyProperties(device, &count, null);
        var families = new QueueFamilyProperties[count];
        fixed (QueueFamilyProperties* properties = families)
        {
            Api.GetPhysicalDeviceQueueFamilyProperties(device, &count, properties);
        }

        for (uint i = 0; i < count; i++)
        {
            if (families[i].QueueCount == 0)
            {
                continue;
            }

            var canDraw = (families[i].QueueFlags & QueueFlags.GraphicsBit) != 0;
            if (Surface.Handle == 0)
            {
                if (!canDraw) continue;
                graphics = present = i;
                graphicsFlags = families[i].QueueFlags;
                return true;
            }
            Check(_surfaceApi.GetPhysicalDeviceSurfaceSupport(device, i, Surface, out var canPresent),
                "vkGetPhysicalDeviceSurfaceSupportKHR");
            if (canDraw && canPresent)
            {
                graphics = present = i;
                graphicsFlags = families[i].QueueFlags;
                return true;
            }
            if (canDraw && graphics == Vk.QueueFamilyIgnored)
            {
                graphics = i;
                graphicsFlags = families[i].QueueFlags;
            }
            if (canPresent && present == Vk.QueueFamilyIgnored)
            {
                present = i;
            }
        }

        return graphics != Vk.QueueFamilyIgnored && present != Vk.QueueFamilyIgnored;
    }

    private void CreateDevice(VulkanDeviceProfile profile, IReadOnlySet<string> availableExtensions)
    {
        float priority = 1;
        var queues = new NativePair<DeviceQueueCreateInfo>();
        queues.First = new DeviceQueueCreateInfo
        {
            SType = StructureType.DeviceQueueCreateInfo,
            QueueFamilyIndex = GraphicsFamily,
            QueueCount = 1,
            PQueuePriorities = &priority,
        };
        queues.Second = queues.First;
        queues.Second.QueueFamilyIndex = PresentFamily;
        var features = default(VulkanFeatureChain);
        VulkanFeatureChain.Link(&features, profile.Extensions);
        foreach (var feature in profile.Features)
        {
            VulkanFeatureChain.Get(&features, feature) = true;
        }

        // Compressed textures are optional. A device without BC uses the CPU fallback at upload time.
        Api.GetPhysicalDeviceFeatures(_physicalDevice, out var supported);
        SupportsBC = supported.TextureCompressionBC;
        features.Core.Features.TextureCompressionBC = SupportsBC;
        var extensions = profile.Extensions.ToArray();
        if (profile.Features.Contains(VulkanFeature.PushDescriptor) && OperatingSystem.IsWindows() &&
            File.Exists(Path.Combine(AppContext.BaseDirectory, "Toy3DNGX.dll")))
        {
            // NGX resolves these extension entry points by name, including the KHR alias promoted in Vulkan 1.4.
            string[] ngx = ["VK_NVX_binary_import", "VK_NVX_image_view_handle", "VK_KHR_push_descriptor"];
            if (ngx.All(availableExtensions.Contains))
            {
                extensions = extensions.Union(ngx).ToArray();
                SupportsNgxExtensions = true;
            }
        }
        using var nativeExtensions = SilkMarshal.StringArrayToMemory(extensions, NativeStringEncoding.UTF8);
        var createInfo = new DeviceCreateInfo
        {
            SType = StructureType.DeviceCreateInfo,
            PNext = &features.Core,
            QueueCreateInfoCount = GraphicsFamily == PresentFamily ? 1u : 2u,
            PQueueCreateInfos = &queues.First,
            EnabledExtensionCount = (uint)extensions.Length,
            PpEnabledExtensionNames = (byte**)nativeExtensions.Handle,
        };
        Device device;
#if DEBUG
        var result = _enableDiagnostics
            ? CreateDiagnosticDevice(in createInfo, availableExtensions, out device)
            : Api.CreateDevice(_physicalDevice, in createInfo, null, out device);
        CheckDebugInitialization(result, "vkCreateDevice", _instanceDiagnosticsActive || _deviceDiagnosticsActive);
#else
        var result = _profiler.IsEnabled
            ? CreateDiagnosticDevice(in createInfo, availableExtensions, out device)
            : Api.CreateDevice(_physicalDevice, in createInfo, null, out device);
        Check(result, "vkCreateDevice");
#endif
        Device = device;

        if (Surface.Handle != 0)
        {
            if (!Api.TryGetDeviceExtension(_instance, Device, out KhrSwapchain swapchainApi))
                throw new InvalidOperationException("Failed to load VK_KHR_swapchain.");
            SwapchainApi = swapchainApi;
        }
        Api.GetDeviceQueue(Device, GraphicsFamily, 0, out var graphicsQueue);
        Api.GetDeviceQueue(Device, PresentFamily, 0, out var presentQueue);
        GraphicsQueue = graphicsQueue;
        PresentQueue = presentQueue;

        Console.WriteLine($"[Vulkan profiles] Using {profile.Name} (Vulkan {_profileConfiguration.ApiVersionText}) on {DeviceName}.");
        Console.WriteLine($"[Vulkan profiles] Enabled features: {string.Join(", ",
            profile.Features.Select(VulkanFeatureChain.GetName))}");
        Console.WriteLine($"[Vulkan profiles] Enabled extensions: {string.Join(", ", extensions)}");
    }
}
