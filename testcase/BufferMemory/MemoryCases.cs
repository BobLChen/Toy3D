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
        foreach (var strategy in strategies)
        {
            foreach (int count in new[] { 0, 64, 1024, 4096 }) Measure(strategy, count);
        }
        Console.WriteLine();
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
        double? native = strategy == BufferAlgorithms.FirstFit ? 0 : (nativeLive - nativeBase) / (double)copies;
        double? empty = strategy == BufferAlgorithms.FirstFit ? 0 : (nativeEmpty - nativeBase) / (double)copies;
        double? perSlice = count == 0 ? null : (managed + native) / count;
        Console.WriteLine($"| {strategy.Name} | {count} | {managed:F0} | {Bytes(native)} | {Bytes(managed + native)} | {perSlice?.ToString("F1") ?? "—"} | {Bytes((double)retained / copies + empty)} | {(double)total / copies:F0} | {Bytes((nativeEnd - nativeBase) / (double)copies)} |");

        static string Bytes(double? value) => value?.ToString("F0") ?? "—";
    }

    private static void Fill(IRangeAllocator ranges, Span<ulong> offsets)
    {
        for (int i = 0; i < offsets.Length; i++)
        {
            ulong size = (ulong)(1 + i * 2053 % 4096);
            if (!ranges.TryAllocate(size, 256, out offsets[i]))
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
