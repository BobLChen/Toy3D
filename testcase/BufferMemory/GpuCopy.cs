using System.Runtime.InteropServices;
using BufferRanges;
using Silk.NET.Vulkan;
using VulkanMemory;

internal static unsafe class GpuCopy
{
    public static void Run(AllocationStrategy[] strategies, string? mode = null)
    {
        Console.WriteLine("## 实际 Vulkan Buffer 测试\n");
        using var vk = Vk.GetApi();
        var app = new ApplicationInfo { SType = StructureType.ApplicationInfo, ApiVersion = Vk.MakeVersion(1, 4, 0) };
        var create = new InstanceCreateInfo { SType = StructureType.InstanceCreateInfo, PApplicationInfo = &app };
        Check(vk.CreateInstance(&create, null, out var instance));
        try
        {
            var (gpu, family) = FindDevice(vk, instance, app.ApiVersion);
            float priority = 1;
            var queueInfo = new DeviceQueueCreateInfo
            {
                SType = StructureType.DeviceQueueCreateInfo, QueueFamilyIndex = family,
                QueueCount = 1, PQueuePriorities = &priority,
            };
            var deviceInfo = new DeviceCreateInfo
            {
                SType = StructureType.DeviceCreateInfo, QueueCreateInfoCount = 1, PQueueCreateInfos = &queueInfo,
            };
            Check(vk.CreateDevice(gpu, &deviceInfo, null, out var device));
            try
            {
                if (mode == "--gpu-sizing")
                {
                    foreach (uint size in new uint[] { 0, 128, 64, 32, 16 })
                    {
                        using var allocator = new VmaDevice(vk, instance, gpu, device, app.ApiVersion, false, false, size);
                        GpuAllocationCases.Sizing(allocator, size);
                    }
                    return;
                }
                using (var images = new VmaDevice(vk, instance, gpu, device, app.ApiVersion))
                    GpuAllocationCases.Run(images);
                if (mode == "--gpu-allocations") return;
                Console.WriteLine("\n每轮填满 512 个槽位，隔项释放和回填 3 次，再全部释放。容量单位为 MB，分别取各次填充后的峰值。\n");
                Console.WriteLine("| 算法 | 分配 | 释放 | 有效数据峰值 | VMA 分配峰值 | VkDeviceMemory 峰值 | 池清空后 VMA 分配 |");
                Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|");
                foreach (var strategy in strategies)
                {
                    using var memory = new VmaDevice(vk, instance, gpu, device, app.ApiVersion);
                    GpuPoolCases.Run(memory, strategy);
                    if (memory.GetMemoryUsage().AllocationBytes != 0)
                        throw new InvalidOperationException("VMA allocations survived pool disposal.");
                }
                using var transfers = new VmaDevice(vk, instance, gpu, device, app.ApiVersion);
                Copy(vk, device, family, transfers, strategies);
            }
            finally
            {
                vk.DestroyDevice(device, null);
            }
        }
        finally
        {
            vk.DestroyInstance(instance, null);
        }
    }

    private static (PhysicalDevice, uint) FindDevice(Vk vk, Instance instance, uint version)
    {
        uint count = 0;
        Check(vk.EnumeratePhysicalDevices(instance, &count, null));
        var devices = new PhysicalDevice[count];
        fixed (PhysicalDevice* list = devices)
        {
            Check(vk.EnumeratePhysicalDevices(instance, &count, list));
        }
        for (int i = 0; i < count; i++)
        {
            var gpu = devices[i];
            vk.GetPhysicalDeviceProperties(gpu, out var properties);
            if (properties.ApiVersion < version) continue;

            uint length = 0;
            vk.GetPhysicalDeviceQueueFamilyProperties(gpu, &length, null);
            var families = new QueueFamilyProperties[length];
            fixed (QueueFamilyProperties* list = families)
            {
                vk.GetPhysicalDeviceQueueFamilyProperties(gpu, &length, list);
            }
            for (uint family = 0; family < length; family++)
            {
                if ((families[family].QueueFlags & QueueFlags.GraphicsBit) == 0) continue;
                Console.WriteLine(Marshal.PtrToStringUTF8((nint)properties.DeviceName));
                return (gpu, family);
            }
        }
        throw new InvalidOperationException("A Vulkan 1.4 device with a graphics queue is required.");
    }

