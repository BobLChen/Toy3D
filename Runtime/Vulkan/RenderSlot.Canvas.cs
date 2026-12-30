using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Toy3D.Core;
using VulkanMemory;

namespace Toy3D.Vulkan;

internal sealed unsafe partial class RenderSlot
{
    private uint _canvasCapacity;
    private readonly List<CanvasBuffers> _canvases = [];
    private readonly Dictionary<CanvasTexture, TexturePage> _pages = [];
    public int CanvasTriangles { get; private set; }
    public int CanvasTextures => _pages.Count;

    internal sealed class TexturePage(ImageTarget target)
    {
        public ImageTarget Target { get; } = target;
        public int Uploaded;
        public ulong Used;
    }

    private sealed class CanvasBuffers
    {
        public long Version;
        public BufferSlice Vertices, Indices, Styles;

        public void Release(BufferPool pool, ulong serial)
        {
            if (Vertices.Size > 0) pool.Retire(Vertices, serial);
            if (Indices.Size > 0) pool.Retire(Indices, serial);
            if (Styles.Size > 0) pool.Retire(Styles, serial);
        }
    }

    // Each slot owns its streams and sampled images. The caller has waited for the slot's last submission.
    public void TrimCanvasBuffers(BufferPool uploads, int count)
    {
        CanvasTriangles = 0;
        while (_canvases.Count > count)
        {
            _canvases[^1].Release(uploads, Submission);
            _canvases.RemoveAt(_canvases.Count - 1);
        }
    }

    public long WriteCanvas(int index, CanvasMesh mesh, BufferPool pool, ulong alignment)
    {
        if (index == _canvases.Count) _canvases.Add(new());
        var buffers = _canvases[index];
        CanvasTriangles += mesh.Indices.Length / 3;
        if (buffers.Version == mesh.Version || mesh.Indices.IsEmpty) return 0;
        long bytes = Write(ref buffers.Vertices, MemoryMarshal.AsBytes(mesh.Vertices), 4);
        bytes += Write(ref buffers.Indices, MemoryMarshal.AsBytes(mesh.Indices), 4);
        bytes += Write(ref buffers.Styles, MemoryMarshal.AsBytes(mesh.Styles), alignment);
        buffers.Version = mesh.Version;
        return bytes;

        int Write(ref BufferSlice slice, ReadOnlySpan<byte> data, ulong align)
        {
            if (slice.Size < (ulong)data.Length)
            {
                var next = pool.Allocate((ulong)data.Length, align);
                if (slice.Size > 0) pool.Retire(slice, Submission);
                slice = next;
            }
            pool.Write(slice, data);
            return data.Length;
        }
    }

    public TexturePage Page(CanvasTexture texture, ulong serial)
    {
        if (!_pages.TryGetValue(texture, out var page))
        {
            var target = new ImageTarget(_context, new((uint)texture.Width, (uint)texture.Height),
                Format.R8G8B8A8Unorm, 1, false);
            ImageBytes += target.Bytes;
            _pages.Add(texture, page = new(target));
        }
        page.Used = serial;
        return page;
    }

    public void CollectCanvasTextures(ulong serial)
    {
        foreach (var (texture, page) in _pages)
        {
            if (page.Used == serial) continue;
            ImageBytes -= page.Target.Bytes;
            page.Target.Dispose();
            _pages.Remove(texture);
        }
    }

    public void BindCanvas(int index)
    {
        var buffers = _canvases[index];
        var data = buffers.Vertices.Buffer;
        ulong offset = buffers.Vertices.Offset;
        _vk.CmdBindVertexBuffers(Command, 0, 1, &data, &offset);
        _vk.CmdBindIndexBuffer(Command, buffers.Indices.Buffer, buffers.Indices.Offset, IndexType.Uint32);
    }

    public DescriptorSet CanvasDescriptor(int index, DescriptorSetLayout layout, CanvasBatch batch, Sampler sampler)
    {
        var set = AllocateDescriptor(layout);
        var styles = _canvases[index].Styles;
        var buffer = new DescriptorBufferInfo(styles.Buffer, styles.Offset, styles.Size);
        var image = new DescriptorImageInfo(sampler, _pages[batch.Texture].Target.View, ImageLayout.ShaderReadOnlyOptimal);
        var mask = new DescriptorImageInfo(sampler, _pages[batch.Mask ?? batch.Texture].Target.View, ImageLayout.ShaderReadOnlyOptimal);
        var writes = stackalloc WriteDescriptorSet[3];
        writes[0] = new()
        {
            SType = StructureType.WriteDescriptorSet, DstSet = set, DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &image,
        };
        writes[1] = new()
        {
            SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 1, DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &buffer,
        };
        writes[2] = writes[0];
        writes[2].DstBinding = 2;
        writes[2].PImageInfo = &mask;
        _vk.UpdateDescriptorSets(_device, 3, writes, 0, null);
        return set;
    }
}
