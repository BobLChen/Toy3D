using BufferRanges;
using VulkanMemory;

internal static class MemoryCases
{
    private const ulong Capacity = 32UL << 20;

    public static void Run(AllocationStrategy[] strategies)
    {
        Console.WriteLine("## 每个分配器的 CPU 元数据开销\n");
        Console.WriteLine("容量 32 MB，申请尺寸 1–4096 B，按 256 B 对齐。单位为 B。存活量是批量取样的单实例估值，排除虚拟区间本身。\n");
        Console.WriteLine("| 算法 | 活跃区间 | 托管存活 | 原生存活 | 存活总计 | 平均每区间 | 释放后保留 | 托管累计新增 | 销毁后原生堆差值 |");
        Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|");
        _ = NativeHeap.AllocatedBytes();
        int[] counts = [0, 64, 1024, 4096];
        foreach (var strategy in strategies)
        {
            foreach (int count in counts) Measure(strategy, count);
        }
        Console.WriteLine();
        MeasureBuddyRounding(counts);
    }

    // Allocate caller-owned buffers before the baseline and keep them rooted through both snapshots.
    private static void Measure(AllocationStrategy strategy, int count)
    {
        int copies = Math.Clamp(65_536 / Math.Max(1, count), 16, 256);
        var allocators = new IRangeAllocator[copies];
        var offsets = new ulong[copies * count];
        long baseline = GC.GetTotalMemory(true);
        long? nativeBase = NativeHeap.AllocatedBytes();
        long? nativeLive, nativeEmpty;
        long live, retained, total;
        try
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < copies; i++)
            {
                allocators[i] = strategy.Create(Capacity);
                Fill(allocators[i], offsets.AsSpan(i * count, count));
            }
            total = GC.GetAllocatedBytesForCurrentThread() - before;
            live = GC.GetTotalMemory(true) - baseline;
            nativeLive = NativeHeap.AllocatedBytes();
            before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < copies; i++)
            {
                Empty(allocators[i], offsets.AsSpan(i * count, count));
            }
            total += GC.GetAllocatedBytesForCurrentThread() - before;
            retained = GC.GetTotalMemory(true) - baseline;
            nativeEmpty = NativeHeap.AllocatedBytes();
            GC.KeepAlive(offsets);
        }
        finally
        {
            foreach (var allocator in allocators) allocator?.Dispose();
        }
        long? nativeEnd = NativeHeap.AllocatedBytes();
        double managed = (double)live / copies;
        bool managedOnly = strategy == BufferAlgorithms.FirstFit || strategy == BufferAlgorithms.Buddy;
        double? native = managedOnly ? 0 : (nativeLive - nativeBase) / (double)copies;
        double? empty = managedOnly ? 0 : (nativeEmpty - nativeBase) / (double)copies;
        double? perSlice = count == 0 ? null : (managed + native) / count;
        Console.WriteLine($"| {strategy.Name} | {count} | {managed:F0} | {Bytes(native)} | {Bytes(managed + native)} | {perSlice?.ToString("F1") ?? "—"} | {Bytes((double)retained / copies + empty)} | {(double)total / copies:F0} | {Bytes((nativeEnd - nativeBase) / (double)copies)} |");

        static string Bytes(double? value) => value?.ToString("F0") ?? "—";
    }

    private static void MeasureBuddyRounding(int[] counts)
    {
        Console.WriteLine("## Buddy 区间取整开销\n");
        Console.WriteLine("重放相同的 256 B 对齐请求。额外占用率按额外字节除以申请字节计算。\n");
        Console.WriteLine("| 活跃区间 | 申请 B | 预留 B | 额外 B | 额外占用率 |");
        Console.WriteLine("|---:|---:|---:|---:|---:|");
        foreach (int count in counts)
        {
            if (count == 0) continue;
            using var buddy = new BuddyAllocator(Capacity);
            var offsets = new ulong[count];
            Fill(buddy, offsets);
            ulong requested = 0, expected = 0;
            for (int i = 0; i < count; i++)
            {
                ulong size = RequestSize(i);
                requested += size;
                expected += System.Numerics.BitOperations.RoundUpToPowerOf2(Math.Max(size, 256UL));
            }
            if (buddy.ReservedBytes != expected) throw new InvalidOperationException("Incorrect buddy reservation.");
            ulong padding = buddy.ReservedBytes - requested;
            Console.WriteLine($"| {count} | {requested} | {buddy.ReservedBytes} | {padding} | {100.0 * padding / requested:F2}% |");
            Empty(buddy, offsets);
            if (buddy.ReservedBytes != 0) throw new InvalidOperationException("Unreleased buddy reservation.");
        }
        Console.WriteLine();
    }

    private static ulong RequestSize(int index) => (ulong)(1 + index * 2053 % 4096);

    private static void Fill(IRangeAllocator ranges, Span<ulong> offsets)
    {
        for (int i = 0; i < offsets.Length; i++)
        {
            if (!ranges.TryAllocate(RequestSize(i), 256, out offsets[i]))
                throw new InvalidOperationException("Metadata workload exceeded the block capacity.");
        }
    }

    private static void Empty(IRangeAllocator ranges, ReadOnlySpan<ulong> offsets)
    {
        for (int parity = 0; parity < 2; parity++)
            for (int i = parity; i < offsets.Length; i += 2)
                ranges.Free(offsets[i]);
    }
}