    private static void Copy(Vk vk, Device device, uint family, VmaDevice memory, AllocationStrategy[] strategies)
    {
        using var upload = memory.CreatePool(2UL << 20, BufferUsageFlags.TransferSrcBit, BufferAccess.Upload, strategies[0]);
        using var readback = memory.CreatePool(2UL << 20, BufferUsageFlags.TransferDstBit, BufferAccess.Readback, strategies[0]);
        var transfers = new List<(BufferSlice Source, BufferSlice Target, byte[] Expected)>();
        var poolInfo = new CommandPoolCreateInfo { SType = StructureType.CommandPoolCreateInfo, QueueFamilyIndex = family };
        Check(vk.CreateCommandPool(device, &poolInfo, null, out var pool));
        Fence fence = default;
        bool submitted = false;
        try
        {
            vk.GetDeviceQueue(device, family, 0, out var queue);
            var commandInfo = new CommandBufferAllocateInfo
            {
                SType = StructureType.CommandBufferAllocateInfo, CommandPool = pool, CommandBufferCount = 1,
            };
            CommandBuffer command;
            Check(vk.AllocateCommandBuffers(device, &commandInfo, &command));
            var begin = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo };
            Check(vk.BeginCommandBuffer(command, &begin));
            var random = new Random(42);
            int[] sizes = [4, 12, 16, 24, 64, 192, 252, 256, 260, 768, 4092, 4096, 4100, 16_384, 65_536, 262_144];
            foreach (var strategy in strategies)
            {
                upload.SwitchStrategy(strategy);
                readback.SwitchStrategy(strategy);
                for (int i = 0; i < 256; i++)
                {
                    int size = sizes[i % sizes.Length];
                    var source = upload.Allocate((ulong)size, 16);
                    var target = readback.Allocate((ulong)size, 256);
                    var data = new byte[size];
                    transfers.Add((source, target, data));
                    random.NextBytes(data);
                    upload.Write(source, data);
                    // Exercise unaligned partial writes without touching either guard region.
                    int offset = size / 4, length = Math.Max(1, size / 2);
                    var middle = data.AsSpan(offset, length);
                    random.NextBytes(middle);
                    upload.Write(source, (ulong)offset, middle);
                    var region = new BufferCopy { SrcOffset = source.Offset, DstOffset = target.Offset, Size = source.Size };
                    vk.CmdCopyBuffer(command, source.Buffer, target.Buffer, 1, &region);
                }
            }
            var barrier = new MemoryBarrier
            {
                SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.TransferWriteBit,
                DstAccessMask = AccessFlags.HostReadBit,
            };
            vk.CmdPipelineBarrier(command, PipelineStageFlags.TransferBit, PipelineStageFlags.HostBit,
                0, 1, &barrier, 0, null, 0, null);
            Check(vk.EndCommandBuffer(command));
            var fenceInfo = new FenceCreateInfo { SType = StructureType.FenceCreateInfo };
            Check(vk.CreateFence(device, &fenceInfo, null, &fence));
            var submit = new SubmitInfo { SType = StructureType.SubmitInfo, CommandBufferCount = 1, PCommandBuffers = &command };
            Check(vk.QueueSubmit(queue, 1, &submit, fence));
            submitted = true;
            foreach (var transfer in transfers) upload.Retire(transfer.Source, 1);
            upload.SwitchStrategy(strategies[0]);
            upload.Collect(0);
            if (upload.PendingCount != transfers.Count || upload.BlockCount < strategies.Length)
                throw new InvalidOperationException("Released a buffer before its fence completed.");

            Check(vk.WaitForFences(device, 1, &fence, true, ulong.MaxValue));
            upload.Collect(1);
            if (upload.PendingCount != 0 || upload.BlockCount != 1)
                throw new InvalidOperationException("Inactive blocks survived collection.");
            var scratch = new byte[sizes.Max()];
            foreach (var transfer in transfers)
            {
                var bytes = scratch.AsSpan(0, transfer.Expected.Length);
                readback.Read(transfer.Target, bytes);
                if (!bytes.SequenceEqual(transfer.Expected))
                    throw new InvalidOperationException("Incorrect GPU readback.");
            }
            Console.WriteLine($"\n{strategies.Length} 种算法共复制 {transfers.Count} 个区间，覆盖 {sizes.Length} 档尺寸。切换算法、Fence 延迟回收和逐字节比对通过。");
        }
        finally
        {
            if (submitted) vk.DeviceWaitIdle(device);
            foreach (var transfer in transfers)
            {
                if (!submitted) upload.Retire(transfer.Source, 0);
                readback.Retire(transfer.Target, submitted ? 1UL : 0UL);
            }
            upload.Collect(1);
            readback.Collect(1);
            vk.DestroyFence(device, fence, null);
            vk.DestroyCommandPool(device, pool, null);
        }
    }

    private static void Check(Result result, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(result))] string? call = null)
    {
        if (result != Result.Success) throw new InvalidOperationException($"{call} returned {result}.");
    }
}
