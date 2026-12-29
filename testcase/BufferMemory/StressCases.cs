using BufferRanges;

internal static class StressCases
{
    private const int Slots = 128;
    private const int Steps = 16_384;
    private const int Seeds = 4;
    private enum Lifetime { Stack, Fifo, Random, Holes }
    private readonly record struct Region(ulong Offset, ulong Size);
    private static readonly (int Min, int Max)[] Bands =
    [
        (1, 256), (257, 4096), (4097, 65_536), (65_537, 1 << 20),
        ((1 << 20) + 1, 16 << 20), ((16 << 20) + 1, 64 << 20), (0, 64 << 20),
    ];

    public static void Run(AllocationStrategy[] strategies)
    {
        var sizes = Enumerable.Range(1, 4096).ToList();
        for (int bit = 12; bit <= 26; bit++)
        {
            int n = 1 << bit;
            if (bit > 12) sizes.AddRange([n - 1, n]);
            if (bit < 26) sizes.AddRange([n + 1, n + n / 2]);
        }
        Console.WriteLine($"## 边界检查和压力测试\n");
        Console.WriteLine($"每种算法覆盖 {sizes.Count} 个固定尺寸 × 17 档对齐，以及跨 4 GB 偏移。另有 {Bands.Length} 个尺寸组 × 4 种释放顺序 × {Seeds} 个种子，每组轨迹 {Steps} 次申请。\n");
        Console.WriteLine("| 算法 | 释放顺序 | 申请 | 成功 | 释放 | 空间不足 | 成功率 |");
        Console.WriteLine("|---|---|---:|---:|---:|---:|---:|");
        foreach (var strategy in strategies)
        {
            Boundaries(strategy, sizes);
            foreach (var lifetime in Enum.GetValues<Lifetime>())
            {
                int success = 0, freed = 0;
                foreach (var (min, max) in Bands)
                {
                    for (int seed = 0; seed < Seeds; seed++)
                    {
                        var counts = Exercise(strategy, min, max, lifetime, seed);
                        success += counts.Success;
                        freed += counts.Freed;
                    }
                }
                int requests = Bands.Length * Seeds * Steps;
                Console.WriteLine($"| {strategy.Name} | {lifetime} | {requests} | {success} | {freed} | {requests - success} | {100.0 * success / requests:F2}% |");
            }
        }
        Console.WriteLine();
    }

    private static void Boundaries(AllocationStrategy strategy, List<int> sizes)
    {
        const ulong capacity = (64UL << 20) + 65_536;
        using var ranges = strategy.Create(capacity);
        foreach (int size in sizes)
        {
            for (ulong alignment = 1; alignment <= 65_536; alignment <<= 1)
            {
                // A buddy allocator can satisfy the first byte from the smaller root at the tail.
                if (!ranges.TryAllocate(1, 1, out var prefix) || prefix >= capacity ||
                    !ranges.TryAllocate((ulong)size, alignment, out var start) ||
                    start % alignment != 0 || start > capacity - (ulong)size ||
                    (prefix >= start && prefix < start + (ulong)size))
                {
                    throw new InvalidOperationException($"{strategy.Name} failed size {size}, alignment {alignment}.");
                }
                ranges.Free(prefix);
                ranges.Free(start);
            }
        }

        const ulong fourGb = 1UL << 32;
        using var wide = strategy.Create(fourGb + 131_072);
        if (!wide.TryAllocate(fourGb + 1, 1, out var first) || first != 0 ||
            wide.TryAllocate(fourGb + 131_073, 1, out _))
            throw new InvalidOperationException($"{strategy.Name} failed the oversized request check.");
        bool fits = wide.TryAllocate(65_536, 65_536, out var second);
        // The first request exceeds the largest buddy root and holds this entire non-power-of-two page.
        if (wide is BuddyAllocator ? fits : !fits || second != fourGb + 65_536)
            throw new InvalidOperationException($"{strategy.Name} mishandled the non-power-of-two tail.");
        if (fits) wide.Free(second);
        wide.Free(first);

        // All four algorithms must be able to address both aligned 64 KB ranges beyond the 4 GB boundary.
        if (!wide.TryAllocate(fourGb, 1, out first) || first != 0 ||
            !wide.TryAllocate(65_536, 65_536, out second) || second != fourGb ||
            !wide.TryAllocate(65_536, 65_536, out var third) || third != fourGb + 65_536 ||
            wide.TryAllocate(1, 1, out _))
        {
            throw new InvalidOperationException($"{strategy.Name} failed the 64-bit offset check.");
        }
        wide.Free(first);
        wide.Free(second);
        wide.Free(third);
    }

    private static (int Success, int Freed) Exercise(AllocationStrategy strategy, int min, int max, Lifetime lifetime, int seed)
    {
        var random = new Random(1234 + seed);
        int alignmentBits = Math.Min(16, System.Numerics.BitOperations.Log2((uint)max));
        ulong capacity = (ulong)Slots * ((ulong)max * 5 / 8 + (1UL << alignmentBits) / 8);
        if (min == 0) capacity = 256UL << 20;
        using var ranges = strategy.Create(capacity);
        var live = new Region[Slots];
        int success = 0, freed = 0;

        for (int step = 0; step < Steps; step++)
        {
            int wave = step / Slots % 8;
            int index = step % Slots;
            if (index == 0 && (lifetime == Lifetime.Stack || wave == 0))
            {
                Drain();
            }
            // Pick the next slot independently of allocation success so every strategy gets the same requests.
            if (wave != 0)
            {
                index = lifetime switch
                {
                    Lifetime.Random => random.Next(Slots),
                    Lifetime.Holes => index * 2 % Slots,
                    _ => index,
                };
            }
            Release(index);
            int exponent = random.Next(26);
            ulong size = (ulong)(min == 0 ? random.Next(1 << exponent, 2 << exponent) : random.Next(min, max + 1));
            ulong alignment = 1UL << random.Next(alignmentBits + 1);
            if (!ranges.TryAllocate(size, alignment, out var offset))
            {
                if (success == freed) throw Failure(step, "empty block rejected a request");
                continue;
            }
            if (offset % alignment != 0 || offset > capacity - size) throw Failure(step, "alignment or bounds");
            foreach (var other in live)
            {
                if (other.Size != 0 && offset < other.Offset + other.Size && other.Offset < offset + size)
                    throw Failure(step, "overlapping regions");
            }
            live[index] = new Region(offset, size);
            success++;
        }
        Drain();
        if (freed != success || !ranges.TryAllocate(capacity, 1, out var full) || full != 0 || ranges.TryAllocate(1, 1, out _))
            throw Failure(Steps, "incomplete reclamation or capacity overrun");
        ranges.Free(full);
        return (success, freed);

        void Release(int index)
        {
            if (live[index].Size == 0) return;
            ranges.Free(live[index].Offset);
            live[index] = default;
            freed++;
        }

        void Drain()
        {
            for (int i = 0; i < Slots; i++) Release(lifetime == Lifetime.Stack ? Slots - 1 - i : i);
        }

        Exception Failure(int step, string detail) =>
            new InvalidOperationException($"{strategy.Name}, {lifetime}, {min}..{max}, seed {seed}, step {step}: {detail}");
    }
}
