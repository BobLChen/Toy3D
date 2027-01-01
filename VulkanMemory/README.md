# Vulkan Buffer 子分配

主项目把顶点写入真实的 `VkBuffer`。AMD Vulkan Memory Allocator（VMA）负责创建 Buffer、分配和绑定设备内存。每个 [BufferPool](BufferPool.cs) 按自己的策略分配 Buffer 内的字节区间。每次分配返回一个 `BufferSlice`，包含 `Buffer`、`Offset` 和 `Size`。绘制和复制命令都需要使用对应的偏移量。

| 策略 | 实现 | 适用场景 |
| --- | --- | --- |
| `BufferAlgorithms.Tlsf` | VMA 默认的 TLSF 虚拟块 | 大小、寿命不同的通用分配，主项目默认值 |
| `BufferAlgorithms.FirstFit` | 纯 C#，按地址找首个能容纳请求的空闲区间，释放时合并相邻区间 | 需要按地址优先复用空洞，便于观察分配过程 |
| `BufferAlgorithms.Linear` | VMA 线性虚拟块 | 按批次释放、栈式或先进先出的临时数据。中间的空洞可能要等到后续回收才能复用 |
| `BufferAlgorithms.Buddy` | [纯 C# 二进制伙伴分配器](../Memory/BuddyAllocator.cs)，按大小分级查找、拆分和合并 | 频繁分配、释放，尺寸接近 2 的幂，允许部分空间用于取整 |

Buddy 按申请长度和对齐值中的较大者向上取整到 2 的幂。释放时用偏移与块大小做异或找出伙伴，仅在两块同级且都空闲时合并。容量可为任意正整数，分配器会把它拆成若干对齐的根块。如果申请或对齐超过最大根块，只有整页空闲且长度足够时才能从偏移 0 独占该页。`BufferSlice.Size` 始终保留请求长度，`BuddyAllocator.ReservedBytes` 包含取整开销。

`SwitchStrategy` 对新申请生效。旧区间保留原来的句柄和偏移，仍由原算法回收。切换期间多个算法的块可以共存，峰值内存可能增加。非当前策略的块清空后立即销毁。当前策略最多缓存一个标准大小的空块，超大请求单独建块，用完即释放。切换范围是 Buffer 内的子分配，底层 `VkDeviceMemory` 仍由 VMA 管理。

池按创建顺序尝试标准块，使用最大剩余容量索引排除肯定放不下的块。索引以请求字节数估算上限，碎片、对齐和算法取整仍由各块的分配器判断。多个候选块都碎片化时仍可能逐块尝试。

- `CapacityBytes` 统计池持有的 Buffer 总容量，包含空块。`LiveBytes` 和 `PendingBytes` 分别统计在用和等待 GPU 完成的请求长度，均不含填充。三者之差不能直接视作可分配的连续空间。
- `TrimIdle()` 立即释放缓存的空块。`TrimExcess()` 还会压缩池的托管索引和队列，适合加载高峰结束后使用。两者均返回本次释放的 Buffer 容量，不等待 GPU，也不会移动任何在用或待回收的区间。VMA 仍可能保留底层设备内存块。

[VmaDevice.GetMemoryUsage()](VmaDevice.cs) 按需汇总此分配器的所有堆。`AllocationCount`、`AllocationBytes` 统计 VMA 管理的图像和 Buffer 分配，一块 Buffer 内的多个区间仍只算一次。`BlockCount`、`BlockBytes` 则统计持有的 `VkDeviceMemory` 块及容量，包括保留的空块。两组数字有重叠，不能相加。可用 [SceneRenderer.GetAllocatorUsage()](../Runtime/SceneRenderer.cs) 查看同一 Vulkan 上下文中所有视图共享的总量。交换链、外部共享图像及其他分配器另计。

不同池和图像可以独立创建和释放。同一 BufferPool 仍由单线程管理。所有图像和池都成功释放后才能销毁所属分配器，尚未分配过的空池和已执行 `TrimIdle()` 的池也要释放。

### 使用

在创建逻辑设备之后构造 [VmaDevice](VmaDevice.cs)，传入实际使用的 Vulkan API 版本。只有在设备启用了相应能力时，才把 `bufferDeviceAddress` 或 `memoryBudget` 设为 `true`。Runtime 的 [VulkanContext](../Runtime/Vulkan/VulkanContext.cs) 对大堆使用 64 MB 的首选显存块大小。该值是给 VMA 的分配偏好，实际块大小会随资源和堆变化。单独使用 `VmaDevice` 时，保留原构造方式或将 `preferredBlockMB` 设为 0 都会采用 VMA 默认值。详情见[分配量和预留容量对比](../testcase/BufferMemory/RESULTS.md#vma-显存块大小)。

```csharp
using var pool = memory.CreatePool(64 * 1024, BufferUsageFlags.VertexBufferBit,
    BufferAccess.Upload, BufferAlgorithms.Tlsf);

var vertices = pool.Allocate((ulong)data.Length, alignment: 4);
pool.Write(vertices, data);
pool.SwitchStrategy(BufferAlgorithms.FirstFit);
// 录制命令时绑定 vertices.Buffer 和 vertices.Offset，提交成功后记录提交序号。
pool.Retire(vertices, lastSubmission);
// 等待对应的 Fence 或时间线信号量，确认 GPU 已完成最后一次使用。
pool.Collect(completedSubmission);
```

- `BufferAccess.Device` 优先使用设备本地内存，通过 GPU 命令传输数据。`Upload` 支持主机 `Write`，`Readback` 支持主机 `Read`。调用方负责主机与 GPU 之间的访问同步。
- 长度和偏移按字节计算，对齐值须为 2 的幂。池会考虑 Uniform、Storage 偏移和非一致性映射的缓存粒度。其他用途的额外对齐由调用方指定。
- 在同一线程操作设备分配器和池。每个池使用一条单调递增的完成时间线，提交序号从 1 开始。多个队列共享时，先合并完成信号，确保该序号及以前的所有使用都已结束。
- `Retire` 后所有副本均失效。只有从未提交的区间才能传 0。每次确认完成进度后调用 `Collect`，不能用刚提交的序号代替完成序号。
- 退出时确认 GPU 完成，归还所有区间并回收，再依次释放池、`VmaDevice` 和 Vulkan 逻辑设备。完整用例见 [TriangleRenderer](../Runtime/TriangleRenderer.cs) 和 [GPU 复制测试](../testcase/BufferMemory/GpuCopy.cs)。

### 增加算法或替换后端

[BufferRanges](../Memory/BufferRanges.csproj) 只依赖 .NET。实现 [IRangeAllocator](../Memory/IRangeAllocator.cs) 的 `TryAllocate`、`Free` 和 `Dispose`，为每个块创建独立状态。成功的区间必须对齐、在块内且互不重叠，空间不足时返回 `false`。例如，可直接把 [FirstFitAllocator](../Memory/FirstFitAllocator.cs) 接到自定义策略中。

```csharp
var strategy = new AllocationStrategy("custom", capacity => new FirstFitAllocator(capacity));
pool.SwitchStrategy(strategy);
```

要替换物理 Buffer 的分配方式，可实现 [IBufferBlock](IBufferBlock.cs)，把创建函数传给 `new BufferPool(blockSize, strategy, createBlock)`。渲染代码继续使用同一套区间接口。

### 验证

在仓库根目录运行。默认覆盖四种算法的边界、随机分配、切换和延迟释放，输出各算法的耗时和元数据开销，无需 GPU。`--gpu` 增加 Vulkan 1.4 图像和 Buffer 压力测试与 Fence 同步读回。`--gpu-allocations` 单独验证并发池与图像生命周期、分配器计数及回收。`--pool` 单独运行基础回归和使用模拟 Buffer 的多页测试，包括不同尺寸的分配、分批回收、分页顺序和索引压缩。`--first-fit` 核对每次分配是否返回了最低可用地址，并测量固定和混合对齐下的性能。详见[测试方法](../testcase/README.md)和[实测报告](../testcase/BufferMemory/RESULTS.md)。

```powershell
dotnet run --project testcase/BufferMemory/BufferMemory.csproj -c Release
dotnet run --project testcase/BufferMemory/BufferMemory.csproj -c Release -- --gpu
dotnet run --project testcase/BufferMemory/BufferMemory.csproj -c Release -- --gpu-sizing
dotnet run --project testcase/BufferMemory/BufferMemory.csproj -c Release -- --pool
dotnet run --project testcase/BufferMemory/BufferMemory.csproj -c Release -- --first-fit
```

本项目通过第三方绑定 [piko.VulkanMemoryAllocator.Silk.NET 0.0.6](https://www.nuget.org/packages/piko.VulkanMemoryAllocator.Silk.NET/0.0.6) 调用 AMD VMA。包内包含 `win-x64`、`linux-x64` 和 `osx-arm64` 原生库。TLSF 和 Linear 使用 [VMA Virtual Allocator](https://gpuopen-librariesandsdks.github.io/VulkanMemoryAllocator/html/virtual_allocator.html) 管理偏移量。
