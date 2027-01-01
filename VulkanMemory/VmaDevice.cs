using BufferRanges;
using piko.VulkanMemoryAllocator;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace VulkanMemory;

public enum BufferAccess
{
    Device,
    Upload,
    Readback,
}

/// <summary>Live VMA allocations and their backing VkDeviceMemory blocks, summed across heaps.</summary>
public readonly record struct VmaUsage(uint AllocationCount, uint BlockCount, ulong AllocationBytes, ulong BlockBytes);

/// <summary>Owns one AMD VMA allocator. Dispose pools before this object, and this object before VkDevice.</summary>
public sealed unsafe class VmaDevice : IDisposable
{
    private readonly PhysicalDeviceLimits _limits;
    private readonly bool _bufferDeviceAddress;
    private Allocator _allocator;
    private readonly Lock _lifetime = new();
    private int _owners;

    public VmaDevice(Vk api, Instance instance, PhysicalDevice physicalDevice, Device device, uint apiVersion,
        bool bufferDeviceAddress = false, bool memoryBudget = false)
        : this(api, instance, physicalDevice, device, apiVersion, bufferDeviceAddress, memoryBudget, 0) { }

    /// <param name="preferredBlockMB">Preferred VMA block size for large heaps in MiB. Zero selects VMA's default.</param>
    public VmaDevice(Vk api, Instance instance, PhysicalDevice physicalDevice, Device device, uint apiVersion,
        bool bufferDeviceAddress, bool memoryBudget, uint preferredBlockMB)
    {
        ArgumentNullException.ThrowIfNull(api);
        if (instance.Handle == 0 || physicalDevice.Handle == 0 || device.Handle == 0)
        {
            throw new ArgumentException("Expected a live Vulkan instance, physical device and device.");
        }
        api.GetPhysicalDeviceProperties(physicalDevice, out var properties);
        _limits = properties.Limits;
        _bufferDeviceAddress = bufferDeviceAddress;
        var info = new AllocatorCreateInfo
        {
            Instance = instance,
            PhysicalDevice = physicalDevice,
            Device = device,
            VulkanApiVersion = apiVersion,
            PreferredLargeHeapBlockSize = (ulong)preferredBlockMB << 20,
            Flags = (uint)((bufferDeviceAddress ? AllocatorCreateFlagBits.BufferDeviceAddressBit : 0) |
                           (memoryBudget ? AllocatorCreateFlagBits.ExtMemoryBudgetBit : 0)),
        };
        Allocator allocator;
        Check(VMA.CreateAllocator(&info, &allocator), "vmaCreateAllocator");
        _allocator = allocator;
    }

    public BufferPool CreatePool(ulong blockSize, BufferUsageFlags usage, BufferAccess access, AllocationStrategy strategy)
    {
        if (usage == 0 || ((usage & BufferUsageFlags.ShaderDeviceAddressBit) != 0 && !_bufferDeviceAddress))
        {
            throw new ArgumentOutOfRangeException(nameof(usage));
        }
        if (!Enum.IsDefined(access))
        {
            throw new ArgumentOutOfRangeException(nameof(access));
        }
        // A pool owns the allocator even before its first block and after TrimIdle.
        Retain();
        try
        {
            return new BufferPool(blockSize, strategy, size => new Block(this, size, usage, access))
                { OnDisposed = Release };
        }
        catch { Release(); throw; }
    }

    public ImageBlock CreateImage(ImageCreateInfo info)
    {
        Retain();
        try { return new ImageBlock(this, info); }
        catch { Release(); throw; }
    }

    private void Retain()
    {
        lock (_lifetime)
        {
            ObjectDisposedException.ThrowIf(_allocator.IsNull, this);
            _owners++;
        }
    }

    private void Release()
    {
        lock (_lifetime) _owners--;
    }

    public sealed class ImageBlock : IDisposable
    {
        private readonly VmaDevice _owner;
        private readonly Allocation _allocation;
        private int _disposed;
        public Image Image { get; }
        public ulong Bytes { get; }

        internal ImageBlock(VmaDevice owner, ImageCreateInfo info)
        {
            _owner = owner;
            var request = new AllocationCreateInfo { Usage = MemoryUsage.AutoPreferDevice };
            Image image;
            Allocation allocation;
            AllocationInfo details;
            Check(VMA.CreateImage(owner._allocator, &info, &request, &image, &allocation, &details), "vmaCreateImage");
            _allocation = allocation;
            Image = image;
            Bytes = details.Size;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            VMA.DestroyImage(_owner._allocator, Image, _allocation);
            _owner.Release();
        }
    }

    [System.Runtime.CompilerServices.InlineArray((int)Vk.MaxMemoryHeaps)]
    private struct HeapBudgets
    {
        private Budget _first;
    }

