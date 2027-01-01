using System.Globalization;
using System.Runtime.InteropServices;
using BufferRanges;
using VulkanMemory;

if (args is not ([] or ["--gpu"] or ["--gpu-allocations"] or ["--gpu-sizing"] or ["--pool"] or ["--first-fit"]))
{
    throw new ArgumentException("Expected no arguments, --pool, --first-fit, --gpu-allocations, --gpu-sizing or --gpu.");
}
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Console.WriteLine("# Buffer 分配算法实测\n");
#if DEBUG
Console.WriteLine("Debug 构建，仅供功能检查。性能对比请使用 Release。\n");
#else
Console.WriteLine("Release 构建，关闭分层编译。\n");
#endif
Console.WriteLine($"{RuntimeInformation.FrameworkDescription} · {RuntimeInformation.OSDescription} · {RuntimeInformation.ProcessArchitecture} · {Environment.ProcessorCount} 个逻辑处理器\n");
AllocationStrategy[] strategies =
    [BufferAlgorithms.Tlsf, BufferAlgorithms.FirstFit, BufferAlgorithms.Linear, BufferAlgorithms.Buddy];
if (args is ["--gpu-allocations" or "--gpu-sizing"]) { GpuCopy.Run(strategies, args[0]); return; }
if (args is [] or ["--gpu"] or ["--first-fit"]) FirstFitCases.Run();
if (args is ["--first-fit"]) return;
foreach (var strategy in strategies)
{
    CheckRanges(strategy);
}
CheckBuddy();
CheckPool();
Console.WriteLine($"{strategies.Length} 种算法的基础回归、Buddy 分裂与合并、运行中切换、延迟回收和失效句柄检查通过。\n");
PoolCases.Run(strategies);
if (args is ["--pool"]) return;
StressCases.Run(strategies);
PerformanceCases.Run(strategies);
MemoryCases.Run(strategies);
if (args.Length != 0)
{
    GpuCopy.Run(strategies);
}

static void CheckRanges(AllocationStrategy strategy)
{
    const ulong capacity = 4096;
    using var ranges = strategy.Create(capacity);
    var random = new Random(1234);
    var live = new List<(ulong Start, ulong End)>();
    for (int i = 0; i < 5000; i++)
    {
        ulong size = (ulong)random.Next(1, 256);
        ulong alignment = 1UL << random.Next(9);
        if ((live.Count == 0 || random.Next(100) < 60) && ranges.TryAllocate(size, alignment, out var start))
        {
            Require(start % alignment == 0 && start <= capacity - size);
            Require(live.All(other => other.End <= start || other.Start >= start + size));
            live.Add((start, start + size));
        }
        else
        {
            Require(live.Count != 0);
            int index = random.Next(live.Count);
            ranges.Free(live[index].Start);
            live.RemoveAt(index);
        }
    }
    foreach (var range in live)
    {
        ranges.Free(range.Start);
    }
    Require(ranges.TryAllocate(capacity, 1, out var full) && full == 0);
    Require(!ranges.TryAllocate(1, 1, out _));
    ranges.Free(full);
    Reject<ArgumentException>(() => ranges.Free(full));
    Reject<ArgumentOutOfRangeException>(() => ranges.TryAllocate(0, 1, out _));
    Reject<ArgumentOutOfRangeException>(() => ranges.TryAllocate(1, 3, out _));

    Require(ranges.TryAllocate(8, 1, out var first));
    Require(ranges.TryAllocate(8, 1, out var middle));
    Require(ranges.TryAllocate(8, 1, out var last));
    ranges.Free(middle);
    Require(ranges.TryAllocate(8, 1, out var next));
    if (strategy == BufferAlgorithms.FirstFit) Require(next == middle);
    if (strategy == BufferAlgorithms.Linear) Require(next != middle);
    ranges.Free(last);
    ranges.Free(next);
    ranges.Free(first);
}

