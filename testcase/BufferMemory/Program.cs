using System.Globalization;
using System.Runtime.InteropServices;
using BufferRanges;
using VulkanMemory;

if (args is not ([] or ["--gpu"]))
{
    throw new ArgumentException("Expected no arguments or --gpu.");
}
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Console.WriteLine("# Buffer 分配算法实测\n");
#if DEBUG
Console.WriteLine("Debug 构建，仅供功能检查。性能对比请使用 Release。\n");
#else
Console.WriteLine("Release 构建，关闭分层编译。\n");
#endif
Console.WriteLine($"{RuntimeInformation.FrameworkDescription} · {RuntimeInformation.OSDescription} · {RuntimeInformation.ProcessArchitecture} · {Environment.ProcessorCount} 个逻辑处理器\n");
AllocationStrategy[] strategies = [BufferAlgorithms.Tlsf, BufferAlgorithms.FirstFit, BufferAlgorithms.Linear];
foreach (var strategy in strategies)
{
    CheckRanges(strategy);
}
CheckPool();
Console.WriteLine("三种算法的基础回归、运行中切换、延迟回收和失效句柄检查通过。\n");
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
    pool.Retire(a, 3);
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
