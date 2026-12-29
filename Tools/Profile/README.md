# Toy3D 性能录制与回放

[RuntimeProfiling](../../Profiling/README.md) 是可直接引用的独立性能统计类库。Windows x64 上的可选工具 `Toy3D.Profile.exe` 使用 profile-explorer 的 `MemoryProfiler.Core` 录制、生成索引和回放。类库与目标程序都无需引用录制器。普通运行无需管理员权限、PIX 或 C++ 工具链。

## 构建

在 Toy3D 根目录执行。将 `$pe` 指向已经构建的 profile-explorer 工程，需要其中的 `build/release/cli`、`build/release/app` 和 `libs/WinPixEventRuntime`。仅 `managed` 和 `all` 需要最后一条构建命令，使用安装了 v143、Windows SDK 和 .NET Framework 4.8 SDK 的 VS 开发者终端。

```powershell
$pe = 'G:\profileworkspace\profile-explorer'
dotnet build Toy3D.csproj -c Release
dotnet build Tools/Profile/Toy3D.Profile.csproj -c Release "-p:ProfileExplorerRoot=$pe"
MSBuild.exe Tools/ClrProfiler/Toy3D.ClrProfiler.vcxproj /p:Configuration=Release /p:Platform=x64
```

## 录制

内核 ETW 需要管理员终端。仅使用可信的本地生成物。最后的帧数范围为 1 到 216000，输出目录须为空或不存在。录制时持续写入 `capture.mstream`，终端显示已写字节和记录数。目标正常退出后自动建索引并核验，失败返回非零并保留原始流和对应模式的 `error.txt`。

```powershell
$profile = '.\Tools\Profile\bin\Release\net11.0-windows\Toy3D.Profile.exe'
$toy = '.\bin\Release\net11.0\Toy3D.exe'
$out = Join-Path $pe ('artifacts\Toy3D\' + (Get-Date -Format yyyyMMdd-HHmmss))
& $profile all $toy $out 300 --exercise
```

| 模式 | 采集内容 |
| --- | --- |
| `light` | Windows 原有 CPU 采样间隔、线程调度、频率、空闲状态、函数栈 |
| `cpu` | 同上，同时请求周期、退休指令、数据缓存未命中和分支预测失败的调度区间计数，以及当前阈值的 CacheMisses 采样 |
| `native` | Windows Heap、Virtual、Mapped 分层内存记录 |
| `managed` | 启动时加载 CLR Profiler，通过 PIX 采集逐对象分配和 GC 回收 |
| `all` | 依次运行以上四种模式，每种模式启动一次目标程序 |

日常分析可用 `& $profile light $toy $out 600`。每次录制都包含渲染、GC 和驱动支持的设备内存事件。同一目录的各视图使用同一时间基准，不同目录来自独立的运行。可选的 `--exercise` 会主动调整窗口大小并恢复，并在约 1/3、2/3 进度强制收集垃圾，用于检查重建、对象移动和回收路径。基准测试省略该参数。手动提前关闭时帧数校验会失败。

## 录制其他程序

使用 `--app` 录制接入 `ProfileSession` 的可信本地程序。工具无参数启动指定的 exe，等待程序自行退出。无需帧计数或窗口。每次运行应至少创建并正常释放一个会话。托管录制器会核对目标进程的完整路径。以下命令使用仓库里的独立控制台示例。

```powershell
dotnet build Examples/Profiling/ProfilingExample.csproj -c Release
$app = '.\Examples\Profiling\bin\Release\net11.0\ProfilingExample.exe'
& $profile managed $app "$out\console" --app
```

独立程序只需在受测代码中使用 `using var stage = profiler.Begin("Sort");`。没有帧事件时，`stages.csv` 的帧号为 0。工具按提供程序 GUID 识别事件，可回放旧版 `Toy3D-Rendering` 的录制。

## 回放

普通终端即可打开。每个模式目录的 `capture.midx` 是主视图。采集到设备内存或预算事件时，还会生成同一次运行的 Vulkan 设备内存视图 `gpu.midx`。保留旁边的 `.mstream` 以便查看 ETW 事件和重新处理。

```powershell
& "$pe\build\release\app\Profiler.exe" --open "$out\cpu\capture.midx"
& "$pe\build\release\app\Profiler.exe" --open "$out\managed\capture.midx"
& "$pe\build\release\app\Profiler.exe" --open "$out\native\gpu.midx"
```

1. 在 `stages.csv` 中按帧号、线程或函数筛选。每行保存作用域内的实际起止毫秒、耗时和当前线程新增托管字节。嵌套作用域包含子调用，不能直接累加。CPU 录制还包含跟调度事件取交集的运行、就绪、等待及其它或未知时间。内存录制相应列留空。
2. 在 CPU 视图框选相同区间，查看采样调用树、调度、频率、空闲和硬件计数。采样函数片段是估计值。CPU 核心频率和缓存事件只能按观测窗口归因，`QueueSubmit2` 和 `QueuePresent` 对应主机调用耗时。
3. 内存视图从零选到某一时刻，切换 Alloc、Free、Live。若起点大于零，Live 只包含区间内分配且到终点仍存活的对象。Heap、Virtual、Mapped、托管堆及设备内存存在不同层级，避免相加。
4. 打开“ETW 事件”查看自定义载荷及调用栈。渲染提供程序为 `d154c54d-372b-4553-974c-0b60977cc042`。阶段的 Start/Stop 用 ActivityId 配对。高频窗口循环按帧汇总在 `Pump` 中。`AllocationSample` 和 `RuntimeGc` 异步转发 CLR 事件，原始时间及线程取载荷中的 UtcTicks 和 ThreadId。分配采样中的类型只是触发本次采样的类型。`HeapAfterGc` 报告帧间最近一次 GC。
5. `recording.json` 保存原始采集信息，`summary.json` 保存回放统计、ETW 丢失、调用栈及调度证据缺口。无丢失也可能缺少调用栈或某段边界。硬件资源不足时 `cpu` 会报错，`light` 可独立运行。

需要从原始流重建时使用独立空目录。重放保留源文件不变。

```powershell
& $profile replay "$out\managed\capture.mstream" "$out\replayed"
& "$pe\build\release\cli\Profiler.Cli.exe" analyze "$out\managed\capture.midx" --metric live --top 10
& "$pe\build\release\cli\Profiler.Cli.exe" cache-misses "$out\cpu\capture.midx" --limit 10
```

## 统计边界

- 托管录制使用独立子进程环境和启动时 CLR 回调。PIX 分配器 1 的地址为稳定的逻辑区间，Metadata 为 ClassId，可与提供程序 `92fca961-9919-4b45-92d0-d22c7dbf03f1` 的 Type 事件关联。缺少元数据的类型可能无法解析。GC 期间按收集代、移动和存活区间更新地址，Free 对应 GC 完成回调确认回收的时刻。对象失去最后一个引用的时刻不可直接观测。原生回调和逐笔调用栈有额外成本，监视 GC 会改变并发 GC 行为。回放会核对 CLR Shutdown、Collection 与 PIX 索引的分配和回收总数。
- 设备内存由 `VK_EXT_device_memory_report` 提供。以单个设备的 MemoryObjectId 匹配分配和释放，导入和取消导入单独标记，失败不计入存量。每 30 帧及重建时记录驱动报告的堆用量和预算估值。扩展不可用时相应事件缺失，不能由此推断显存占用为零。
- 录制包含本机进程、模块路径、内存标识和调用栈信息，请保存在受控目录。长录制请预留足够磁盘空间。
