using System.Diagnostics;
using BufferRanges;

internal static class FirstFitCases
{
    public static void Run()
    {
        const int steps = 65536;
        foreach (int capacity in new[] { 31, 256, 1023, 4096 }) Compare(capacity, steps);
        using (var allocator = new FirstFitAllocator(ulong.MaxValue))
        {
            Require(allocator.TryAllocate((1UL << 63) + 1, 1, out var first) && first == 0);
            Require(!allocator.TryAllocate(1, 1UL << 63, out _));
            Require(allocator.TryAllocate(1, 2, out var next) && next == (1UL << 63) + 2);
            Require(allocator.TryAllocate(1, 1, out var hole) && hole == (1UL << 63) + 1);
            allocator.Free(next);
            allocator.Free(first);
            allocator.Free(hole);
            Require(allocator.TryAllocate(ulong.MaxValue, 1, out var whole) && whole == 0);
            allocator.Free(whole);
        }
        // An exact fill followed by two separated frees promotes the old tail
        // to the prefix. It must be examined even for the strictest prior alignment.
        using (var filled = new FirstFitAllocator(64))
        {
            Require(filled.TryAllocate(13, 16, out var left) && left == 0);
            Require(filled.TryAllocate(16, 16, out var middle) && middle == 16);
            Require(filled.TryAllocate(32, 16, out var right) && right == 32);
            filled.Free(left);
            filled.Free(right);
            Require(filled.TryAllocate(16, 16, out var picked) && picked == 0);
            filled.Free(middle);
            filled.Free(picked);
            Require(filled.TryAllocate(64, 1, out var full) && full == 0);
            filled.Free(full);
        }
        Measure(128, false);
        Measure(16384, false);
        Measure(16384, true);
        Console.WriteLine($"PASS · first-fit lowest address, {4 * steps} mixed operations and 64-bit bounds");
    }

    // A byte map provides an independent oracle for both fit and the exact offset.
    private static void Compare(int capacity, int steps)
    {
        var random = new Random(7361 + capacity);
        using var ranges = new FirstFitAllocator((ulong)capacity);
        var taken = new bool[capacity];
        var live = new List<(int Start, int Size)>();
        for (int step = 0; step < steps; step++)
        {
            if (live.Count != 0 && random.Next(100) < 43)
            {
                int index = random.Next(live.Count);
                var (start, length) = live[index];
                ranges.Free((ulong)start);
                Array.Clear(taken, start, length);
                live.RemoveAt(index);
                continue;
            }
            int size = step % 37 == 0 ? 1 : random.Next(1, Math.Min(257, capacity / 4));
            int alignment = step % 113 < 32 ? 16 : 1 << random.Next(13);
            int expected = -1;
            for (int i = 0; i <= capacity - size; i += alignment)
            {
                if (taken.AsSpan(i, size).Contains(true)) continue;
                expected = i;
                break;
            }
            bool success = ranges.TryAllocate((ulong)size, (ulong)alignment, out ulong offset);
            Require(success == (expected >= 0) && offset == (ulong)Math.Max(0, expected));
            if (!success) continue;
            Array.Fill(taken, true, expected, size);
            live.Add((expected, size));
        }
        foreach (var item in live) ranges.Free((ulong)item.Start);
        Require(ranges.TryAllocate((ulong)capacity, 1, out var full) && full == 0);
        ranges.Free(full);
    }

    private static void Measure(int count, bool mixed)
    {
        using var ranges = new FirstFitAllocator((ulong)count * 4096);
        var random = new Random(123);
        var requests = new (ulong Size, ulong Alignment)[count];
        var offsets = new ulong[count];
        for (int i = 0; i < count; i++)
            requests[i] = ((ulong)random.Next(1, 2049), mixed ? 1UL << random.Next(11) : 256UL);
        Repeat();
        long before = GC.GetAllocatedBytesForCurrentThread();
        var (allocate, release) = Repeat();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        if (count > 128)
            Console.WriteLine($"[FirstFit] {count}, mixed={mixed}, allocate {allocate:F3} ms, free {release:F3} ms, {bytes} B");

        (double, double) Repeat()
        {
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < count; i++)
                Require(ranges.TryAllocate(requests[i].Size, requests[i].Alignment, out offsets[i]));
            long middle = Stopwatch.GetTimestamp();
            for (int i = count - 1; i >= 0; i--) ranges.Free(offsets[i]);
            long end = Stopwatch.GetTimestamp();
            return (Stopwatch.GetElapsedTime(start, middle).TotalMilliseconds,
                Stopwatch.GetElapsedTime(middle, end).TotalMilliseconds);
        }
    }

    private static void Require(bool condition, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!condition) throw new InvalidOperationException($"First-fit check failed on line {line}.");
    }
}