    /// <summary>Allocator-local snapshot. Excludes swapchains, external images and other Vulkan allocators.</summary>
    public VmaUsage GetMemoryUsage()
    {
        var budgets = new HeapBudgets();
        lock (_lifetime)
        {
            ObjectDisposedException.ThrowIf(_allocator.IsNull, this);
            VMA.GetHeapBudgets(_allocator, (Budget*)&budgets);
        }
        uint allocations = 0, blocks = 0;
        ulong allocationBytes = 0, blockBytes = 0;
        for (int i = 0; i < Vk.MaxMemoryHeaps; i++)
        {
            ref readonly var stats = ref budgets[i].Statistics;
            allocations += stats.AllocationCount;
            blocks += stats.BlockCount;
            allocationBytes += stats.AllocationBytes;
            blockBytes += stats.BlockBytes;
        }
        return new(allocations, blocks, allocationBytes, blockBytes);
    }

    public void Dispose()
    {
        lock (_lifetime)
        {
            if (_owners != 0)
                throw new InvalidOperationException("Dispose all images and buffer pools before destroying the VMA allocator.");
            if (_allocator.IsNull) return;
            VMA.DestroyAllocator(_allocator);
            _allocator = default;
        }
    }

    internal static void Check(Result result, string operation)
    {
        if (result != Result.Success)
        {
            throw new InvalidOperationException($"{operation} failed with {result}.");
        }
    }

    private sealed class Block : IBufferBlock
    {
        private readonly VmaDevice _owner;
        private readonly BufferAccess _access;
        private readonly ulong _size;
        private Allocation _allocation;

        public Buffer Buffer { get; }
        public ulong MinimumAlignment { get; }

        public Block(VmaDevice owner, ulong size, BufferUsageFlags usage, BufferAccess access)
        {
            ObjectDisposedException.ThrowIf(owner._allocator.IsNull, owner);
            _owner = owner;
            _access = access;
            _size = size;
            var bufferInfo = new BufferCreateInfo
            {
                SType = StructureType.BufferCreateInfo,
                Size = size,
                Usage = usage,
                SharingMode = SharingMode.Exclusive,
            };
            var allocationInfo = new AllocationCreateInfo
            {
                Usage = access == BufferAccess.Device ? MemoryUsage.AutoPreferDevice : MemoryUsage.Auto,
                Flags = access switch
                {
                    BufferAccess.Upload => (uint)AllocationCreateFlagBits.HostAccessSequentialWriteBit,
                    BufferAccess.Readback => (uint)AllocationCreateFlagBits.HostAccessRandomBit,
                    _ => 0,
                },
            };
            Allocation allocation;
            Buffer buffer;
            Check(VMA.CreateBuffer(owner._allocator, &bufferInfo, &allocationInfo, &buffer, &allocation, null),
                "vmaCreateBuffer");
            _allocation = allocation;
            Buffer = buffer;

            ulong alignment = 1;
            if ((usage & BufferUsageFlags.UniformBufferBit) != 0)
            {
                alignment = Math.Max(alignment, owner._limits.MinUniformBufferOffsetAlignment);
            }
            if ((usage & BufferUsageFlags.StorageBufferBit) != 0)
            {
                alignment = Math.Max(alignment, owner._limits.MinStorageBufferOffsetAlignment);
            }
            if (access != BufferAccess.Device)
            {
                // Two independently written slices must not share a non-coherent cache atom.
                uint flags;
                VMA.GetAllocationMemoryProperties(owner._allocator, allocation, &flags);
                if ((flags & (uint)MemoryPropertyFlags.HostCoherentBit) == 0)
                {
                    alignment = Math.Max(alignment, owner._limits.NonCoherentAtomSize);
                }
            }
            MinimumAlignment = alignment;
        }

        public void Write(ulong offset, ReadOnlySpan<byte> data)
        {
            ValidateCopy(BufferAccess.Upload, offset, data.Length);
            fixed (byte* source = data)
            {
                Check(VMA.CopyMemoryToAllocation(_owner._allocator, (nint)source, _allocation, offset, (ulong)data.Length),
                    "vmaCopyMemoryToAllocation");
            }
        }

        public void Read(ulong offset, Span<byte> destination)
        {
            ValidateCopy(BufferAccess.Readback, offset, destination.Length);
            fixed (byte* target = destination)
            {
                Check(VMA.CopyAllocationToMemory(_owner._allocator, _allocation, offset, (nint)target, (ulong)destination.Length),
                    "vmaCopyAllocationToMemory");
            }
        }

        private void ValidateCopy(BufferAccess required, ulong offset, int length)
        {
            ObjectDisposedException.ThrowIf(_allocation.IsNull, this);
            if (_access != required)
            {
                throw new InvalidOperationException($"This operation requires a {required} pool.");
            }
            if (length == 0 || offset > _size || (ulong)length > _size - offset)
            {
                throw new ArgumentOutOfRangeException(nameof(length));
            }
        }

        public void Dispose()
        {
            if (!_allocation.IsNull)
            {
                VMA.DestroyBuffer(_owner._allocator, Buffer, _allocation);
                _allocation = default;
            }
        }
    }
}
