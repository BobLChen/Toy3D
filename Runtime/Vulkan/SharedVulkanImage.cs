using Microsoft.Win32.SafeHandles;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using static Toy3D.Vulkan.VulkanApi;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Toy3D.Vulkan;

/// <summary>One exportable color target. The renderer owns it until the next resize or shutdown.</summary>
public sealed unsafe class SharedVulkanImage
{
    private static readonly ExternalMemoryHandleTypeFlags MemoryType = OperatingSystem.IsWindows()
        ? ExternalMemoryHandleTypeFlags.OpaqueWin32Bit : ExternalMemoryHandleTypeFlags.OpaqueFDBit;
    private static readonly ExternalSemaphoreHandleTypeFlags SemaphoreType = OperatingSystem.IsWindows()
        ? ExternalSemaphoreHandleTypeFlags.OpaqueWin32Bit : ExternalSemaphoreHandleTypeFlags.OpaqueFDBit;

    private readonly VulkanContext _context;
    private DeviceMemory _memory;
    private bool _destroyed;
    private Vk Api => _context.Api;
    private Device Device => _context.Device;
    internal const Format ViewFormat = Format.R8G8B8A8Srgb;
    internal Image Handle { get; }
    internal ImageView View { get; }
    internal Semaphore Rendered { get; }
    internal Semaphore Released { get; }
    internal bool Submitted { get; set; }
    internal Extent2D Extent { get; }
    public ulong MemorySize { get; }

    internal SharedVulkanImage(VulkanContext context, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        _context = context;
        Extent = new Extent2D((uint)width, (uint)height);
        try
        {
            // Share a UNORM image with the compositor. The sRGB view encodes the same colors as the player.
            var external = new ExternalMemoryImageCreateInfo
            {
                SType = StructureType.ExternalMemoryImageCreateInfo,
                HandleTypes = MemoryType,
            };
            var info = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                PNext = &external,
                ImageType = ImageType.Type2D,
                Format = Format.R8G8B8A8Unorm,
                Flags = ImageCreateFlags.CreateMutableFormatBit,
                Extent = new Extent3D((uint)width, (uint)height, 1),
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferSrcBit |
                        ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit,
                SharingMode = SharingMode.Exclusive,
            };
            Check(Api.CreateImage(Device, in info, null, out var image), "vkCreateImage");
            Handle = image;
            Api.GetImageMemoryRequirements(Device, image, out var requirements);
            MemorySize = requirements.Size;
            var dedicated = new MemoryDedicatedAllocateInfo
            {
                SType = StructureType.MemoryDedicatedAllocateInfo,
                Image = image,
            };
            var export = new ExportMemoryAllocateInfo
            {
                SType = StructureType.ExportMemoryAllocateInfo,
                HandleTypes = MemoryType,
                PNext = &dedicated,
            };
            var allocation = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                PNext = &export,
                AllocationSize = MemorySize,
                MemoryTypeIndex = FindDeviceMemory(requirements.MemoryTypeBits),
            };
            Check(Api.AllocateMemory(Device, in allocation, null, out _memory), "vkAllocateMemory");
            Check(Api.BindImageMemory(Device, image, _memory, 0), "vkBindImageMemory");
            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = image,
                ViewType = ImageViewType.Type2D,
                Format = ViewFormat,
                SubresourceRange = VulkanSwapchain.ColorRange,
            };
            Check(Api.CreateImageView(Device, in viewInfo, null, out var view), "vkCreateImageView");
            View = view;
            Rendered = CreateSemaphore();
            Released = CreateSemaphore();
        }
        catch
        {
            Destroy();
            throw;
        }
    }

    private uint FindDeviceMemory(uint bits)
    {
        Api.GetPhysicalDeviceMemoryProperties(_context.PhysicalDevice, out var properties);
        for (int i = 0; i < properties.MemoryTypeCount; i++)
        {
            if ((bits & (1u << i)) != 0 &&
                (properties.MemoryTypes[i].PropertyFlags & MemoryPropertyFlags.DeviceLocalBit) != 0)
                return (uint)i;
        }
        throw new InvalidOperationException("No device-local memory type for shared images.");
    }

    private Semaphore CreateSemaphore()
    {
        var export = new ExportSemaphoreCreateInfo
        {
            SType = StructureType.ExportSemaphoreCreateInfo,
            HandleTypes = SemaphoreType,
        };
        var info = new SemaphoreCreateInfo { SType = StructureType.SemaphoreCreateInfo, PNext = &export };
        Check(Api.CreateSemaphore(Device, in info, null, out var semaphore), "vkCreateSemaphore");
        return semaphore;
    }

    public SafeFileHandle ExportMemory()
    {
        ObjectDisposedException.ThrowIf(_destroyed, this);
        if (OperatingSystem.IsWindows())
        {
            using var extension = Extension<KhrExternalMemoryWin32>();
            var info = new MemoryGetWin32HandleInfoKHR
            {
                SType = StructureType.MemoryGetWin32HandleInfoKhr, Memory = _memory, HandleType = MemoryType,
            };
            Check(extension.GetMemoryWin32Handle(Device, in info, out var handle), "vkGetMemoryWin32HandleKHR");
            return new SafeFileHandle(handle, true);
        }
        using var fdExtension = Extension<KhrExternalMemoryFd>();
        var fdInfo = new MemoryGetFdInfoKHR
        {
            SType = StructureType.MemoryGetFDInfoKhr, Memory = _memory, HandleType = MemoryType,
        };
        Check(fdExtension.GetMemoryF(Device, in fdInfo, out var fd), "vkGetMemoryFdKHR");
        return new SafeFileHandle(fd, true);
    }

    public SafeFileHandle ExportRendered() => ExportSemaphore(Rendered);
    public SafeFileHandle ExportReleased() => ExportSemaphore(Released);

    private SafeFileHandle ExportSemaphore(Semaphore semaphore)
    {
        ObjectDisposedException.ThrowIf(_destroyed, this);
        if (OperatingSystem.IsWindows())
        {
            using var extension = Extension<KhrExternalSemaphoreWin32>();
            var info = new SemaphoreGetWin32HandleInfoKHR
            {
                SType = StructureType.SemaphoreGetWin32HandleInfoKhr, Semaphore = semaphore, HandleType = SemaphoreType,
            };
            Check(extension.GetSemaphoreWin32Handle(Device, in info, out var handle), "vkGetSemaphoreWin32HandleKHR");
            return new SafeFileHandle(handle, true);
        }
        using var fdExtension = Extension<KhrExternalSemaphoreFd>();
        var fdInfo = new SemaphoreGetFdInfoKHR
        {
            SType = StructureType.SemaphoreGetFDInfoKhr, Semaphore = semaphore, HandleType = SemaphoreType,
        };
        Check(fdExtension.GetSemaphoreF(Device, in fdInfo, out var fd), "vkGetSemaphoreFdKHR");
        return new SafeFileHandle(fd, true);
    }

    private T Extension<T>() where T : NativeExtension<Vk>
    {
        if (!Api.TryGetDeviceExtension(_context.Instance, Device, out T extension))
            throw new NotSupportedException($"Missing Vulkan extension {typeof(T).Name}.");
        return extension;
    }

    internal void Destroy()
    {
        if (_destroyed) return;
        _destroyed = true;
        Api.DestroySemaphore(Device, Released, null);
        Api.DestroySemaphore(Device, Rendered, null);
        Api.DestroyImageView(Device, View, null);
        Api.DestroyImage(Device, Handle, null);
        Api.FreeMemory(Device, _memory, null);
    }
}
