using Silk.NET.Maths;
using Silk.NET.Vulkan;
using static Toy3D.Vulkan.VulkanApi;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Toy3D.Vulkan;

internal sealed unsafe class VulkanSwapchain(VulkanContext context) : IDisposable
{
    private static readonly CompositeAlphaFlagsKHR[] AlphaModes =
    [
        CompositeAlphaFlagsKHR.OpaqueBitKhr,
        CompositeAlphaFlagsKHR.PreMultipliedBitKhr,
        CompositeAlphaFlagsKHR.PostMultipliedBitKhr,
        CompositeAlphaFlagsKHR.InheritBitKhr,
    ];

    private SwapchainKHR _swapchain;
    private SwapchainImage[] _images = [];
    private bool _resizePending = true;

    public Extent2D Extent { get; private set; }
    public Format Format { get; private set; }
    public SwapchainImage this[uint index] => _images[index];

    public void RequestResize() => _resizePending = true;

    public bool TryAcquire(Vector2D<int> size, Semaphore available, out uint imageIndex)
    {
        imageIndex = 0;
        if (_resizePending && !Recreate(size))
        {
            return false;
        }

        // Give the window event loop a chance to run when presentation stalls.
        const ulong timeoutNanoseconds = 100_000_000;
        using var acquire = RenderTrace.Log.Begin("AcquireNextImage");
        var result = context.SwapchainApi.AcquireNextImage(
            context.Device, _swapchain, timeoutNanoseconds, available, default, ref imageIndex);
        switch (result)
        {
            case Result.Timeout:
            case Result.NotReady:
                return false;
            case Result.ErrorOutOfDateKhr:
                _resizePending = true;
                return false;
            case Result.SuboptimalKhr:
                // Consume the signaled acquire semaphore before recreating the swapchain.
                _resizePending = true;
                return true;
            default:
                Check(result, "vkAcquireNextImageKHR");
                return true;
        }
    }

    public bool Present(uint imageIndex)
    {
        var swapchain = _swapchain;
        var readyToPresent = _images[imageIndex].ReadyToPresent;
        var present = new PresentInfoKHR
        {
            SType = StructureType.PresentInfoKhr,
            WaitSemaphoreCount = 1,
            PWaitSemaphores = &readyToPresent,
            SwapchainCount = 1,
            PSwapchains = &swapchain,
            PImageIndices = &imageIndex,
        };
        Result result;
        using (RenderTrace.Log.Begin("QueuePresent"))
        {
            result = context.SwapchainApi.QueuePresent(context.PresentQueue, in present);
        }
        if (RenderTrace.Log.IsEnabled())
        {
            RenderTrace.Log.Presented(RenderTrace.Log.FrameId, imageIndex, (int)result);
        }
        if (result is Result.ErrorOutOfDateKhr or Result.SuboptimalKhr)
        {
            _resizePending = true;
            return result == Result.SuboptimalKhr;
        }
        Check(result, "vkQueuePresentKHR");
        return true;
    }

