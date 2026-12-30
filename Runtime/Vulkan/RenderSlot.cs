using System.Diagnostics;
using Silk.NET.Vulkan;
using Toy3D.Rendering;
using Toy3D.Assets;
using VulkanMemory;
using static Toy3D.Vulkan.VulkanApi;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Toy3D.Vulkan;

internal sealed unsafe class ImageTarget : IDisposable
{
    private readonly VulkanContext _context;
    private readonly VmaDevice.ImageBlock _memory;
    public Image Image => _memory.Image;
    public ulong Bytes => _memory.Bytes;
    public ImageView View { get; }
    public ImageSubresourceRange Range { get; }
    public Extent2D Extent { get; }
    public Format Format { get; }

    public ImageTarget(VulkanContext context, Extent2D extent, Format format, uint levels, bool depth, ImageUsageFlags usage = 0)
    {
        _context = context;
        Extent = extent;
        Format = format;
        Range = new()
        {
            AspectMask = depth ? ImageAspectFlags.DepthBit : ImageAspectFlags.ColorBit,
            LevelCount = levels, LayerCount = 1,
        };
        var info = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D, Format = format, Extent = new(extent.Width, extent.Height, 1),
            MipLevels = levels, ArrayLayers = 1, Samples = SampleCountFlags.Count1Bit, Tiling = ImageTiling.Optimal,
            Usage = usage != 0 ? usage : depth ? ImageUsageFlags.DepthStencilAttachmentBit :
                ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit,
            SharingMode = SharingMode.Exclusive,
        };
        _memory = context.CreateImage(info);
        try
        {
            var create = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = Image, ViewType = ImageViewType.Type2D, Format = format, SubresourceRange = Range,
            };
            if (format == Format.BC4UnormBlock)
                create.Components = new(ComponentSwizzle.R, ComponentSwizzle.R, ComponentSwizzle.R, ComponentSwizzle.One);
            Check(context.Api.CreateImageView(context.Device, &create, null, out var view), "vkCreateImageView");
            View = view;
        }
        catch { _memory.Dispose(); throw; }
    }

    public void Dispose()
    {
        _context.Api.DestroyImageView(_context.Device, View, null);
        _memory.Dispose();
    }
}

/// <summary>Only reset this slot after its fence. Swapchain presentation semaphores belong to their images.</summary>
internal sealed unsafe class RenderSlot : IDisposable
{
    private readonly VulkanContext _context;
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly CommandPool _pool;
    private QueryPool _queries;
    private const int PassLimit = 256;
    private RenderPassTiming[] _timings = [];
    private bool _profile;
    private int _count;
    public ReadOnlySpan<RenderPassTiming> Timings => _timings.AsSpan(0, _count);
    private readonly uint _validBits;
    private readonly float _period;
    private DescriptorPool _descriptors;
    private uint _capacity;
    private readonly Dictionary<(TextureData, Sampling), DescriptorSet> _sets = [];
    private readonly Dictionary<int, ImageTarget> _targets = [];
    private readonly Dictionary<int, ImageTarget> _colors = [];

    public readonly CommandBuffer Command;
    public readonly Semaphore Available;
    public readonly Fence Fence;
    public ulong Submission;
    public ulong ImageBytes { get; private set; }

    // One texture per layer per in-flight submission. Recycle only after this slot's fence.
    internal sealed class CanvasTexture(ImageTarget target)
    {
        public ImageTarget Target { get; } = target;
        public long Version;
    }

    private readonly List<CanvasTexture> _canvases = [];

    public int CanvasCount => _canvases.Count;

    public void TrimCanvases(int count)
    {
        while (_canvases.Count > count)
        {
            var last = _canvases[^1].Target;
            ImageBytes -= last.Bytes;
            last.Dispose();
            _canvases.RemoveAt(_canvases.Count - 1);
        }
    }

    public ImageView CanvasView(int index) => _canvases[index].Target.View;

    public CanvasTexture Canvas(int index, Extent2D extent)
    {
        if (index < _canvases.Count)
        {
            var old = _canvases[index];
            if (old.Target.Extent.Width == extent.Width && old.Target.Extent.Height == extent.Height) return old;
            TrimCanvases(index);
        }
        var image = new ImageTarget(_context, extent, Format.R8G8B8A8Unorm, 1, false);
        ImageBytes += image.Bytes;
        _canvases.Add(new(image));
        return _canvases[index];
    }
    public BufferSlice Instances;

