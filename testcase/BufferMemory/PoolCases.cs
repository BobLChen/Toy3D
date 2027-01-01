using System.Diagnostics;
using BufferRanges;
using VulkanMemory;

internal static class PoolCases
{
    private const ulong Capacity = 4096;

    public static void Run(AllocationStrategy[] strategies)
    {
        foreach (var strategy in strategies)
        {
            Measure(strategy, 64, 1024, warmup: true);
            Measure(strategy, 4096, 4097);
            Measure(strategy, 4096, 3072);
            Measure(strategy, 8192, 1024);
        }
        PageOrder();
        Interleave(strategies);
        Limits();
        Console.WriteLine("PASS · buffer pool allocation, 32768 mixed operations, timeline collection and trim");
    }

    private static void Measure(AllocationStrategy strategy, int count, ulong size, bool warmup = false)
    {
        ulong handle = 0;
        using var pool = new BufferPool(Capacity, strategy, _ => new TestBlock(++handle));
        var slices = new BufferSlice[count];
        long baseline = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++)
            slices[i] = pool.Allocate(size, 16);
        long filled = Stopwatch.GetTimestamp();
        int blocks = pool.BlockCount;
        Require(pool.LiveCount == count && blocks == (size == 1024 ? count / 4 : count));
        Require(pool.LiveBytes == size * (ulong)count && pool.PendingBytes == 0);
        Require(pool.CapacityBytes == (ulong)blocks * Math.Max(Capacity, size));
        for (int i = 0; i < count; i++)
            pool.Retire(slices[i], 1 + (ulong)(i % 4));
        Require(pool.LiveCount == 0 && pool.PendingCount == count);
        pool.Collect(2);
        Require(pool.PendingCount == count / 2 && pool.PendingBytes == size * (ulong)count / 2);
        Require(pool.LiveBytes == 0);
        pool.Collect(4);
        Require(pool.PendingCount == 0 && pool.BlockCount == (size > Capacity ? 0 : 1));
        long end = Stopwatch.GetTimestamp();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - baseline;
        Require(pool.PendingBytes == 0 && pool.TrimIdle() == (size > Capacity ? 0 : Capacity));
        Require(pool.CapacityBytes == 0 && pool.BlockCount == 0);
        if (!warmup)
            Console.WriteLine($"[Pool] {strategy.Name} {count} x {size} B, {blocks} blocks, " +
                $"allocate {Stopwatch.GetElapsedTime(start, filled).TotalMilliseconds:F3} ms, " +
                $"retire+collect {Stopwatch.GetElapsedTime(filled, end).TotalMilliseconds:F3} ms, {bytes} B managed");
    }

    private static void PageOrder()
    {
        ulong handle = 0;
        using var pool = new BufferPool(Capacity, BufferAlgorithms.FirstFit, _ => new TestBlock(++handle));
        // Adjacent full pages, then a fragmented one whose total space exceeds its largest hole.
        var slots = new BufferSlice[64];
        for (int i = 0; i < slots.Length; i++) slots[i] = pool.Allocate(1024);
        pool.Retire(slots[16], 0);
        pool.Retire(slots[18], 0);
        pool.Retire(slots[37], 0);
        pool.Retire(slots[38], 0);
        pool.Retire(slots[39], 0);
        pool.Retire(slots[62], 0);
        pool.Retire(slots[63], 0);
        // Leave fewer than half the slots in use and force stable compaction on append.
        for (int i = 0; i < slots.Length; i++)
            if (i / 4 is not (4 or 9 or 15)) pool.Retire(slots[i], 0);
        pool.TrimIdle();
        var large = pool.Allocate(Capacity);
        var first = pool.Allocate(2048);
        Require(first.Buffer.Handle == slots[36].Buffer.Handle && first.Offset == 1024);
        Require(pool.TrimExcess() == 0);
        pool.SwitchStrategy(BufferAlgorithms.Buddy);
        var temporary = pool.Allocate(512);
        pool.SwitchStrategy(BufferAlgorithms.FirstFit);
        var second = pool.Allocate(1024);
        Require(second.Buffer.Handle == slots[17].Buffer.Handle && second.Offset == 0);
        foreach (int i in new[] { 17, 19, 36, 60, 61 }) pool.Retire(slots[i], 0);
        foreach (var slice in new[] { large, first, second, temporary }) pool.Retire(slice, 0);
        Require(pool.LiveCount == 0 && pool.BlockCount == 1);
    }

    private sealed class ObservedBlock(ulong id, Action release) : IBufferBlock
    {
        public Silk.NET.Vulkan.Buffer Buffer { get; } = new(id);
        public ulong MinimumAlignment => 16;
        public void Write(ulong offset, ReadOnlySpan<byte> data) => throw new NotSupportedException();
        public void Read(ulong offset, Span<byte> data) => throw new NotSupportedException();
        public void Dispose() => release();
    }

    private static void Interleave(AllocationStrategy[] strategies)
    {
        var random = new Random(373);
        var blocks = new Dictionary<ulong, (ulong Size, AllocationStrategy Owner)>();
        var live = new List<BufferSlice>();
        var waiting = new List<(BufferSlice Slice, ulong Until)>();
        ulong handle = 0, allocated = 0, completed = 0;
        var strategy = strategies[0];
        using var pool = new BufferPool(Capacity, strategy, size =>
        {
            ulong id = ++handle;
            blocks.Add(id, (size, strategy));
            allocated += size;
            return new ObservedBlock(id, () =>
            {
                Require(blocks.Remove(id));
                allocated -= size;
            });
        });
        for (int step = 0; step < 32768; step++)
        {
            if (step % 97 == 0)
            {
                strategy = strategies[random.Next(strategies.Length)];
                pool.SwitchStrategy(strategy);
            }
            if (step % 17 == 0)
            {
                completed++;
                pool.Collect(completed);
                waiting.RemoveAll(item => item.Until <= completed);
            }
            if (step % 71 == 0)
            {
                ulong before = allocated;
                Require(before - pool.TrimExcess() == allocated && pool.TrimIdle() == 0);
            }
            if (live.Count == 0 || (live.Count < 128 && random.Next(100) < 55))
            {
                ulong size = (ulong)random.Next(1, step % 7 == 0 ? 8193 : 1025);
                ulong alignment = 1UL << random.Next(13);
                var slice = pool.Allocate(size, alignment);
                var block = blocks[slice.Buffer.Handle];
                Require(block.Owner == strategy && slice.Size == size && slice.Offset <= block.Size - size);
                Require(slice.Offset % Math.Max(16UL, alignment) == 0);
                foreach (var other in live) Disjoint(slice, other);
                foreach (var other in waiting) Disjoint(slice, other.Slice);
                live.Add(slice);
            }
            else
            {
                int i = random.Next(live.Count);
                var slice = live[i];
                live.RemoveAt(i);
                ulong until = step % 3 == 0 ? 0 : completed + (ulong)random.Next(8);
                pool.Retire(slice, until);
                if (until > completed) waiting.Add((slice, until));
            }
            ulong liveBytes = 0, pendingBytes = 0;
            foreach (var item in live)
            {
                Require(blocks.ContainsKey(item.Buffer.Handle));
                liveBytes += item.Size;
            }
            foreach (var item in waiting)
            {
                Require(blocks.ContainsKey(item.Slice.Buffer.Handle));
                pendingBytes += item.Slice.Size;
            }
            Require(allocated == pool.CapacityBytes && blocks.Count == pool.BlockCount);
            Require(live.Count == pool.LiveCount && liveBytes == pool.LiveBytes);
            Require(waiting.Count == pool.PendingCount && pendingBytes == pool.PendingBytes);
        }
        foreach (var slice in live) pool.Retire(slice, 0);
        pool.Collect(ulong.MaxValue);
        pool.TrimExcess();
        Require(allocated == 0 && blocks.Count == 0 && pool.LiveBytes == 0 && pool.PendingBytes == 0);
    }

    private static void Disjoint(BufferSlice a, BufferSlice b) =>
        Require(a.Buffer.Handle != b.Buffer.Handle || a.Offset + a.Size <= b.Offset || b.Offset + b.Size <= a.Offset);

    private static void Limits()
    {
        ulong blocks = 0;
        using var pool = new BufferPool(ulong.MaxValue, BufferAlgorithms.FirstFit, _ => new TestBlock(++blocks));
        var a = pool.Allocate(1UL << 63);
        var b = pool.Allocate(ulong.MaxValue >> 1);
        Require(pool.LiveBytes == ulong.MaxValue && blocks == 1);
        bool rejected = false;
        try { pool.Allocate(1); }
        catch (OverflowException) { rejected = true; }
        Require(rejected && blocks == 1 && pool.LiveCount == 2 && pool.CapacityBytes == ulong.MaxValue);
        pool.Retire(a, 10);
        pool.Retire(b, 11);
        Require(pool.PendingBytes == ulong.MaxValue && pool.TrimIdle() == 0);
        pool.Collect(11);
        Require(pool.TrimIdle() == ulong.MaxValue && pool.CapacityBytes == 0);
    }

    private static void Require(bool condition, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!condition) throw new InvalidOperationException($"Buffer pool check failed on line {line}.");
    }
}
