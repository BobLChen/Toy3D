using BufferRanges;
using RuntimeProfiling;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Silk.NET.Windowing;
using VulkanMemory;
using static Toy3D.Vulkan.VulkanApi;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Toy3D.Vulkan;

internal sealed unsafe partial class VulkanContext : IDisposable
{
    private readonly Profiler _profiler;
    private readonly VulkanProfileConfiguration _profileConfiguration;
    private Instance _instance;
    private KhrSurface _surfaceApi = null!;
    private PhysicalDevice _physicalDevice;
    private readonly VmaDevice _memory;
    private bool _disposed;

    public Vk Api { get; } = Vk.GetApi();
    public SurfaceKHR Surface { get; private set; }
    public Device Device { get; private set; }
    public KhrSwapchain SwapchainApi { get; private set; } = null!;
    public uint GraphicsFamily { get; }
    public uint PresentFamily { get; }
    public Queue GraphicsQueue { get; private set; }
    public Queue PresentQueue { get; private set; }
    public string DeviceName { get; }

    public static VulkanContext Create(IWindow window, VulkanProfileConfiguration profileConfiguration, Profiler profiler)
    {
#if DEBUG
        try
        {
            return new VulkanContext(window, profileConfiguration, profiler, enableDiagnostics: true);
        }
        catch (DebugInitializationException exception)
        {
            Console.Error.WriteLine($"[Vulkan diagnostics] {exception.Message} Retrying with diagnostics disabled.");
        }
#endif
        return new VulkanContext(window, profileConfiguration, profiler, enableDiagnostics: false);
    }

    private VulkanContext(IWindow window, VulkanProfileConfiguration profileConfiguration,
        Profiler profiler, bool enableDiagnostics)
    {
        _profiler = profiler;
        _memoryTracker = new DeviceMemoryTracker(profiler);
        _profileConfiguration = profileConfiguration;
#if DEBUG
        _enableDiagnostics = enableDiagnostics;
#endif

        try
        {
            CreateInstanceAndSurface(window);
            var selected = SelectPhysicalDevice();
            _physicalDevice = selected.Device;
            GraphicsFamily = selected.GraphicsFamily;
            PresentFamily = selected.PresentFamily;
            DeviceName = selected.Name;
            var profile = profileConfiguration.Profiles[selected.ProfileIndex];
            CreateDevice(profile, selected.Extensions);
            _memory = new VmaDevice(Api, _instance, _physicalDevice, Device, profileConfiguration.ApiVersion,
                profile.Features.Contains(VulkanFeature.BufferDeviceAddress), _memoryBudgetEnabled);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void CreateInstanceAndSurface(IWindow window)
    {
        var provider = window.VkSurface ?? throw new InvalidOperationException("The window has no Vulkan surface provider.");
        var extensions = provider.GetRequiredExtensions(out var extensionCount);
        var appInfo = new ApplicationInfo
        {
            SType = StructureType.ApplicationInfo,
            ApiVersion = _profileConfiguration.ApiVersion,
        };
        var createInfo = new InstanceCreateInfo
        {
            SType = StructureType.InstanceCreateInfo,
            PApplicationInfo = &appInfo,
            EnabledExtensionCount = extensionCount,
            PpEnabledExtensionNames = extensions,
        };
        Instance instance;
#if DEBUG
        var result = _enableDiagnostics
            ? CreateDebugInstance(in createInfo, out instance)
            : Api.CreateInstance(in createInfo, null, out instance);
        CheckDebugInitialization(result, $"vkCreateInstance (Vulkan {_profileConfiguration.ApiVersionText})", _instanceDiagnosticsActive);
#else
        Check(Api.CreateInstance(in createInfo, null, out instance), $"vkCreateInstance (Vulkan {_profileConfiguration.ApiVersionText})");
#endif
        _instance = instance;
#if DEBUG
        if (_enableDiagnostics)
        {
            CreateDebugMessenger();
        }
#endif
        if (!Api.TryGetInstanceExtension(_instance, out _surfaceApi))
        {
            throw new InvalidOperationException("VK_KHR_surface is required.");
        }

        Surface = provider.Create<AllocationCallbacks>(_instance.ToHandle(), null).ToSurface();
        if (Surface.Handle == 0)
        {
            throw new InvalidOperationException("Failed to create the window's Vulkan surface.");
        }
    }

    public SurfaceCapabilitiesKHR GetSurfaceCapabilities()
    {
        Check(_surfaceApi.GetPhysicalDeviceSurfaceCapabilities(_physicalDevice, Surface, out var capabilities),
            "vkGetPhysicalDeviceSurfaceCapabilitiesKHR");
        return capabilities;
    }

    public SurfaceFormatKHR[] GetSurfaceFormats() =>
        Enumerate<SurfaceFormatKHR>("vkGetPhysicalDeviceSurfaceFormatsKHR",
            (count, formats) => _surfaceApi.GetPhysicalDeviceSurfaceFormats(_physicalDevice, Surface, count, formats));

    public BufferPool CreateBufferPool(ulong blockSize, BufferUsageFlags usage, BufferAccess access,
        AllocationStrategy strategy) => _memory.CreatePool(blockSize, usage, access, strategy);

    public Semaphore CreateSemaphore()
    {
        var info = new SemaphoreCreateInfo { SType = StructureType.SemaphoreCreateInfo };
        Check(Api.CreateSemaphore(Device, in info, null, out var semaphore), "vkCreateSemaphore");
        return semaphore;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        if (Device.Handle != 0)
        {
            _memory?.Dispose();
            SwapchainApi?.Dispose();
            Api.DestroyDevice(Device, null);
        }

        if (Surface.Handle != 0)
        {
            _surfaceApi.DestroySurface(_instance, Surface, null);
        }
        _surfaceApi?.Dispose();
        if (_instance.Handle != 0)
        {
#if DEBUG
            DestroyDebugMessenger();
#endif
            Api.DestroyInstance(_instance, null);
        }
        ReleaseDebugCallbacks();
        Api.Dispose();
    }
}
