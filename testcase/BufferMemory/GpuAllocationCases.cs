using Silk.NET.Vulkan;
using VulkanMemory;

internal static class GpuAllocationCases
{
    public static void Run(VmaDevice memory)
    {
        Expect<ArgumentOutOfRangeException>(() =>
            memory.CreatePool(0, BufferUsageFlags.TransferDstBit, BufferAccess.Device, BufferAlgorithms.Tlsf));
        using var pool = memory.CreatePool(4096, BufferUsageFlags.TransferDstBit, BufferAccess.Device, BufferAlgorithms.Tlsf);
        Expect<InvalidOperationException>(memory.Dispose);
        var slice = pool.Allocate(1024);
        Check(memory.GetMemoryUsage() is { AllocationCount: 1, BlockCount: > 0, AllocationBytes: >= 4096 });
        pool.Retire(slice, 1);
        Expect<InvalidOperationException>(pool.Dispose);
        Expect<InvalidOperationException>(memory.Dispose);
        pool.Collect(1);
        pool.TrimIdle();
        Expect<InvalidOperationException>(memory.Dispose);
        pool.Dispose();
        pool.Dispose();
        Check(memory.GetMemoryUsage() is { AllocationCount: 0, AllocationBytes: 0 });
        Images(memory);
        Parallel.For(0, 256, i =>
        {
            using var worker = memory.CreatePool(16 * 1024, BufferUsageFlags.TransferDstBit, BufferAccess.Device, BufferAlgorithms.Tlsf);
            var item = worker.Allocate((ulong)i + 1);
            using var image = memory.CreateImage(Info(16));
            Expect<InvalidOperationException>(memory.Dispose);
            _ = memory.GetMemoryUsage();
            worker.Retire(item, 1);
            worker.Collect(1);
        });
        Check(memory.GetMemoryUsage() is { AllocationCount: 0, AllocationBytes: 0 });
        memory.Dispose();
        memory.Dispose();
        Expect<ObjectDisposedException>(() => memory.GetMemoryUsage());
        Expect<ObjectDisposedException>(() => memory.CreateImage(Info(1)));
        Expect<ObjectDisposedException>(() =>
            memory.CreatePool(4096, BufferUsageFlags.TransferDstBit, BufferAccess.Device, BufferAlgorithms.Tlsf));
        Console.WriteLine("[VMA] Empty and trimmed pools, deferred releases, 256 parallel image and pool lifetimes passed");
    }

    private static ImageCreateInfo Info(uint size) => new()
    {
        SType = StructureType.ImageCreateInfo,
        ImageType = ImageType.Type2D, Format = Format.R8G8B8A8Unorm, Extent = new(size, size, 1),
        MipLevels = 1, ArrayLayers = 1, Samples = SampleCountFlags.Count1Bit, Tiling = ImageTiling.Optimal,
        Usage = ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit,
        SharingMode = SharingMode.Exclusive,
    };

    internal static void Sizing(VmaDevice memory, uint preferredMB)
    {
        string label = preferredMB == 0 ? "auto" : preferredMB + "MB";
        var images = new List<VmaDevice.ImageBlock>(1024);
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            for (int i = 0; i < 1024; i++) images.Add(memory.CreateImage(Info(1u << (i % 9))));
            Report("sprites", 1024);
            Reset();

            const ulong mb = 1024 * 1024;
            using var device = memory.CreatePool(4 * mb, BufferUsageFlags.StorageBufferBit, BufferAccess.Device, BufferAlgorithms.Tlsf);
            using var upload = memory.CreatePool(mb, BufferUsageFlags.TransferSrcBit, BufferAccess.Upload, BufferAlgorithms.Tlsf);
            using var readback = memory.CreatePool(mb, BufferUsageFlags.TransferDstBit, BufferAccess.Readback, BufferAlgorithms.Tlsf);
            try
            {
                for (int i = 0; i < 4; i++) device.Retire(device.Allocate(4 * mb), 1);
                for (int i = 0; i < 3; i++) upload.Retire(upload.Allocate(mb), 1);
                readback.Retire(readback.Allocate(1280 * 720 * 4), 1);
                Report("buffers", 8);
                foreach (uint width in new uint[] { 1280, 2560, 1280 })
                {
                    uint height = width * 9 / 16;
                    for (int i = 0; i < 10; i++)
                    {
                        var info = Info(width);
                        uint scale = i >= 7 ? 2u : 1u;
                        info.Extent = new(width / scale, height / scale, 1);
                        if (i >= 3) info.Format = Format.R16G16B16A16Sfloat;
                        info.Usage |= ImageUsageFlags.ColorAttachmentBit;
                        images.Add(memory.CreateImage(info));
                    }
                    Report($"{width}x{height}", 18);
                    Reset();
                }
            }
            finally
            {
                device.Collect(1);
                upload.Collect(1);
                readback.Collect(1);
            }
            device.TrimIdle();
            upload.TrimIdle();
            readback.TrimIdle();
            Report("released", 0);
        }
        finally { Reset(); }

        void Reset()
        {
            foreach (var image in images) image.Dispose();
            images.Clear();
        }

        void Report(string stage, uint expected)
        {
            var state = memory.GetMemoryUsage();
            Check(state.AllocationCount == expected && state.BlockBytes >= state.AllocationBytes &&
                (state.AllocationBytes == 0) == (expected == 0));
            Console.WriteLine($"[VMA] {label} {stage} {state.AllocationCount} allocations, {state.AllocationBytes} B " +
                $"in {state.BlockCount} blocks, {state.BlockBytes} B reserved");
        }
        Console.WriteLine($"[VMA] {label} {System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2} ms");
    }

    private static void Images(VmaDevice memory)
    {
        const int count = 1024;
        var slots = new VmaDevice.ImageBlock?[count];
        ReadOnlySpan<uint> widths = [1, 4, 8, 16, 32, 64, 128, 256];
        ulong bytes = 0;
        try
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            for (int i = 0; i < count; i++)
            {
                var image = slots[i] = memory.CreateImage(Info(widths[i % widths.Length]));
                bytes += image.Bytes;
            }
            var usage = memory.GetMemoryUsage();
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long managed = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Console.WriteLine($"[VMA] {usage.AllocationCount} images, {usage.AllocationBytes} B across {usage.BlockCount} blocks, " +
                $"{usage.BlockBytes} B reserved, {ms:F2} ms, {managed} B managed");
            Check(usage.AllocationCount == count && usage.AllocationBytes == bytes &&
                usage.BlockCount > 0 && usage.BlockBytes >= bytes);
            Expect<InvalidOperationException>(memory.Dispose);
            for (int i = 0; i < count; i += 2)
            {
                var image = slots[i]!;
                bytes -= image.Bytes;
                image.Dispose();
                image.Dispose();
                slots[i] = null;
            }
            usage = memory.GetMemoryUsage();
            Check(usage.AllocationCount == count / 2 && usage.AllocationBytes == bytes);
            for (int i = 0; i < 16; i++) _ = memory.GetMemoryUsage();
            allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1024; i++) Check(memory.GetMemoryUsage() == usage);
            Check(GC.GetAllocatedBytesForCurrentThread() == allocated);
            Expect<InvalidOperationException>(memory.Dispose);
        }
        finally { foreach (var image in slots) image?.Dispose(); }
        var empty = memory.GetMemoryUsage();
        Check(empty is { AllocationCount: 0, AllocationBytes: 0 });
        Console.WriteLine($"[VMA] Released all images, {empty.BlockCount} blocks retained, {empty.BlockBytes} B");
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new InvalidOperationException("VMA usage mismatch.");
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}
