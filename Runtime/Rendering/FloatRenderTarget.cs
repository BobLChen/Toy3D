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
    private readonly VulkanContext _context;
    private readonly ImageTarget _attachment;
    private BufferPool? _readback;
    private BufferSlice _pixels;
    private Vector4[] _colors = [];
    private Action<CommandBuffer>? _copy;
    private bool _disposed;

    public int Width => (int)_attachment.Extent.Width;
    public int Height => (int)_attachment.Extent.Height;

    public FloatRenderTarget(TriangleRenderer renderer, int width, int height)
        : this(renderer.Context, width, height) => _renderer = renderer;

    public FloatRenderTarget(SceneRenderer renderer, int width, int height)
        : this(renderer.Context, width, height) => _scene = renderer;

    private FloatRenderTarget(VulkanContext context, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        context.Api.GetPhysicalDeviceProperties(context.PhysicalDevice, out var gpu);
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)width, gpu.Limits.MaxImageDimension2D, nameof(width));
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)height, gpu.Limits.MaxImageDimension2D, nameof(height));
        _context = context;
        _attachment = new(context, new((uint)width, (uint)height), PixelFormat, 1, false,
            ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferSrcBit);
    }

    // Render-only passes never need a host-visible buffer or a managed pixel array.
    private BufferPool PrepareReadback()
    {
        if (_readback != null) return _readback;
        int size = checked(Width * Height * sizeof(Vector4));
        var colors = new Vector4[size / sizeof(Vector4)];
        var pool = _context.CreateBufferPool((ulong)size, BufferUsageFlags.TransferDstBit, BufferAccess.Readback, BufferAlgorithms.Tlsf);
        try { _pixels = pool.Allocate((ulong)size, 16); }
        catch { pool.Dispose(); throw; }
        _colors = colors;
        return _readback = pool;
    }

    public ReadOnlySpan<Vector4> Draw(ReadOnlySpan<byte> material)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var renderer = _renderer ?? throw new InvalidOperationException("Expected a triangle target.");
        var pool = PrepareReadback();
        renderer.RenderToImage(_attachment.Image, _attachment.View, _attachment.Extent, PixelFormat, material, _copy ??= CopyToHost);
        pool.Read(_pixels, MemoryMarshal.AsBytes(_colors.AsSpan()));
        return _colors;
    }

    public void RenderScene(Toy3D.Rendering.SceneFrame frame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var scene = _scene ?? throw new InvalidOperationException("Expected a scene target.");
        scene.RenderToImage(frame, _attachment.Image, _attachment.View, _attachment.Extent, PixelFormat, static _ => { });
    }

    public ReadOnlySpan<Vector4> DrawScene(Toy3D.Rendering.SceneFrame frame, int samples = 1,
        Action<CommandBuffer>? capture = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var scene = _scene ?? throw new InvalidOperationException("Expected a scene target.");
        for (int sample = 1; sample < samples; sample++) RenderScene(frame);
        var pool = PrepareReadback();
        scene.RenderToImage(frame, _attachment.Image, _attachment.View, _attachment.Extent, PixelFormat,
            capture == null ? _copy ??= CopyToHost : CaptureThenCopy(capture));
        pool.Read(_pixels, MemoryMarshal.AsBytes(_colors.AsSpan()));
        return _colors;
    }

    private Action<CommandBuffer> CaptureThenCopy(Action<CommandBuffer> capture) => command =>
    {
        capture(command);
        CopyToHost(command);
    };

    private void CopyToHost(CommandBuffer command)
    {
        var region = new BufferImageCopy
        {
            BufferOffset = _pixels.Offset,
            ImageSubresource = new ImageSubresourceLayers { AspectMask = ImageAspectFlags.ColorBit, LayerCount = 1 },
            ImageExtent = new Extent3D(_attachment.Extent.Width, _attachment.Extent.Height, 1),
        };
        _context.Api.CmdCopyImageToBuffer(command, _attachment.Image, ImageLayout.TransferSrcOptimal, _pixels.Buffer, 1, &region);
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
        _context.Api.CmdPipelineBarrier2(command, &dependency);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _attachment.Dispose();
        if (_readback == null) return;
        _readback.Retire(_pixels, 0);
        _readback.Collect(0);
        _readback.Dispose();
        _readback = null;
        _colors = [];
        _pixels = default;
    }
}
