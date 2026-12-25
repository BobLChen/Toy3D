# Toy3D
玩具

## Vulkan Triangle

构建需要 .NET 11 SDK 和 PATH 上支持 Vulkan 1.4 的 `glslc`（Vulkan SDK 提供）。运行需要支持 `dynamicRendering`、`synchronization2`、`maintenance5`、`maintenance6` 及 `VK_KHR_swapchain` 的 Vulkan 1.4 桌面驱动。项目使用 Silk.NET 2.23.0。

```powershell
dotnet run -c Release
```

窗口显示一个彩色三角形。调整窗口大小会重建 Vulkan 交换链。

Vulkan 1.4 的 Maintenance5 将 SPIR-V 直接交给图形管线创建。Maintenance6 的 `vkCmdPushConstants2` 把按窗口尺寸计算的缩放系数传给顶点着色器，使三角形在窗口缩放时保持比例。

构建会自动编译 GLSL，将 SPIR-V 生成到 `obj` 并嵌入程序。可执行文件位于 `bin`。

## Vulkan 调试

```powershell
dotnet run -c Debug
```

Debug 构建自动启用已安装的 `VK_LAYER_KHRONOS_validation`。校验层支持 `VK_EXT_layer_settings` 时会开启核心、参数、对象生命周期、线程安全、着色器、同步、最佳实践、GPU 辅助校验和 Shader Debug Printf。`VK_EXT_debug_utils` 把 Vulkan 调试消息写到终端。

驱动支持时会启用 `VK_EXT_device_memory_report`、`VK_EXT_device_address_binding_report` 和 `VK_EXT_memory_budget`，记录内存分配与释放、GPU 地址绑定，以及各内存堆的用量和预算。创建或重建交换链时采样堆预算。

API 全量跟踪和 GPU 崩溃诊断可通过 Vulkan Loader 的 `VK_LOADER_LAYERS_ENABLE` 选择 SDK 提供的 `VK_LAYER_LUNARG_api_dump` 或 `VK_LAYER_LUNARG_crash_diagnostic`。