    public RenderSlot(VulkanContext context, bool window)
    {
        _context = context;
        _vk = context.Api;
        _device = context.Device;
        try
        {
            var pool = new CommandPoolCreateInfo
            {
                SType = StructureType.CommandPoolCreateInfo, QueueFamilyIndex = context.GraphicsFamily,
            };
            Check(_vk.CreateCommandPool(_device, &pool, null, out _pool), "vkCreateCommandPool");
            var allocation = new CommandBufferAllocateInfo
            {
                SType = StructureType.CommandBufferAllocateInfo,
                CommandPool = _pool, Level = CommandBufferLevel.Primary, CommandBufferCount = 1,
            };
            Check(_vk.AllocateCommandBuffers(_device, &allocation, out Command), "vkAllocateCommandBuffers");
            if (window) Available = context.CreateSemaphore();
            var fence = new FenceCreateInfo { SType = StructureType.FenceCreateInfo };
            Check(_vk.CreateFence(_device, &fence, null, out Fence), "vkCreateFence");
            uint count;
            _vk.GetPhysicalDeviceQueueFamilyProperties(context.PhysicalDevice, &count, null);
            var families = new QueueFamilyProperties[count];
            fixed (QueueFamilyProperties* data = families)
                _vk.GetPhysicalDeviceQueueFamilyProperties(context.PhysicalDevice, &count, data);
            _validBits = families[context.GraphicsFamily].TimestampValidBits;
            if (_validBits > 0)
            {
                _vk.GetPhysicalDeviceProperties(context.PhysicalDevice, out var properties);
                _period = properties.Limits.TimestampPeriod;
                _queries = CreateQueries(2);
            }
        }
        catch { Dispose(); throw; }
    }

    private QueryPool CreateQueries(uint count)
    {
        var create = new QueryPoolCreateInfo
        {
            SType = StructureType.QueryPoolCreateInfo, QueryType = QueryType.Timestamp, QueryCount = count,
        };
        Check(_vk.CreateQueryPool(_device, &create, null, out var pool), "vkCreateQueryPool");
        return pool;
    }

    public readonly struct Sample(RenderSlot? owner, int index, long start, long bytes) : IDisposable
    {
        public void Dispose() => owner?.Finish(index, start, bytes);
    }

    public Sample Measure(string name)
    {
        if (!_profile) return default;
        if (_count == PassLimit) throw new InvalidOperationException("Too many timestamp samples in this frame.");
        int index = _count++;
        _timings[index] = new(name, 0, null);
        if (_validBits != 0) _vk.CmdWriteTimestamp2(Command, PipelineStageFlags2.AllCommandsBit, _queries, (uint)(2 + index * 2));
        return new(this, index, Stopwatch.GetTimestamp(), GC.GetAllocatedBytesForCurrentThread());
    }

    private void Finish(int index, long start, long bytes)
    {
        var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (_validBits != 0) _vk.CmdWriteTimestamp2(Command, PipelineStageFlags2.AllCommandsBit, _queries, (uint)(3 + index * 2));
        _timings[index] = _timings[index] with
        {
            CpuMilliseconds = elapsed, ThreadAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - bytes,
        };
    }

    public void ReserveColors(ReadOnlySpan<int> slots, Extent2D extent, Format format, bool needsDepth)
    {
        foreach (var (key, item) in _colors)
        {
            if (slots.Contains(key) && item.Format == format && item.Extent.Width == extent.Width && item.Extent.Height == extent.Height)
                continue;
            _colors.Remove(key);
            ImageBytes -= item.Bytes;
            item.Dispose();
        }
        foreach (int key in slots)
        {
            if (_colors.ContainsKey(key)) continue;
            var color = new ImageTarget(_context, extent, format, 1, false,
                ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit);
            ImageBytes += color.Bytes;
            _colors.Add(key, color);
        }
        if (needsDepth || _targets.Count == 0) return;
        foreach (var item in _targets.Values)
        {
            ImageBytes -= item.Bytes;
            item.Dispose();
        }
        _targets.Clear();
    }

    public ImageTarget Color(int slot) => _colors[slot];

    public ImageTarget Depth(int slot, Extent2D extent)
    {
        if (_targets.TryGetValue(slot, out var target))
        {
            if (target.Extent.Width == extent.Width && target.Extent.Height == extent.Height) return target;
            _targets.Remove(slot);
            ImageBytes -= target.Bytes;
            target.Dispose();
        }
        target = new(_context, extent, MeshPipelines.DepthFormat, 1, true,
            ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit);
        ImageBytes += target.Bytes;
        _targets.Add(slot, target);
        return target;
    }

    public double? Wait()
    {
        var fence = Fence;
        Check(_vk.WaitForFences(_device, 1, &fence, true, ulong.MaxValue), "vkWaitForFences");
        if (_queries.Handle == 0) return null;
        uint count = (uint)(2 + _count * 2);
        ulong* time = stackalloc ulong[(int)count];
        Check(_vk.GetQueryPoolResults(_device, _queries, 0, count, count * sizeof(ulong), time, sizeof(ulong),
            QueryResultFlags.Result64Bit | QueryResultFlags.ResultWaitBit), "vkGetQueryPoolResults");
        for (int i = 0; i < _count; i++)
            _timings[i] = _timings[i] with { GpuMilliseconds = Elapsed(time[2 + i * 2], time[3 + i * 2]) };
        return Elapsed(time[0], time[1]);
    }

    private double Elapsed(ulong start, ulong end) =>
        (unchecked(end - start) & (ulong.MaxValue >> (64 - (int)_validBits))) * (double)_period / 1_000_000;

