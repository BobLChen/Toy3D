using BufferRanges;
using Silk.NET.Vulkan;
using VulkanMemory;

internal static class GpuPoolCases
{
    private const ulong BlockSize = 2UL << 20;
    private const int Width = 512;
    private const int Rounds = 128;

    public static void Run(VmaDevice memory, AllocationStrategy strategy)
    {
        using var pool = memory.CreatePool(BlockSize, BufferUsageFlags.TransferDstBit, BufferAccess.Device, strategy);
        var random = new Random(5678);
        var slots = new BufferSlice[Width];
        int allocated = 0, freed = 0;
        ulong requested = 0, peak = 0, peakAllocations = 0, peakBlocks = 0;
        try
        {
            for (int round = 0; round < Rounds; round++)
            {
                Fill(1);
                for (int refill = 0; refill < 3; refill++)
                {
                    Release(2);
                    Fill(2);
                }
                Release(1);
                if (pool.BlockCount != 1 || pool.LiveCount != 0 || pool.PendingCount != 0 || requested != 0)
                    throw new InvalidOperationException($"{strategy.Name} failed GPU pool reclamation.");
            }
        }
        finally
        {
            Release(1);
        }
        if (allocated != freed) throw new InvalidOperationException("Unbalanced GPU allocations.");
        var retained = memory.GetMemoryUsage();
        if (pool.TrimIdle() != BlockSize || pool.CapacityBytes != 0 || memory.GetMemoryUsage().AllocationBytes >= retained.AllocationBytes)
            throw new InvalidOperationException("Trimming did not release the pool's idle VMA allocation.");
        Console.WriteLine($"| {strategy.Name} | {allocated} | {freed} | {Mb(peak):F2} | {Mb(peakAllocations):F2} | {Mb(peakBlocks):F2} | {Mb(retained.AllocationBytes):F2} |");

        void Fill(int stride)
        {
            for (int i = 0; i < Width; i += stride)
            {
                int exp = random.Next(18);
                ulong size = i == 0 ? BlockSize : (ulong)random.Next(1 << exp, 2 << exp);
                ulong alignment = 1UL << random.Next(17);
                var slice = slots[i] = pool.Allocate(size, alignment);
                allocated++;
                requested += size;
                if (slice.Buffer.Handle == 0 || slice.Size != size || slice.Offset > BlockSize - size || slice.Offset % alignment != 0)
                    throw new InvalidOperationException("Invalid device buffer range.");
            }
            var usage = memory.GetMemoryUsage();
            if (pool.LiveBytes != requested || pool.PendingBytes != 0 || pool.CapacityBytes < requested)
                throw new InvalidOperationException("Invalid buffer pool byte counters.");
            if (usage.AllocationBytes < requested || usage.BlockBytes < usage.AllocationBytes)
                throw new InvalidOperationException("Invalid VMA device memory counters.");
            peak = Math.Max(peak, requested);
            peakAllocations = Math.Max(peakAllocations, usage.AllocationBytes);
            peakBlocks = Math.Max(peakBlocks, usage.BlockBytes);
        }

        void Release(int stride)
        {
            for (int i = 0; i < Width; i += stride)
            {
                if (slots[i].Size == 0) continue;
                pool.Retire(slots[i], 0);
                requested -= slots[i].Size;
                freed++;
                slots[i] = default;
            }
        }

        static double Mb(ulong bytes) => bytes / (1024.0 * 1024);
    }
}