static void CheckBuddy()
{
    using var ranges = new BuddyAllocator(64);
    var offsets = new ulong[8];
    for (int i = 0; i < offsets.Length; i++)
    {
        Require(ranges.TryAllocate(5, 4, out offsets[i]) && offsets[i] == (ulong)i * 8);
    }
    Require(ranges.ReservedBytes == 64 && !ranges.TryAllocate(1, 1, out _));
    ranges.Free(offsets[1]);
    ranges.Free(offsets[2]);
    // Adjacent blocks at offsets 8 and 16 belong to different pairs.
    Require(!ranges.TryAllocate(16, 1, out _));
    ranges.Free(offsets[0]);
    Require(ranges.TryAllocate(9, 1, out var merged) && merged == 0);
    Reject<ArgumentException>(() => ranges.Free(offsets[1]));
    ranges.Free(merged);
    foreach (int i in new[] { 6, 4, 7, 5, 3 }) ranges.Free(offsets[i]);
    Require(ranges.ReservedBytes == 0);
    Require(ranges.TryAllocate(1, 32, out var aligned) && ranges.ReservedBytes == 32);
    ranges.Free(aligned);
    Require(ranges.TryAllocate(63, 1, out var all) && all == 0 && ranges.ReservedBytes == 64);
    ranges.Free(all);

    using var uneven = new BuddyAllocator(13);
    Require(uneven.TryAllocate(8, 1, out var head) && head == 0);
    Require(uneven.TryAllocate(4, 1, out var tail) && tail == 8);
    Require(uneven.TryAllocate(1, 1, out var last) && last == 12);
    uneven.Free(tail);
    uneven.Free(head);
    Require(!uneven.TryAllocate(9, 1, out _));
    uneven.Free(last);
    Require(uneven.TryAllocate(13, 1, out var exact) && exact == 0 && uneven.ReservedBytes == 13);
    uneven.Free(exact);
    Require(uneven.TryAllocate(1, 128, out var largeAlignment) && largeAlignment == 0);
    uneven.Free(largeAlignment);

    using var wide = new BuddyAllocator(ulong.MaxValue);
    Require(wide.TryAllocate(1UL << 63, 1, out var high) && high == 0);
    Require(wide.TryAllocate(1, 1, out var end) && end == ulong.MaxValue - 1);
    wide.Free(high);
    wide.Free(end);
    Require(wide.TryAllocate(ulong.MaxValue, 1, out var whole) && whole == 0);
    wide.Free(whole);
    wide.Dispose();
    Reject<ObjectDisposedException>(() => wide.TryAllocate(1, 1, out _));
}

static void CheckPool()
{
    var custom = new AllocationStrategy("custom", size => new FirstFitAllocator(size));
    ulong handle = 0;
    using var pool = new BufferPool(64, custom, _ => new TestBlock(++handle));
    using var other = new BufferPool(64, custom, _ => new TestBlock(++handle));
    var a = pool.Allocate(17);
    var b = pool.Allocate(32);
    Require(a.Buffer.Handle == b.Buffer.Handle && b.Offset == 32);
    Reject<ArgumentException>(() => other.Retire(a, 0));
    Reject<ArgumentOutOfRangeException>(() => pool.Write(a, new byte[18]));
    pool.Write(a, a.Size, []);
    Reject<ArgumentOutOfRangeException>(() => pool.Write(a, ulong.MaxValue, []));
    Reject<ArgumentOutOfRangeException>(() => pool.Write(a, 16, new byte[2]));
    Reject<ArgumentException>(() => other.Write(a, 1, []));
    pool.Retire(a, 3);
    Reject<ArgumentException>(() => pool.Write(a, 1, []));
    pool.Retire(b, 1);
    pool.Collect(1);
    Require(pool.PendingCount == 1);
    var c = pool.Allocate(32);
    Require(c.Buffer.Handle == b.Buffer.Handle && c.Offset == b.Offset);
    Reject<ArgumentException>(() => pool.Retire(b, 1));
    Reject<InvalidOperationException>(() => pool.Dispose());
    pool.SwitchStrategy(BufferAlgorithms.Linear);
    var d = pool.Allocate(64);
    Require(d.Buffer.Handle != c.Buffer.Handle && pool.BlockCount == 2);
    pool.Retire(c, 2);
    pool.Collect(2);
    Require(pool.BlockCount == 2 && pool.PendingCount == 1);
    pool.Collect(3);
    Require(pool.BlockCount == 1 && pool.PendingCount == 0);
    Reject<ArgumentOutOfRangeException>(() => pool.Collect(1));
    pool.Retire(d, 0);
    pool.SwitchStrategy(custom);
    Require(pool.BlockCount == 0);
    pool.Retire(pool.Allocate(65), 0);
    Require(pool.BlockCount == 0 && pool.LiveCount == 0);
    pool.SwitchStrategy(BufferAlgorithms.Buddy);
    var previous = pool.Allocate(65);
    pool.Retire(previous, 4);
    pool.SwitchStrategy(BufferAlgorithms.Tlsf);
    Require(pool.PendingCount == 1 && pool.BlockCount == 1);
    pool.Collect(4);
    Require(pool.BlockCount == 0);
}

static void Require(bool condition, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
{
    if (!condition) throw new InvalidOperationException($"Failed check on line {line}.");
}

static void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}

sealed class TestBlock(ulong handle) : IBufferBlock
{
    public Silk.NET.Vulkan.Buffer Buffer { get; } = new(handle);
    public ulong MinimumAlignment => 16;
    public void Write(ulong offset, ReadOnlySpan<byte> data) => throw new NotSupportedException();
    public void Read(ulong offset, Span<byte> destination) => throw new NotSupportedException();
    public void Dispose() { }
}
