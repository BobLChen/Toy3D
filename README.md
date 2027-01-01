# Toy3D

Toy3D 是一款基于 C#、.NET 11 CoreCLR、Silk.NET 2.23.0 和 Vulkan 1.4 的游戏引擎。独立 Player、Avalonia Editor 和下方三款游戏共用 [Toy3D.Runtime](Runtime/Toy3D.Runtime.csproj) 渲染器。学习 Vulkan 基础可以从[单文件三角形](Examples/Triangle/Triangle.cs)开始。

## 使用 Toy3D 开发的游戏

| [星屿 · Starfall](Game/Starfall/README.md) | [烟雨西湖 · WestLake](Game/WestLake/README.md) | [软团擂台 · Clay Clash](Game/ClayClash/README.md) |
| --- | --- | --- |
| [![星屿的星石合并与星能换位](Game/Starfall/Starfall.png)](Game/Starfall/README.md) | [![烟雨西湖的断桥、白堤和湖面倒影](Game/WestLake/WestLake-RT.png)](Game/WestLake/README.md) | [![准备角斗的红蓝橡皮人](Game/ClayClash/Menu.png)](Game/ClayClash/README.md) |
| 在 4 × 4 棋盘上合并星石，攒满星能后可交换两格。支持无尽模式和[局域网双人对战](Game/Starfall/README.md#双人局域网对战)。 | 探索杭州西湖断桥与白堤，在方块世界中建造，切换时辰和天气。支持延迟渲染与硬件光追。 | 操控黏乎乎的橡皮人，蓄力出拳或贴身抓摔，把对手甩出擂台。支持同机双人和三档难度的人机对战。 |
| 方向键或拖动移动，**空格** 换位，**L** 打开联机大厅。 | **B** 上桥，**M** 打开地图，**F2** 调画质，**F3** 查渲染结果，**F4** 切换经典版。 | **1** 单人，**2** 双人，**Tab** 选难度，**空格** 观看演示，**F1** 查操作。 |
| [游戏工程](Game/Starfall/Starfall.csproj) · [对战画面](Game/Starfall/Duel.png) · [测试](testcase/Starfall) | [游戏工程](Game/WestLake/WestLake.csproj) · [地图生成工具](Game/WestLake/Tools) · [测试](testcase/WestLake) | [游戏工程](Game/ClayClash/ClayClash.csproj) · [实机动图](Game/ClayClash/Duel.gif) · [测试](testcase/ClayClash) |

[Game](Game) 下的三个工程都引用 [Toy3D.Runtime](Runtime/Toy3D.Runtime.csproj) 和 [Toy3D.UI](UI/Toy3D.UI.csproj)。每款游戏都有自己的入口和资源，可以单独构建、运行和发布。

### 从源码启动

安装 .NET 11 SDK、Vulkan 1.4 驱动和 Vulkan SDK，将包含 `glslc` 的 SDK `Bin` 目录加入 PATH。共享场景模块会构建 [NVIDIA PhysX 5.9.1](Examples/Physics/README.md)。Windows x64 安装 Visual Studio 的 C++ 桌面开发工具和 CMake 工具，确保有 CMake 3.24 以上版本和 Ninja。首次构建需要联网获取校验过的 SDK 源码，后续复用 `Scene/obj/physx`。

在仓库根目录选择一条命令运行。

```powershell
dotnet run --project Game/Starfall -c Release
dotnet run --project Game/WestLake -c Release
dotnet run --project Game/ClayClash -c Release
```

在 Visual Studio 2026 中打开 [Toy3D.slnx](Toy3D.slnx)，展开 **Game**，将 **Starfall**、**WestLake** 或 **ClayClash** 设为启动项目，按 **F5**。也可以单独打开对应的 `.csproj`。

## 启动 Player 和 Editor

在仓库根目录运行下列命令，或在 Visual Studio 中将对应项目设为启动项目后按 F5。

| 启动项目 | 命令 | 窗口和渲染方式 |
| --- | --- | --- |
| [Toy3D](Toy3D.csproj) | `dotnet run -c Release` | 海岬灯塔与[渲染控制面板](UI/README.md)，通过 Silk.NET 窗口和 Vulkan 交换链呈现 |
| [Toy3D.Editor](Editor/Toy3D.Editor.csproj) | `dotnet run --project Editor/Toy3D.Editor.csproj -c Release` | Avalonia 桌面窗口，Scene 显示 Runtime 的离屏渲染结果 |

构建 Editor 和 AssetBuilder 还需要 C11 编译器来编译随仓库提供的 ufbx。Windows 可安装 Visual Studio 的 C++ 桌面开发工具或 clang。详见[资源导入要求](Assets/README.md)。

Runtime 类库不依赖窗口框架。Player 可以独立构建和运行，无需安装或启动 Editor。两条路径都需要支持 `dynamicRendering`、`synchronization2`、`maintenance5`、`maintenance6` 和 `shaderDemoteToHelperInvocation`。Player 还需要 `VK_KHR_swapchain`。

### PC 游戏开发

查看 [PC 功能对照、使用方式和验证入口](PC.md)。[Signal Run](Examples/Relay/README.md) 用同一工程展示动作输入、角色物理、导航、动画、音频、多人联机与 Windows 发布。直接运行 `dotnet run --project Editor -c Release -- --project Examples/Relay` 打开并按 Play。

### PhysX 刚体碰撞

在 Visual Studio 选择 **Toy3D (PhysX)** 或 **Toy3D.Editor (PhysX)**。运行 `dotnet run -c Release -- --physics` 可观察球撞击 25 个方块。**R** 重播，**空格** 暂停或继续，**.** 单步。Editor 中使用 **Add component → Rigid Body** 给选中的物体添加刚体和碰撞体。详见[场景示例、脚本接口与实机图](Examples/Physics/README.md)。

### 光追场景

在 Visual Studio 选择 **Toy3D.Editor (Bathroom RT)** 或按[场景说明](Examples/Bathroom/README.md)从命令行打开。Editor 首次打开会构建资源，之后可用 **Toy3D (Bathroom RT)** 独立运行。支持硬件光线查询时，两者共用渐进式路径追踪。可查看[实机画面](Examples/Bathroom/Preview.png)和[渲染实现](Runtime/Rendering/README.md)。

### 海岬灯塔

直接运行 `dotnet run -c Release`，Player 会加载随程序分发的灯塔场景。右侧面板由 Toy3D 的 Vulkan 渲染器直接绘制，提供 13 组、[84 项渲染功能](Runtime/Rendering/PLAN.md)的开关和调试视图。按 **Ctrl+F** 搜索编号或名称，用滚轮查看参数，点击数值直接输入。按 **H** 隐藏或显示面板，按 **B** 在屏幕与世界空间切换。查看[操作说明、实机截图和 UI 性能数据](UI/README.md)。

在 Visual Studio 选择 **Toy3D.Editor (Headland)**。打开 [Windward Headland](Examples/Headland/README.md) 查看沿岸地形、松林、灯塔、动态海洋与天气。Editor 和 Player 共用 GPU 驱动的延迟渲染、硬件光追和时域重建。请先看[实际画面](Examples/Headland/Preview.png)与[技术说明](Runtime/Rendering/README.md#海岬渲染路径)。默认 TAA，Windows x64 上可按[安装步骤](Tools/Dlss/README.md)启用 NVIDIA DLSS。

### 创建三维工程

Visual Studio 的 **Toy3D (3D)** 和 **Toy3D.Editor (3D)** 启动配置直接打开三维示例。Editor 默认打开原三角形。Player 的三角形入口为 **Toy3D (Triangle)** 或 `dotnet run -c Release -- --triangle`。也可以在 Editor 选择 **File → New project…** 并指定一个空目录，在 Hierarchy 添加物体，使用 Inspector 设置材质和纹理，按 Ctrl+S 保存。

```powershell
# 直接预览三维示例
dotnet run --project Editor -c Release -- --demo
dotnet run -c Release -- --demo

# 命令行创建工程，编辑保存，关闭后用独立 Player 打开
dotnet run --project Tools/AssetBuilder -c Release -- --new ../Toy3D-Sample
dotnet run --project Editor -c Release -- --project ../Toy3D-Sample
dotnet run -c Release -- --project ../Toy3D-Sample
```

用 **File → Import assets…** 导入 FBX 或贴图，双击 FBX 加入场景。命令行可用 `dotnet run --project Tools/AssetBuilder -c Release -- --import ../Toy3D-Sample D:\Art\ship.fbx`。保留 `Assets/` 里的 `.toyimport` 索引和工程根目录下的 `Imported/`，移走外部原件后仍可重建。

检查工程中已发布的资源时，可运行 `dotnet run --project Tools/AssetBuilder -c Release -- --check-library ../Toy3D-Sample`。命令只读，按清单校验 `Library/` 与 `Imported/` 中的文件，检查着色器全部变体。返回码 `0` 表示通过，`2` 表示发现缺失或损坏的资源，`1` 表示检查未能完成。

用 `--repair-library` 替换 `--check-library` 可从当前源文件重新构建，复用通过校验的资源，并在发布清单前复检。此操作也会导入源文件的最新修改。若外部原件已移走且导入数据损坏，需要先恢复原件并重新导入。普通增量构建不执行全量校验。

[编辑工作流与快捷键](Editor/Studio/README.md) · [资源导入与依赖](Assets/README.md) · [三维绘制与指标](Runtime/Rendering/README.md) · [开发阶段与验收](ROADMAP.md)

### 保存 C# 后实时更新

在 Visual Studio 2026 中选择默认 Debug 配置按 **F5**，在 Hot Reload 设置中启用一次 **Apply on file save**。命令行用 `dotnet run --project Editor -c Debug` 或 `dotnet run -c Debug`，自动启动 SDK 监听。

默认范围是当前程序与所有递归引用项目中参与编译的 C# 文件。新增目录、文件或类型无需单独注册。可以从 [Workspace.cs](Editor/ViewModels/Workspace.cs)、[TriangleRenderer.cs](Runtime/TriangleRenderer.cs) 或 [QuickActions.cs](Scripts/Inspector/QuickActions.cs) 开始验证。原生补丁应用后再附加调试器有限制，日常断点调试请从 F5 开始。详见[支持范围、调试与脚本兼容模式](HotReload/README.md)。

### Editor

Editor 的[主窗口](Editor/MainWindow.cs)、[五个内置面板](Editor/Views)、[主题和图标](Editor/Theme)都用 C# 构建。[工作区](Editor/ViewModels/WorkspaceFactory.cs) 使用 Avalonia、Dock.Avalonia 和 CommunityToolkit.Mvvm。面板可拖动停靠，点击 **Reset layout** 恢复初始布局。

- **编辑内置面板** 在 Debug 模式下修改面板的 `CreateGUI()` 或其调用的方法。应用热更新后，Editor 会重新构建对应界面。可从 [InspectorView.cs](Editor/Views/InspectorView.cs) 开始，详见[热重载说明](HotReload/README.md)。
- **Tools → New C# Window…** 创建纯 C# 工具。编辑 [Scripts/Editor](Scripts/Editor/README.md) 下的源码并保存，Editor 自动编译并打开或更新停靠窗口。Debug 和 Release 都支持。可从 **Tools → Scene → Transform Nudge** 体验[移动与旋转工具](Scripts/Editor/TransformNudge.cs)。
- **View → Font size** 可即时切换 Small（默认 11）、Medium（12）和 Large（13）。数字为正文的逻辑像素大小，跟随系统 DPI 缩放。Editor 会记住当前用户的选择，Scene 缩放单独控制。
- **Hierarchy / Inspector** 搜索并选择 Triangle，用眼睛图标切换可见性。属性面板按 Transform、Mesh Renderer 和 Shaders 分组，可调整位置、角度、缩放及 Buffer 分配算法。Transform 数值控件由对象的反射信息生成。位置、旋转、缩放、可见性和 Shader 关键字可以保存到场景文件。
- **Scene** 左侧悬浮工具从上到下依次为选择、移动、旋转和缩放。选择变换工具后，在视口内按住左键拖动即可调整三角形。滚轮缩放视图，**Ctrl+0** 恢复 100%，**Ctrl+G** 切换网格。
- **预览** 用 **F5** 播放或停止旋转，**F6** 暂停或继续，**F7** 暂停并前进一帧（1/60 秒）。停止后回到设定的角度，按需绘制。
- **Project** 可以在资源缩略图和文件列表间切换。窄窗口自动使用列表，手动选择的视图会保留到重置布局。选择 `resources/triangle.shader` 后，Inspector 显示已编译的属性默认值、范围、宏、阶段、描述符、推送常量和顶点输入。在 **Keywords** 切换预编译组合，Scene 和 Inspector 同步更新。点 **Source** 查看包含两个阶段的源码，点 **Properties** 返回。Shader、GLSL 和 Vulkan 配置都可预览和复制。超过 65,536 个字符的源码按纯文本预览，其余显示语法高亮。缩略图是文件类型图标，实际渲染结果显示在 Scene。
- **Console** 按消息类型标记设备、场景状态和分配器切换记录。

[ScenePresenter](Editor/Viewport/ScenePresenter.cs) 将 [Runtime 的共享图像](Runtime/Vulkan/SharedVulkanImage.cs) 导入 Avalonia 合成器。两端使用同一块 GPU，以一对信号量同步写入和读取。窗口尺寸或 DPI 改变时按 Scene 的实际像素尺寸重建图像。此路径要求 Vulkan 合成器支持外部显存和信号量共享，Windows 使用 Win32 句柄，Linux X11 使用文件描述符。当前在 Windows、GeForce RTX 4080 上验证。

运行以下命令可自动检查首帧、资源预览、视口拖动、可见性、播放与单步、最小窗口尺寸、分配器切换及重置布局后重新出图，测试结束时自动关闭窗口。

```powershell
dotnet run --project Editor/Toy3D.Editor.csproj -c Release -- --smoke-test
```

### GLSL 着色器

[triangle.shader](resources/triangle.shader) 集中声明宏、材质属性、Pass 和两个阶段的 GLSL。共享代码可以用 `#include "common.glsl"` 引入。修改源码后重新构建。编译器枚举 `#pragma multi_compile` 和 `#pragma shader_feature` 声明的全部关键字组合，分别去重 SPIR-V、属性和阶段布局。运行时按索引读取选中的组合，[创建 Vulkan 布局](Runtime/Vulkan/VulkanShaderLayout.cs) 和管线，随即释放字节码。

Player 按 **V** 循环切换，也可以在启动时用 `-D` 启用关键字。默认显示原色，`GRAYSCALE` 和 `BGR` 分别切换到灰度和交换红蓝通道，两者互斥。`UNCLAMPED` 独立控制是否关闭输出限幅。灰度分支会移除 Saturation，并将材质绑定从 0 切换到 1。

[方案比较、语法、C# API 和格式约束](Shaders/README.md) · [解析器](Tools/ShaderCompiler/Shader.y) · [测试](testcase/Shaders/Program.cs)

```powershell
dotnet run -c Release -- -DGRAYSCALE -DUNCLAMPED
dotnet run --project testcase/Shaders -c Release
```

## 单文件示例

[Examples/Triangle](Examples/Triangle/Triangle.csproj) 是独立的可执行子项目。窗口、设备选择、交换链、GLSL、绘制和资源释放都在 [Triangle.cs](Examples/Triangle/Triangle.cs) 中。先读 `Run` 了解初始化顺序，再读 `DrawFrame` 跟踪一帧的取图、录制、提交和呈现。

安装 .NET 11 SDK 和支持 Vulkan 1.4 的桌面驱动后，在仓库根目录执行以下命令。示例通过 NuGet 引入 Silk.NET.Shaderc，创建管线时将内嵌的 GLSL 编译为 SPIR-V。Debug 会尝试启用本机可用的 Khronos 校验层。

```powershell
dotnet build Examples/Triangle/Triangle.csproj -c Release
dotnet run --project Examples/Triangle/Triangle.csproj -c Release
```

在 Visual Studio 2026 中打开 [Toy3D.slnx](Toy3D.slnx)，展开 `Examples`，右键 `Triangle`，选择“设为启动项目”后按 F5。也可以直接打开 [Triangle.csproj](Examples/Triangle/Triangle.csproj)。

## 引擎基础模块与场景文件

[Toy3D.Core](Core/README.md) 提供模块生命周期、时间与主线程调度、对象身份和生命周期、属性反射、版本化 JSON 存档。运行 `dotnet run --project testcase/Core -c Release` 可独立验证这四个模块，不需要 GPU。

在 Editor 通过 **File → Save scene as…** 保存 `.toy3d` 文件，通过 **File → Open scene…** 打开。Player 可以直接读取同一份文件。以下示例假设已经在仓库根目录保存了 `Triangle.toy3d`。

```powershell
dotnet run -c Release -- --scene ./Triangle.toy3d
```

原三角形文档 [TriangleDocument](Runtime/TriangleDocument.cs) 只接受一个三角形。存档保存编辑值和关键字名称。视口缩放、网格、预览时钟和分配器选项保持为会话设置。打开失败时保留当前场景。`--scene` 放在 `--allocator` 和 `-D` 之前，显式传入的关键字组合会覆盖文件中的选择。

## Runtime 与 Player

[用 C# 编写渲染管线](Runtime/Rendering/SRP.md) 介绍每相机设置、RenderGraph、自定义全屏通道、临时纹理复用和逐通道计时。Editor 与 Player 共用 [ProjectRenderPipeline](Scripts/Scene/ProjectRenderPipeline.cs)。[84 项性能报告](Runtime/Rendering/PROFILES.md) 列出开关与回退、GPU 时间、内存和画面验收。

### 切换 Buffer 分配算法

Runtime 使用 AMD VMA 创建顶点、索引和上传 Buffer 以及三维场景中的纹理和深度图。Player 运行时按 **F1** 选择 TLSF（默认），**F2** 选择 First Fit，**F3** 选择 Linear，**F4** 选择 Buddy。窗口标题显示当前算法。切换时 Runtime 重新上传顶点，等 GPU 完成使用后回收旧区间。[单文件 Triangle 示例](Examples/Triangle/Triangle.cs) 保持独立。

也可以在启动时指定 `--allocator tlsf|first-fit|linear|buddy`，与性能录制参数合用时放在 `--profile-frames` 前面。

```powershell
dotnet run -c Release -- --allocator first-fit
```

[显存管理与测试](VulkanMemory/README.md) 说明如何为不同用途的池选择算法、接入自定义策略，以及按 Fence 完成进度释放区间。查看 [testcase 测试说明](testcase/README.md) 和[四种分配算法的实测报告](testcase/BufferMemory/RESULTS.md)，可比较分配与释放耗时、CPU 元数据开销和设备内存峰值。

### 代码与资源

- [RuntimeProfiling](Profiling/README.md) 可单独引用，提供函数耗时和当前线程托管分配统计。运行 `dotnet run --project Examples/Profiling/ProfilingExample.csproj -c Release` 可查看[无窗口示例](Examples/Profiling/Program.cs)的输出。
- [性能录制与回放](Tools/Profile/README.md) 说明如何用 profile-explorer 按帧查看 CPU 调度、函数耗时、GC、原生内存和 Vulkan 设备内存。
- [Player/Program.cs](Player/Program.cs) 创建窗口并连接渲染、尺寸变化和关闭事件。
- [TriangleRenderer.cs](Runtime/TriangleRenderer.cs) 包含三角形所需的设备特性、管线、着色器加载、命令录制、提交和资源释放。Maintenance5 将 SPIR-V 直接传给图形管线，Maintenance6 的 `vkCmdPushConstants2` 向顶点着色器传递宽高比修正、位置、旋转和缩放参数。
- [Runtime/Vulkan/](Runtime/Vulkan/) 管理实例、设备选择、队列、交换链、离屏图像和调试回调。
- [resources/](resources/) 保存 Shader 声明、GLSL 和 Vulkan 配置。构建时 [ShaderCompiler](Tools/ShaderCompiler/) 将着色器编译并打包到 `Runtime/obj/`。构建和发布都会把源码、SPIR-V 和配置复制到程序旁的 `resources/`。Player 使用 `.variants` 和默认阶段的两个 `.spv`，源码供 Editor 预览。

### Vulkan Profiles

程序从 [vulkan-profiles.json](resources/vulkan-profiles.json) 读取 `apiVersion` 和各档的扩展、特性及属性要求。三维场景优先用 `sceneProfileOrder`，未设置时和三角形一样使用 `profileOrder`。Player 为每块能绘制和呈现的 GPU 查找第一个满足的 Profile，再选择优先级最高的组合，同档优先独显。Editor 按合成器提供的 LUID 或 UUID 匹配 GPU，将 Profile 的交换链扩展要求替换为外部显存和信号量扩展。启动日志列出选中的设备、Profile 和实际启用项。

| Profile | 能力要求 | 使用方式 |
| --- | --- | --- |
| `desktopSm6Query` | SM6 与内联光线查询 | 三维场景优先 |
| `rayQuery` | 基础档与内联光线查询、加速结构、缓冲设备地址等 | 其他支持光追的设备 |
| `desktopSm6` | 在基础档上增加 Mesh / Task Shader、Descriptor Buffer、64 位原子操作等能力 | 三角形默认优先 |
| `triangle` | 交换链和绘制三角形所需的四项特性 | 默认回退 |
| `desktopSm6Rt` | 在 SM6 上增加加速结构、Ray Query、光追管线等能力 | 放在 `profileOrder` 首位即可优先尝试 |

各档都使用 Vulkan 1.4。切换 Profile 会改变设备创建时启用的能力。新增扩展或特性时，同步更新 [配置校验](Runtime/Vulkan/VulkanProfileConfiguration.cs) 和 [特性绑定](Runtime/Vulkan/VulkanFeatureChain.cs)。

### Vulkan 调试

```powershell
dotnet run -c Debug
```

Debug 构建会探测兼容 Vulkan 1.4 的 `VK_LAYER_KHRONOS_validation`、实例和设备扩展，以及对应的设备特性。支持的诊断按项启用。校验层支持 `VK_EXT_layer_settings` 时会开启核心、参数、对象生命周期、线程安全、着色器、同步、最佳实践、GPU 辅助校验和 Shader Debug Printf。`VK_EXT_debug_utils` 把 Vulkan 调试消息写到终端。调试回调注册失败时跳过该项。可选诊断导致实例或设备创建失败时，程序会关闭可选诊断后重试。

驱动支持时会启用 `VK_EXT_device_memory_report`、`VK_EXT_device_address_binding_report` 和 `VK_EXT_memory_budget`，记录内存分配与释放、GPU 地址绑定，以及各内存堆的用量和预算。创建或重建交换链时采样堆预算。

API 全量跟踪和 GPU 崩溃诊断可通过 Vulkan Loader 的 `VK_LOADER_LAYERS_ENABLE` 选择 SDK 提供的 `VK_LAYER_LUNARG_api_dump` 或 `VK_LAYER_LUNARG_crash_diagnostic`。
