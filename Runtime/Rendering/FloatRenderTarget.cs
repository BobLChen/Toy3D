using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Toy3D.Vulkan;
using VulkanMemory;

namespace Toy3D;

// Linear floating-point attachment shared by material previews and rendering checks.
internal sealed unsafe class FloatRenderTarget : IDisposable
{
    private const Format PixelFormat = Format.R32G32B32A32Sfloat;
    private readonly TriangleRenderer? _renderer;
    private readonly SceneRenderer? _scene;
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly Image _image;
    private readonly ImageView _view;
    private readonly DeviceMemory _memory;
    private readonly BufferPool _readback;
    private readonly BufferSlice _pixels;
    private readonly Vector4[] _colors;
    private readonly Extent2D _extent;

    public int Width => (int)_extent.Width;
    public int Height => (int)_extent.Height;

    public FloatRenderTarget(TriangleRenderer renderer, int width, int height)
        : this(renderer.Context, width, height) => _renderer = renderer;

    public FloatRenderTarget(SceneRenderer renderer, int width, int height)
        : this(renderer.Context, width, height) => _scene = renderer;

    private FloatRenderTarget(VulkanContext context, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        _vk = context.Api;
        _device = context.Device;
        _extent = new((uint)width, (uint)height);
        _colors = new Vector4[checked(width * height)];
        ulong size = (ulong)_colors.Length * (ulong)sizeof(Vector4);
        _readback = context.CreateBufferPool(size, BufferUsageFlags.TransferDstBit, BufferAccess.Readback, BufferAlgorithms.Tlsf);
        try
        {
            _pixels = _readback.Allocate(size, 16);
            var info = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Format = PixelFormat,
                Extent = new Extent3D(_extent.Width, _extent.Height, 1),
                MipLevels = 1, ArrayLayers = 1, Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferSrcBit,
                SharingMode = SharingMode.Exclusive,
            };
            VulkanApi.Check(_vk.CreateImage(_device, in info, null, out _image), "vkCreateImage");
            _vk.GetImageMemoryRequirements(_device, _image, out var requirements);
            if (requirements.MemoryTypeBits == 0) throw new NotSupportedException("No memory for RGBA32F target.");
            var allocation = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = requirements.Size,
                MemoryTypeIndex = (uint)BitOperations.TrailingZeroCount(requirements.MemoryTypeBits),
            };
            VulkanApi.Check(_vk.AllocateMemory(_device, in allocation, null, out _memory), "vkAllocateMemory");
            VulkanApi.Check(_vk.BindImageMemory(_device, _image, _memory, 0), "vkBindImageMemory");
            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo, Image = _image,
                ViewType = ImageViewType.Type2D, Format = PixelFormat,
                SubresourceRange = VulkanSwapchain.ColorRange,
            };
            VulkanApi.Check(_vk.CreateImageView(_device, in viewInfo, null, out _view), "vkCreateImageView");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public ReadOnlySpan<Vector4> Draw(ReadOnlySpan<byte> material)
    {
        _renderer!.RenderToImage(_image, _view, _extent, PixelFormat, material, CopyToHost);
        _readback.Read(_pixels, MemoryMarshal.AsBytes(_colors.AsSpan()));
        return _colors;
    }

    public void RenderScene(Toy3D.Rendering.SceneFrame frame) =>
        _scene!.RenderToImage(frame, _image, _view, _extent, PixelFormat, static _ => { });

    public ReadOnlySpan<Vector4> DrawScene(Toy3D.Rendering.SceneFrame frame, int samples = 1,
        Action<CommandBuffer>? capture = null)
    {
        for (int sample = 1; sample < samples; sample++) RenderScene(frame);
        _scene!.RenderToImage(frame, _image, _view, _extent, PixelFormat, capture == null ? CopyToHost : command =>
        {
            capture(command);
            CopyToHost(command);
        });
        _readback.Read(_pixels, MemoryMarshal.AsBytes(_colors.AsSpan()));
        return _colors;
    }

    private void CopyToHost(CommandBuffer command)
    {
        var region = new BufferImageCopy
        {
            BufferOffset = _pixels.Offset,
            ImageSubresource = new ImageSubresourceLayers { AspectMask = ImageAspectFlags.ColorBit, LayerCount = 1 },
            ImageExtent = new Extent3D(_extent.Width, _extent.Height, 1),
        };
        _vk.CmdCopyImageToBuffer(command, _image, ImageLayout.TransferSrcOptimal, _pixels.Buffer, 1, &region);
        var barrier = new MemoryBarrier2
        {
            SType = StructureType.MemoryBarrier2,
            SrcStageMask = PipelineStageFlags2.CopyBit, SrcAccessMask = AccessFlags2.TransferWriteBit,
            DstStageMask = PipelineStageFlags2.HostBit, DstAccessMask = AccessFlags2.HostReadBit,
        };
        var dependency = new DependencyInfo
        {
            SType = StructureType.DependencyInfo, MemoryBarrierCount = 1, PMemoryBarriers = &barrier,
        };
        _vk.CmdPipelineBarrier2(command, &dependency);
    }

    public void Dispose()
    {
        if (_view.Handle != 0) _vk.DestroyImageView(_device, _view, null);
        if (_image.Handle != 0) _vk.DestroyImage(_device, _image, null);
        if (_memory.Handle != 0) _vk.FreeMemory(_device, _memory, null);
        if (_pixels.Buffer.Handle != 0) _readback.Retire(_pixels, 0);
        _readback.Collect(0);
        _readback.Dispose();
    }
}
