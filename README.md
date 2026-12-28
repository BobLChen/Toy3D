# Toy3D
玩具

## Vulkan Triangle

构建需要 .NET 11 SDK 和 PATH 上支持 Vulkan 1.4 的 `glslc`（Vulkan SDK 提供）。运行需要支持 `dynamicRendering`、`synchronization2`、`maintenance5`、`maintenance6` 及 `VK_KHR_swapchain` 的 Vulkan 1.4 桌面驱动。项目使用 Silk.NET 2.23.0。

使用 Visual Studio 2026 时，打开 [Toy3D.slnx](Toy3D.slnx)，选择 Debug 或 Release，按 F5 调试或按 Ctrl+F5 直接运行。

```powershell
dotnet run -c Release
```

窗口显示一个彩色三角形。调整窗口大小会重建 Vulkan 交换链。

Vulkan 1.4 的 Maintenance5 将 SPIR-V 直接交给图形管线创建。Maintenance6 的 `vkCmdPushConstants2` 把按窗口尺寸计算的缩放系数传给顶点着色器，使三角形在窗口缩放时保持比例。

GLSL 源文件位于项目的 `resources/`。构建将 SPIR-V 编译到 `obj/`，并将 GLSL 与 SPIR-V 一起复制到可执行文件旁的 `resources/`。`dotnet publish` 会保留该目录结构。Demo 从程序目录按相对路径读取 `.spv` 文件。

## Vulkan Profiles

程序启动时从可执行文件旁的 `resources/vulkan-profiles.json` 读取 Vulkan API 版本、设备扩展、特性和属性门槛。构建与发布都会复制此文件。启动日志会列出选中的 Profile、启用的特性和扩展。[Vulkan 配置](resources/vulkan-profiles.json)

默认按 `profileOrder` 尝试 `desktopSm6` 和 `triangle`。`desktopSm6` 采用 Unreal 的 `VP_UE_Vulkan_SM6` 能力要求，并使用 Vulkan 1.4 的核心字段表达已提升至核心的特性。若设备缺少其中一项能力，`triangle` 只要求绘制三角形所用的四项特性和交换链扩展。

`desktopSm6Rt` 在 SM6 上加入 Unreal 的光追能力要求。要尝试启用该档，将 `desktopSm6Rt` 放在 `profileOrder` 的首位。三档都使用 `apiVersion` 指定的 Vulkan 1.4 API。新扩展和特性需要在代码中添加对应的 Vulkan 绑定。

## Vulkan 调试

```powershell
dotnet run -c Debug
```

Debug 构建会探测兼容 Vulkan 1.4 的 `VK_LAYER_KHRONOS_validation`、实例和设备扩展，以及对应的设备特性。支持的诊断按项启用。校验层支持 `VK_EXT_layer_settings` 时会开启核心、参数、对象生命周期、线程安全、着色器、同步、最佳实践、GPU 辅助校验和 Shader Debug Printf。`VK_EXT_debug_utils` 把 Vulkan 调试消息写到终端。 调试回调注册失败时跳过该项。可选诊断导致实例或设备创建失败时，程序会关闭可选诊断后重试。

驱动支持时会启用 `VK_EXT_device_memory_report`、`VK_EXT_device_address_binding_report` 和 `VK_EXT_memory_budget`，记录内存分配与释放、GPU 地址绑定，以及各内存堆的用量和预算。创建或重建交换链时采样堆预算。

API 全量跟踪和 GPU 崩溃诊断可通过 Vulkan Loader 的 `VK_LOADER_LAYERS_ENABLE` 选择 SDK 提供的 `VK_LAYER_LUNARG_api_dump` 或 `VK_LAYER_LUNARG_crash_diagnostic`。
