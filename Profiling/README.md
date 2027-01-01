# RuntimeProfiling

`RuntimeProfiling` 是面向 .NET 8 及以上版本的独立类库，只使用 .NET 标准库。一个入口负责创建和释放采集会话，其他模块通过参数接收 `Profiler`。只统计函数耗时和当前线程的托管分配时，无需窗口、图形驱动、管理员权限或外部录制器。

## 接入

将 `RuntimeProfiling.csproj` 添加为项目引用，或在类库目录运行 `dotnet pack -c Release`，从本地包源引用生成的 NuGet 包。调用方无需启用 unsafe。

```csharp
using RuntimeProfiling;

using var session = new ProfileSession(sample =>
    Console.WriteLine($"{sample.Name}  {sample.Elapsed.TotalMilliseconds:F3} ms  {sample.ThreadAllocatedBytes} B"));

int[] values = [3, 1, 2];
Sort(values, session.Profiler);

static void Sort(int[] values, Profiler profiler = default)
{
    using var stage = profiler.Begin(nameof(Sort));
    Array.Sort(values);
}
```

- 传入 `default(Profiler)` 可以关闭埋点。无本地回调且没有预先订阅的事件记录器时，`Begin` 同样不计时、不分配作用域对象。
- 每个进程同时使用一个 `ProfileSession`，可把同一份 `Profiler` 传给多个组件和线程。先结束全部作用域和工作线程，再释放会话。已释放的会话不会接受新作用域。
- `Begin` 返回同步作用域，在同一线程按嵌套顺序释放，不能跨 `await`。耗时包含等待时间。分配量只包含本线程新增的托管字节，不能据此推断存活内存。父作用域包含子作用域。
- 标签使用 1 至 256 个字符，避免空白标签、控制字符和敏感数据。回调在测量结束后于原线程同步执行，应避免抛出异常。并发采集时使用线程安全的回调。高频调用可先将结果写入预分配缓冲区，再统一输出，以减少对外层测量的影响。

## 可选的事件录制

创建会话前订阅名为 `RuntimeProfiling` 的 EventSource，提供程序 GUID 及事件编号见 `ProfileProtocol`。不传回调的 `new ProfileSession()` 适合外部录制。默认转发运行时 GC 与分配采样，传入 `collectGc: false` 可关闭转发。只用本地回调时不会启动 GC 监听器。

- `new FrameProfiler(session.Profiler)` 供单个渲染循环使用。用 `BeginFrame()` 划定帧范围，`MeasureEvents()` 和 `MeasureUpdate()` 按帧汇总轮询时间，`ReportPresentation` 记录呈现结果。无帧程序可以直接使用 `Profiler.Begin`。
- `new DeviceMemoryTracker(session.Profiler)` 以设备内存 ID 配对分配和释放。调用方将驱动回调转换为 `MemoryOperation` 和数值，`Record` 返回该分配的大小和堆索引。设备预算使用 `ReportBudget` 上报。当前录制协议每条流支持一个设备。
- 本地回调只接收已结束的作用域。只启用本地回调时，`BeginFrame()` 仍递增帧号并报告帧耗时，设备跟踪器仍配对内存 ID，但会跳过录制专用的轮询计时、GC 快照和事件打包。
- 事件发送端使用同步写入。度量埋点开销时，应分别统计发送线程、托管监听器与解码器的分配。进程内 `EventListener` 可在发送线程创建和保存事件参数。EventPipe 录制时，发送线程的托管分配不包含原生缓冲和其他线程的解码开销。

在仓库根目录运行 `dotnet run --project testcase/Profiling -c Release -- --runtime` 可核对本地回调、并发作用域、设备事件字段和真实 EventPipe 录制。`--stacks` 检查调用树汇总、深度限制与流式 JSON 导出。省略参数还会运行真实的函数与分配采样。
