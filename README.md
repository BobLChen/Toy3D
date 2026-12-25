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
