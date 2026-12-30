using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Toy3D;
using Toy3D.Vulkan;
using VulkanMemory;

internal sealed unsafe class RenderReadback : IDisposable
{
    private readonly SceneRenderer _device;
    private readonly BufferPool _pool;
    private readonly BufferSlice _slice;

    public RenderReadback(SceneRenderer device, ulong bytes)
    {
        _device = device;
        _pool = device.Context.CreateBufferPool(4096, BufferUsageFlags.TransferDstBit, BufferAccess.Readback, BufferAlgorithms.Tlsf);
        _slice = _pool.Allocate(bytes, 16);
    }

    public void Copy(CommandBuffer cmd, ImageTarget target)
    {
        var vk = _device.Context.Api;
        if (target.Format != Format.R16G16B16A16Sfloat || target.Extent.Width * 8UL * target.Extent.Height != _slice.Size)
            throw new InvalidDataException("Wrong half-float image extent or format.");
        TraceScene.Barrier(vk, cmd, PipelineStageFlags2.AllCommandsBit, AccessFlags2.MemoryWriteBit,
            PipelineStageFlags2.CopyBit, AccessFlags2.TransferReadBit);
        var region = new BufferImageCopy
        {
            BufferOffset = _slice.Offset,
            ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            ImageExtent = new(target.Extent.Width, target.Extent.Height, 1),
        };
        vk.CmdCopyImageToBuffer(cmd, target.Image, ImageLayout.General, _slice.Buffer, 1, &region);
    }

    public void Copy(CommandBuffer cmd, BufferSlice source, ulong offset = 0)
    {
        if (source.Size < _slice.Size || offset > source.Size - _slice.Size) throw new InvalidDataException("Readback range.");
        var vk = _device.Context.Api;
        TraceScene.Barrier(vk, cmd, PipelineStageFlags2.AllCommandsBit, AccessFlags2.MemoryWriteBit,
            PipelineStageFlags2.CopyBit, AccessFlags2.TransferReadBit);
        var region = new BufferCopy(source.Offset + offset, _slice.Offset, _slice.Size);
        vk.CmdCopyBuffer(cmd, source.Buffer, _slice.Buffer, 1, &region);
    }

    public T[] Read<T>() where T : unmanaged
    {
        var values = new T[_slice.Size / (ulong)sizeof(T)];
        _pool.Read(_slice, MemoryMarshal.AsBytes(values.AsSpan()));
        return values;
    }

    public void Dispose()
    {
        _pool.Retire(_slice, 0);
        _pool.Collect(0);
        _pool.Dispose();
    }
}
