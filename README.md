# Toy3D

Toy3D 用 C#、.NET 11 CoreCLR 和 Silk.NET 2.23.0 绘制 Vulkan 1.4 彩色三角形。调整窗口大小时，程序会重建交换链并保持三角形的宽高比。

## 单文件示例

[Examples/Triangle](Examples/Triangle/Triangle.csproj) 是独立的可执行子项目。窗口、设备选择、交换链、GLSL、绘制和资源释放都在 [Triangle.cs](Examples/Triangle/Triangle.cs) 中。先读 `Run` 了解初始化顺序，再读 `DrawFrame` 跟踪一帧的取图、录制、提交和呈现。

安装 .NET 11 SDK 和支持 Vulkan 1.4 的桌面驱动后，在仓库根目录执行以下命令。示例通过 NuGet 引入 Silk.NET.Shaderc，创建管线时将内嵌的 GLSL 编译为 SPIR-V。Debug 会尝试启用本机可用的 Khronos 校验层。

```powershell
dotnet build Examples/Triangle/Triangle.csproj -c Release
dotnet run --project Examples/Triangle/Triangle.csproj -c Release
```

在 Visual Studio 2026 中打开 [Toy3D.slnx](Toy3D.slnx)，展开 `Examples`，右键 `Triangle`，选择“设为启动项目”后按 F5。也可以直接打开 [Triangle.csproj](Examples/Triangle/Triangle.csproj)。

## Toy3D 主项目

主项目提供设备 Profile、文件资源加载和完整调试选项。构建需要 .NET 11 SDK 和支持 Vulkan 1.4 的 `glslc`。安装 Vulkan SDK 后，将其 `Bin` 目录加入 PATH。运行需要支持 `VK_KHR_swapchain`、`dynamicRendering`、`synchronization2`、`maintenance5` 和 `maintenance6` 的 Vulkan 1.4 桌面驱动。

在 Visual Studio 中将 `Toy3D` 设为启动项目，或在仓库根目录执行以下命令。

```powershell
dotnet run -c Release
```

### 切换 Buffer 分配算法

主项目使用 AMD VMA 创建顶点 Buffer。运行时按 **F1** 选择 TLSF（默认），**F2** 选择 First Fit，**F3** 选择 Linear，**F4** 选择 Buddy。窗口标题显示当前算法。切换时主项目重新上传顶点，等 GPU 完成使用后回收旧区间。[单文件 Triangle 示例](Examples/Triangle/Triangle.cs) 保持独立。

也可以在启动时指定 `--allocator tlsf|first-fit|linear|buddy`，与性能录制参数合用时放在 `--profile-frames` 前面。

```powershell
dotnet run -c Release -- --allocator first-fit
```

[显存管理与测试](VulkanMemory/README.md) 说明如何为不同用途的池选择算法、接入自定义策略，以及按 Fence 完成进度释放区间。查看 [testcase 测试说明](testcase/README.md) 和[四种分配算法的实测报告](testcase/BufferMemory/RESULTS.md)，可比较分配与释放耗时、CPU 元数据开销和设备内存峰值。

### 代码与资源

- [RuntimeProfiling](Profiling/README.md) 可单独引用，提供函数耗时和当前线程托管分配统计。运行 `dotnet run --project Examples/Profiling/ProfilingExample.csproj -c Release` 可查看[无窗口示例](Examples/Profiling/Program.cs)的输出。
- [性能录制与回放](Tools/Profile/README.md) 说明如何用 profile-explorer 按帧查看 CPU 调度、函数耗时、GC、原生内存和 Vulkan 设备内存。
- [Program.cs](Program.cs) 创建窗口并连接渲染、尺寸变化和关闭事件。
- [TriangleRenderer.cs](TriangleRenderer.cs) 包含三角形所需的设备特性、管线、着色器加载、命令录制、提交和资源释放。Maintenance5 将 SPIR-V 直接传给图形管线，Maintenance6 的 `vkCmdPushConstants2` 向顶点着色器传递缩放系数。
- [Vulkan/](Vulkan/) 管理实例、设备选择、队列、交换链和调试回调。
- [resources/](resources/) 保存 GLSL 源码和 Vulkan 配置。构建时 `glslc` 将着色器编译到 `obj/`。构建和发布都会把 GLSL、SPIR-V 和配置复制到程序旁的 `resources/`。运行时按程序目录加载文件。

### Vulkan Profiles

程序从 [vulkan-profiles.json](resources/vulkan-profiles.json) 读取 `apiVersion`、`profileOrder` 和各档的扩展、特性及属性要求。程序为每块能绘制和呈现的 GPU 查找第一个满足的 Profile，再选择优先级最高的组合。同档优先独显。启动日志列出选中的设备、Profile 和实际启用项。

| Profile | 能力要求 | 使用方式 |
| --- | --- | --- |
| `desktopSm6` | 在基础档上增加 Mesh / Task Shader、Descriptor Buffer、64 位原子操作等能力 | 默认优先 |
| `triangle` | 交换链和绘制三角形所需的四项特性 | 默认回退 |
| `desktopSm6Rt` | 在 SM6 上增加加速结构、Ray Query、光追管线等能力 | 放在 `profileOrder` 首位即可优先尝试 |

三档都使用 Vulkan 1.4。切换 Profile 会改变设备创建时启用的能力，示例始终绘制同一个三角形。新增扩展或特性时，同步更新 [配置校验](Vulkan/VulkanProfileConfiguration.cs) 和 [特性绑定](Vulkan/VulkanFeatureChain.cs)。

### Vulkan 调试

```powershell
dotnet run -c Debug
```

Debug 构建会探测兼容 Vulkan 1.4 的 `VK_LAYER_KHRONOS_validation`、实例和设备扩展，以及对应的设备特性。支持的诊断按项启用。校验层支持 `VK_EXT_layer_settings` 时会开启核心、参数、对象生命周期、线程安全、着色器、同步、最佳实践、GPU 辅助校验和 Shader Debug Printf。`VK_EXT_debug_utils` 把 Vulkan 调试消息写到终端。调试回调注册失败时跳过该项。可选诊断导致实例或设备创建失败时，程序会关闭可选诊断后重试。

驱动支持时会启用 `VK_EXT_device_memory_report`、`VK_EXT_device_address_binding_report` 和 `VK_EXT_memory_budget`，记录内存分配与释放、GPU 地址绑定，以及各内存堆的用量和预算。创建或重建交换链时采样堆预算。

API 全量跟踪和 GPU 崩溃诊断可通过 Vulkan Loader 的 `VK_LOADER_LAYERS_ENABLE` 选择 SDK 提供的 `VK_LAYER_LUNARG_api_dump` 或 `VK_LAYER_LUNARG_crash_diagnostic`。
