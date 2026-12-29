using System.Numerics;
using BufferRanges;
using piko.VulkanMemoryAllocator;
using Silk.NET.Vulkan;

namespace VulkanMemory;

public static class BufferAlgorithms
{
    public static AllocationStrategy Tlsf { get; } = new("tlsf", size => new VmaRanges(size, 0));

    public static AllocationStrategy Linear { get; } = new("linear",
        size => new VmaRanges(size, VirtualBlockCreateFlagBits.LinearAlgorithmBit));

    public static AllocationStrategy FirstFit { get; } = new("first-fit", size => new FirstFitAllocator(size));

    public static AllocationStrategy Buddy { get; } = new("buddy", size => new BuddyAllocator(size));
}

// VMA virtual blocks manage offsets only. Never expose their native allocation handles to callers.
internal sealed unsafe class VmaRanges : IRangeAllocator
{
    private readonly Dictionary<ulong, VirtualAllocation> _allocations = [];
    private readonly ulong _capacity;
    private VirtualBlock _block;

    public VmaRanges(ulong capacity, VirtualBlockCreateFlagBits flags)
    {
        _capacity = capacity;
        var info = new VirtualBlockCreateInfo { Size = capacity, Flags = (uint)flags };
        VirtualBlock block;
        VmaDevice.Check(VMA.CreateVirtualBlock(&info, &block), "vmaCreateVirtualBlock");
        _block = block;
    }

    public bool TryAllocate(ulong size, ulong alignment, out ulong offset)
    {
        ObjectDisposedException.ThrowIf(_block.IsNull, this);
        ArgumentOutOfRangeException.ThrowIfZero(size);
        if (!BitOperations.IsPow2(alignment))
        {
            throw new ArgumentOutOfRangeException(nameof(alignment));
        }

        offset = 0;
        if (size > _capacity)
        {
            return false;
        }
        var info = new VirtualAllocationCreateInfo { Size = size, Alignment = alignment };
        VirtualAllocation allocation;
        ulong position;
        var result = VMA.VirtualAllocate(_block, &info, &allocation, &position);
        if (result == Result.ErrorOutOfDeviceMemory)
        {
            return false;
        }
        VmaDevice.Check(result, "vmaVirtualAllocate");
        _allocations.Add(position, allocation);
        offset = position;
        return true;
    }

    public void Free(ulong offset)
    {
        ObjectDisposedException.ThrowIf(_block.IsNull, this);
        if (!_allocations.Remove(offset, out var allocation))
        {
            throw new ArgumentException("Unknown or already released offset.", nameof(offset));
        }
        VMA.VirtualFree(_block, allocation);
    }

    public void Dispose()
    {
        if (!_block.IsNull)
        {
            VMA.ClearVirtualBlock(_block);
            VMA.DestroyVirtualBlock(_block);
            _block = default;
            _allocations.Clear();
        }
    }
}
