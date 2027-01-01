using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Toy3D.Core;
using VulkanMemory;

namespace Toy3D.Vulkan;

internal sealed unsafe partial class RenderSlot
{
    private readonly List<CanvasBuffers> _canvases = [];
    private readonly Dictionary<CanvasTexture, TexturePage> _pages = [];
    private const int CanvasCacheLimit = 256 * 1024;
    public int CanvasCacheBytes { get; private set; }
    public int CanvasTriangles { get; private set; }
    public int CanvasTextures => _pages.Count;

    internal sealed class TexturePage(ImageTarget target)
    {
        public ImageTarget Target { get; } = target;
        public int Uploaded;
        public ulong Used;
    }

    private struct CanvasStream
    {
        public BufferSlice Slice;
        public byte[]? Copy;
        public int Written;
    }

    private sealed class CanvasBuffers
    {
        public long Version;
        public CanvasStream Vertices, Indices, Styles;
    }

    // Each slot owns its streams and sampled images. The caller has waited for the slot's last submission.
    public void TrimCanvasBuffers(BufferPool uploads, int count)
    {
        CanvasTriangles = 0;
        while (_canvases.Count > count)
        {
            var buffers = _canvases[^1];
            Release(buffers.Vertices);
            Release(buffers.Indices);
            Release(buffers.Styles);
            _canvases.RemoveAt(_canvases.Count - 1);
        }

        void Release(in CanvasStream stream)
        {
            if (stream.Slice.Size > 0) uploads.Retire(stream.Slice, Submission);
            CanvasCacheBytes -= stream.Copy?.Length ?? 0;
        }
    }

    public long WriteCanvas(int index, CanvasMesh mesh, BufferPool pool, ulong alignment)
    {
        if (index == _canvases.Count) _canvases.Add(new());
        var buffers = _canvases[index];
        CanvasTriangles += mesh.Indices.Length / 3;
        if (buffers.Version == mesh.Version || mesh.Indices.IsEmpty) return 0;
        buffers.Version = 0;
        long bytes = Write(ref buffers.Vertices, MemoryMarshal.AsBytes(mesh.Vertices), 4);
        bytes += Write(ref buffers.Indices, MemoryMarshal.AsBytes(mesh.Indices), 4);
        bytes += Write(ref buffers.Styles, MemoryMarshal.AsBytes(mesh.Styles), alignment);
        buffers.Version = mesh.Version;
        return bytes;

        int Write(ref CanvasStream stream, ReadOnlySpan<byte> data, ulong align)
        {
            if (stream.Slice.Size < (ulong)data.Length)
            {
                // Leave room for small insertions such as focus rings. Limit the
                // sum across all layers of this slot, including spare capacity.
                int capacity = data.Length < 1024 ? data.Length : (data.Length + 767) & ~511;
                int retained = CanvasCacheBytes - (stream.Copy?.Length ?? 0);
                byte[]? copy = capacity <= CanvasCacheLimit - retained ? new byte[capacity] : null;
                var next = pool.Allocate((ulong)(copy?.Length ?? data.Length), align);
                if (stream.Slice.Size > 0) pool.Retire(stream.Slice, Submission);
                stream = new() { Slice = next, Copy = copy };
                CanvasCacheBytes = retained + (copy?.Length ?? 0);
            }
            if (stream.Copy == null)
            {
                pool.Write(stream.Slice, data);
                return data.Length;
            }

            // Upload memory can be write-combined. Compare the host mirror instead
            // and send one contiguous range, preserving the tail across shrinkage.
            var previous = stream.Copy.AsSpan(0, stream.Written);
            int first = data.CommonPrefixLength(previous);
            int end = data.Length;
            if (first == end) return 0;
            if (end <= previous.Length)
            {
                while (end - first >= 64 && data.Slice(end - 64, 64).SequenceEqual(previous.Slice(end - 64, 64)))
                    end -= 64;
                while (end > first && data[end - 1] == previous[end - 1]) end--;
            }
            var change = data[first..end];
            stream.Written = 0;
            pool.Write(stream.Slice, (ulong)first, change);
            change.CopyTo(stream.Copy.AsSpan(first));
            stream.Written = Math.Max(previous.Length, data.Length);
            return change.Length;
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
        var data = buffers.Vertices.Slice.Buffer;
        ulong offset = buffers.Vertices.Slice.Offset;
        _vk.CmdBindVertexBuffers(Command, 0, 1, &data, &offset);
        _vk.CmdBindIndexBuffer(Command, buffers.Indices.Slice.Buffer, buffers.Indices.Slice.Offset, IndexType.Uint32);
    }

    public DescriptorSet CanvasDescriptor(int index, DescriptorSetLayout layout, CanvasBatch batch, Sampler sampler)
    {
        var set = AllocateDescriptor(layout);
        var styles = _canvases[index].Styles.Slice;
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
