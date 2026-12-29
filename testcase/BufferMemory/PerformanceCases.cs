using System.Diagnostics;
using System.Numerics;
using BufferRanges;

internal static class PerformanceCases
{
    private const int Width = 512;
    private const int Warmup = 16;
    private const int Samples = 320;
    private enum Order { Fifo, Stack, Random, Refill }
    private readonly record struct Request(ulong Size, ulong Alignment);
    private sealed record Batch(Request[] Requests, int[] Release);

    public static void Run(AllocationStrategy[] strategies)
    {
        Console.WriteLine("## 单线程算法耗时\n");
        Console.WriteLine($"预热 {Warmup} 批，测量 {Samples} 批。耗时为每批均摊的 ns/次，吞吐量按分配和释放的总操作数计算。\n");
        Console.WriteLine("| 申请尺寸和释放方式 | 算法 | 各分配/释放次数 | 分配 P50 | 分配 P95 | 释放 P50 | 释放 P95 | 百万次/秒 | 热循环托管新增 B |");
        Console.WriteLine("|---|---|---:|---:|---:|---:|---:|---:|---:|");
        Compare("64 B 栈", 64, 64, 4, 4, Order.Stack);
        Compare("1–256 B 随机", 1, 256, 0, 6, Order.Random);
        Compare("257 B–4 KB FIFO", 257, 4096, 8, 8, Order.Fifo);
        Compare("4–64 KB 随机", 4097, 65_536, 0, 12, Order.Random);
        Compare("64 KB–4 MB 随机", 65_537, 4 << 20, 12, 12, Order.Random);
        Compare("4–64 MB FIFO", (4 << 20) + 1, 64 << 20, 16, 16, Order.Fifo);
        Compare("混合尺寸隔项回填", 0, 64 << 20, 0, 16, Order.Refill);
        Console.WriteLine();

        void Compare(string name, int min, int max, int minBits, int maxBits, Order order)
        {
            var random = new Random(2026);
            int count = order == Order.Refill ? Width + Width / 2 : Width;
            var batches = new Batch[Warmup + Samples];
            ulong capacity = 0;
            for (int b = 0; b < batches.Length; b++)
            {
                var requests = new Request[count];
                ulong padded = 0, rounded = 0;
                for (int i = 0; i < count; i++)
                {
                    int exp = random.Next(26);
                    int size = min == 0 ? random.Next(1 << exp, 2 << exp) : random.Next(min, max + 1);
                    ulong alignment = 1UL << random.Next(minBits, maxBits + 1);
                    requests[i] = new Request((ulong)size, alignment);
                    padded += (ulong)size + alignment - 1;
                    rounded += BitOperations.RoundUpToPowerOf2(Math.Max((ulong)size, alignment));
                }
                // Give every strategy the same headroom. Rejections are measured only in StressCases.
                capacity = Math.Max(capacity, Math.Max(padded, rounded));
                var release = Enumerable.Range(0, count).ToArray();
                if (order == Order.Stack) Array.Reverse(release);
                if (order == Order.Random) random.Shuffle(release);
                if (order == Order.Refill)
                {
                    for (int i = 0; i < Width / 2; i++)
                    {
                        release[i] = 2 * i;
                        release[i + Width / 2] = 2 * i + 1;
                    }
                    random.Shuffle(release.AsSpan(Width / 2));
                }
                batches[b] = new Batch(requests, release);
            }
            capacity = BitOperations.RoundUpToPowerOf2(capacity);
            foreach (var strategy in strategies) Measure(name, strategy, capacity, batches, count);
        }
    }

    private static void Measure(string name, AllocationStrategy strategy, ulong capacity, Batch[] batches, int count)
    {
        using var allocator = strategy.Create(capacity);
        var offsets = new ulong[count];
        var alloc = new double[Samples];
        var free = new double[Samples];
        double ns = 1e9 / Stopwatch.Frequency / count;
        long totalTicks = 0, before = 0;
        for (int b = 0; b < batches.Length; b++)
        {
            if (b == Warmup) before = GC.GetAllocatedBytesForCurrentThread();
            var batch = batches[b];
            long start = Stopwatch.GetTimestamp();
            Allocate(batch.Requests, 0, Width);
            long middle = Stopwatch.GetTimestamp();
            int firstRelease = count == Width ? Width : Width / 2;
            Release(batch.Release, 0, firstRelease);
            long end = Stopwatch.GetTimestamp();
            long allocations = middle - start;
            long releases = end - middle;
            if (count > Width)
            {
                start = Stopwatch.GetTimestamp();
                Allocate(batch.Requests, Width, count);
                middle = Stopwatch.GetTimestamp();
                Release(batch.Release, firstRelease, count);
                end = Stopwatch.GetTimestamp();
                allocations += middle - start;
                releases += end - middle;
            }
            if (b < Warmup) continue;
            alloc[b - Warmup] = allocations * ns;
            free[b - Warmup] = releases * ns;
            totalTicks += allocations + releases;
        }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Array.Sort(alloc);
        Array.Sort(free);
        int p50 = Samples / 2 - 1, p95 = Samples * 95 / 100 - 1;
        double throughput = 2.0 * count * Samples * Stopwatch.Frequency / totalTicks / 1e6;
        Console.WriteLine($"| {name} | {strategy.Name} | {count * Samples} | {alloc[p50]:F1} | {alloc[p95]:F1} | {free[p50]:F1} | {free[p95]:F1} | {throughput:F2} | {bytes} |");

        void Allocate(Request[] requests, int from, int to)
        {
            for (int i = from; i < to; i++)
            {
                if (!allocator.TryAllocate(requests[i].Size, requests[i].Alignment, out offsets[i]))
                    throw new InvalidOperationException($"{strategy.Name} failed an unconstrained request in {name}.");
            }
        }

        void Release(int[] indices, int from, int to)
        {
            for (int i = from; i < to; i++) allocator.Free(offsets[indices[i]]);
        }
    }
}