    private bool Recreate(Vector2D<int> size)
    {
        using var recreate = RenderTrace.Log.Begin("RecreateSwapchain");
        var capabilities = context.GetSurfaceCapabilities();
        var extent = capabilities.CurrentExtent;
        if (extent.Width == uint.MaxValue)
        {
            extent.Width = Math.Clamp((uint)size.X, capabilities.MinImageExtent.Width, capabilities.MaxImageExtent.Width);
            extent.Height = Math.Clamp((uint)size.Y, capabilities.MinImageExtent.Height, capabilities.MaxImageExtent.Height);
        }
        if (extent.Width == 0 || extent.Height == 0)
        {
            return false;
        }

        var format = ChooseSurfaceFormat(context.GetSurfaceFormats());
        var imageCount = capabilities.MinImageCount + 1;
        if (capabilities.MaxImageCount != 0)
        {
            imageCount = Math.Min(imageCount, capabilities.MaxImageCount);
        }

        var alpha = AlphaModes.First(mode => (capabilities.SupportedCompositeAlpha & mode) != 0);
        uint* queueFamilies = stackalloc uint[] { context.GraphicsFamily, context.PresentFamily };
        var shared = context.GraphicsFamily != context.PresentFamily;
        var createInfo = new SwapchainCreateInfoKHR
        {
            SType = StructureType.SwapchainCreateInfoKhr,
            Surface = context.Surface,
            OldSwapchain = _swapchain,
            MinImageCount = imageCount,
            ImageFormat = format.Format,
            ImageColorSpace = format.ColorSpace,
            ImageExtent = extent,
            ImageArrayLayers = 1,
            ImageUsage = ImageUsageFlags.ColorAttachmentBit,
            ImageSharingMode = shared ? SharingMode.Concurrent : SharingMode.Exclusive,
            QueueFamilyIndexCount = shared ? 2u : 0u,
            PQueueFamilyIndices = shared ? queueFamilies : null,
            PreTransform = capabilities.CurrentTransform,
            CompositeAlpha = alpha,
            PresentMode = PresentModeKHR.FifoKhr,
            Clipped = true,
        };

        if (_swapchain.Handle != 0)
        {
            using var idle = RenderTrace.Log.Begin("DeviceWaitIdle");
            Check(context.Api.DeviceWaitIdle(context.Device), "vkDeviceWaitIdle");
        }

        Result result;
        SwapchainKHR replacement;
        using (RenderTrace.Log.Begin("CreateSwapchain"))
        {
            result = context.SwapchainApi.CreateSwapchain(context.Device, in createInfo, null, out replacement);
        }
        // Passing oldSwapchain retires it even if creation fails.
        DestroySwapchain();
        if (result == Result.ErrorOutOfDateKhr)
        {
            return false;
        }
        Check(result, "vkCreateSwapchainKHR");

        _swapchain = replacement;
        Extent = extent;
        Format = format.Format;
        CreateSwapchainImages();
        _resizePending = false;
        context.ReportMemoryBudget();
        return true;
    }

    private static SurfaceFormatKHR ChooseSurfaceFormat(SurfaceFormatKHR[] formats)
    {
        if (formats.Length == 0)
        {
            throw new InvalidOperationException("The surface has no supported Vulkan formats.");
        }

        foreach (var format in formats)
        {
            if (format.Format == Format.B8G8R8A8Srgb && format.ColorSpace == ColorSpaceKHR.SpaceSrgbNonlinearKhr)
            {
                return format;
            }
        }
        var fallback = formats[0];
        if (fallback.Format == Format.Undefined)
        {
            fallback.Format = Format.B8G8R8A8Srgb;
        }
        return fallback;
    }

    private void CreateSwapchainImages()
    {
        using var stage = RenderTrace.Log.Begin("CreateSwapchainImages");
        var images = Enumerate<Image>("vkGetSwapchainImagesKHR",
            (count, list) => context.SwapchainApi.GetSwapchainImages(context.Device, _swapchain, count, list));
        _images = new SwapchainImage[images.Length];
        for (var i = 0; i < images.Length; i++)
        {
            ref var image = ref _images[i];
            image.Handle = images[i];
            var info = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = image.Handle,
                ViewType = ImageViewType.Type2D,
                Format = Format,
                SubresourceRange = ColorRange,
            };
            Check(context.Api.CreateImageView(context.Device, in info, null, out var view), "vkCreateImageView");
            image.View = view;
            // A present semaphore can be reused when its image is acquired again.
            image.ReadyToPresent = context.CreateSemaphore();
        }
    }

    public void Dispose() => DestroySwapchain();

    private void DestroySwapchain()
    {
        using var stage = RenderTrace.Log.Begin("DestroySwapchain");
        foreach (var image in _images)
        {
            if (image.ReadyToPresent.Handle != 0)
            {
                context.Api.DestroySemaphore(context.Device, image.ReadyToPresent, null);
            }
            if (image.View.Handle != 0)
            {
                context.Api.DestroyImageView(context.Device, image.View, null);
            }
        }
        _images = [];

        if (_swapchain.Handle != 0)
        {
            context.SwapchainApi.DestroySwapchain(context.Device, _swapchain, null);
            _swapchain = default;
        }
    }

    public static ImageSubresourceRange ColorRange => new()
    {
        AspectMask = ImageAspectFlags.ColorBit,
        LevelCount = 1,
        LayerCount = 1,
    };

    internal struct SwapchainImage
    {
        public Image Handle;
        public ImageView View;
        public Semaphore ReadyToPresent;
    }
}