    public void Begin(int batches, bool profile)
    {
        _profile = profile;
        _count = 0;
        if (profile && _timings.Length == 0)
        {
            if (_validBits != 0)
            {
                var pool = CreateQueries(2 + 2 * PassLimit);
                _vk.DestroyQueryPool(_device, _queries, null);
                _queries = pool;
            }
            _timings = new RenderPassTiming[PassLimit];
        }
        _sets.Clear();
        if (_capacity < batches)
        {
            if (_descriptors.Handle != 0) _vk.DestroyDescriptorPool(_device, _descriptors, null);
            _descriptors = default;
            _capacity = 0;
            uint capacity = Math.Max(64, System.Numerics.BitOperations.RoundUpToPowerOf2((uint)batches));
            var size = new DescriptorPoolSize(DescriptorType.CombinedImageSampler, capacity);
            var info = new DescriptorPoolCreateInfo
            {
                SType = StructureType.DescriptorPoolCreateInfo, MaxSets = capacity, PoolSizeCount = 1, PPoolSizes = &size,
            };
            Check(_vk.CreateDescriptorPool(_device, &info, null, out _descriptors), "vkCreateDescriptorPool");
            _capacity = capacity;
        }
        else if (_capacity != 0) Check(_vk.ResetDescriptorPool(_device, _descriptors, 0), "vkResetDescriptorPool");
        Check(_vk.ResetCommandPool(_device, _pool, 0), "vkResetCommandPool");
        var begin = new CommandBufferBeginInfo
        {
            SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit,
        };
        Check(_vk.BeginCommandBuffer(Command, &begin), "vkBeginCommandBuffer");
        if (_queries.Handle == 0) return;
        _vk.CmdResetQueryPool(Command, _queries, 0, profile ? 2 + 2 * PassLimit : 2u);
        _vk.CmdWriteTimestamp2(Command, PipelineStageFlags2.TopOfPipeBit, _queries, 0);
    }

    public DescriptorSet Descriptor(DescriptorSetLayout layout, TextureData texture, Sampling sampling,
        ImageView view, Sampler sampler)
    {
        if (_sets.TryGetValue((texture, sampling), out var set)) return set;
        set = Descriptor(layout, view, sampler);
        _sets.Add((texture, sampling), set);
        return set;
    }

    public DescriptorSet Descriptor(DescriptorSetLayout layout, ImageView view, Sampler sampler,
        ImageLayout imageLayout = ImageLayout.ShaderReadOnlyOptimal)
    {
        var info = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptors,
            DescriptorSetCount = 1, PSetLayouts = &layout,
        };
        Check(_vk.AllocateDescriptorSets(_device, &info, out var set), "vkAllocateDescriptorSets");
        var image = new DescriptorImageInfo(sampler, view, imageLayout);
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, DstSet = set, DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &image,
        };
        _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
        return set;
    }

    public void Submit(Semaphore available, Semaphore ready, ulong submission)
    {
        if (_queries.Handle != 0) _vk.CmdWriteTimestamp2(Command, PipelineStageFlags2.AllCommandsBit, _queries, 1);
        Check(_vk.EndCommandBuffer(Command), "vkEndCommandBuffer");
        var fence = Fence;
        Check(_vk.ResetFences(_device, 1, &fence), "vkResetFences");
        var wait = new SemaphoreSubmitInfo
        {
            SType = StructureType.SemaphoreSubmitInfo, Semaphore = available, StageMask = PipelineStageFlags2.AllCommandsBit,
        };
        var command = new CommandBufferSubmitInfo { SType = StructureType.CommandBufferSubmitInfo, CommandBuffer = Command };
        var signal = new SemaphoreSubmitInfo
        {
            SType = StructureType.SemaphoreSubmitInfo, Semaphore = ready, StageMask = PipelineStageFlags2.AllCommandsBit,
        };
        var submit = new SubmitInfo2
        {
            SType = StructureType.SubmitInfo2,
            WaitSemaphoreInfoCount = available.Handle == 0 ? 0u : 1u, PWaitSemaphoreInfos = &wait,
            CommandBufferInfoCount = 1, PCommandBufferInfos = &command,
            SignalSemaphoreInfoCount = ready.Handle == 0 ? 0u : 1u, PSignalSemaphoreInfos = &signal,
        };
        Check(_vk.QueueSubmit2(_context.GraphicsQueue, 1, &submit, fence), "vkQueueSubmit2");
        Submission = submission;
    }

    public void Dispose()
    {
        TrimCanvases(0);
        foreach (var target in _targets.Values) target.Dispose();
        foreach (var target in _colors.Values) target.Dispose();
        if (_descriptors.Handle != 0) _vk.DestroyDescriptorPool(_device, _descriptors, null);
        if (_queries.Handle != 0) _vk.DestroyQueryPool(_device, _queries, null);
        if (Available.Handle != 0) _vk.DestroySemaphore(_device, Available, null);
        if (Fence.Handle != 0) _vk.DestroyFence(_device, Fence, null);
        if (_pool.Handle != 0) _vk.DestroyCommandPool(_device, _pool, null);
    }
}
