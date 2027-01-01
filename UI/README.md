# Toy3D.UI

在仓库根目录运行 `dotnet run -c Release` 即可打开海岬灯塔。默认场景随 Player 分发，无需先启动 Editor 或构建资源库。用 `--showcase --no-ui` 启动纯场景，或用 `--triangle` 启动原三角形。独立的 [Examples/Triangle](../Examples/Triangle/Triangle.csproj) 保持单文件。

![灯塔场景与屏幕空间面板](Headland.png)

## 操作

- 输入 **Ctrl+F** 后，可按编号（如 `#04`）、英文名称或参数名搜索。分组下拉框和左右箭头切换 13 个分组。滚轮、滚动条和 **Parameters** 都能进入参数区。
- 点击功能名或开关切换功能。眼睛按钮进入对应调试视图，顶部显示该视图的读图说明。点 **Exit debug** 或按 **Esc** 返回。**Reset all** 恢复场景载入时的渲染设置。调整仅在本次运行生效。
- 拖动滑块或点数字直接输入，按 **Enter** 提交，**Esc** 取消。**Tab** 和 **Shift+Tab** 切换焦点，方向键调整滑块或下拉选项。数值限制由场景属性和控件范围共同决定。颜色和方向向量按通道编辑。
- **H** 隐藏或显示，**B** 或右上角的 **3D / 2D** 按钮固定或收回面板。**WASD / QE** 移动，方向键转向，**Home** 回到初始视角。输入文字时相机暂停接收按键。
- **F5** 天气、**F6** 时刻、**F7** 阴影、**F8** 环境光遮蔽、**G** 光追间接光、**F9** 场景视图、**F10** 重建、**F11** 插帧、**F12** 暂停动画。

[RenderControls](../Scene/RenderControls.cs) 统一 Editor 和 Player 的 84 项编号、开关、互斥关系及诊断说明。[参数绑定](../Player/RenderingParameters.cs) 读取场景元数据。灯塔场景提供 95 个参数控件，计入向量通道。部分功能只提供开关，部分共用一组参数。例如 PCF 和 PCSS 共享阴影参数，SSAO、HBAO、GTAO 和 RTAO 共享遮蔽半径和采样数。

开关表示请求值。面板底部显示当前实际采用的渲染路径、重建、阴影和遮蔽模式，受硬件或前置功能限制时相关分组会给出提示。DLSS 需要 [NGX](../Tools/Dlss/README.md)。LUT 文件使用项目资源目录中已导入的 `.cube`，留空或载入失败时使用 Lift 和 Gain。默认的独立场景使用内置调色。更多依赖见[渲染路径](../Runtime/Rendering/README.md)。

![固定到场景中的面板](World.png)

## 在其他场景接入控件

引用 [Toy3D.UI](Toy3D.UI.csproj) 和 [Runtime](../Runtime/Toy3D.Runtime.csproj)。`Toy3D.UI` 只引用 Core。布局和输入在 C# 中完成，Runtime 用 Toy3D 的 Vulkan 渲染器绘制。每个面板保留一个可释放的 `UiCanvas`。用稳定且唯一的字符串标识控件。控件回调修改模型并触发重绘，外部修改后调用 `Invalidate()`。下例中的 `frame` 是当前相机的 `SceneFrame`。

```csharp
using var canvas = new UiCanvas();
bool muted = false;
var size = new Vector2(220, 66);
void Draw(UiCanvas ui)
{
    ui.Panel(ui.Bounds, ui.Theme.Panel);
    ui.Switch("audio/mute", ui.Bounds.Inset(15, 12), muted, value => muted = value, "Mute");
}

// 每帧在 frame.Build 之后、renderer.Render 之前执行
var place = CanvasPlacement.Screen(new(width, height), size, new(20, 20));
frame.Overlays.Add(place.Layer(canvas.Render(size, 1, Draw)));
```

用 `CanvasPlacement.World(viewport, size, frame.Camera, pose, widthInMeters)` 将同一画布固定到场景，局部 XY 平面以姿态原点为中心。鼠标位置先转为帧缓冲像素，再通过 `place.TryLocal` 映射到控件坐标。将移动、按下、松开和滚轮事件分别传给 `Move`、`Down`、`Up` 和 `Wheel`。拖动离开画布时仍发送松开事件。接入示例见 [PanelInput](../Player/PanelInput.cs) 和 [RenderPanel](../Player/RenderPanel.cs)。

[控件](UiCanvas.Widgets.cs) 包括按钮、复选框、单选按钮、开关、标签页、下拉框、滑块、进度条、单行文本框和滚动区。[画布](UiCanvas.cs) 提供文本、图像、图形、横纵布局和裁剪。[焦点与输入](UiCanvas.Input.cs) 支持鼠标捕获、文字选择、方向键和键盘导航。

## 从控件到 Vulkan

[画布](UiCanvas.Geometry.cs) 用 `UiColor` 指定颜色，用 `TextAlign` 指定文字对齐方式。`Render` 返回 [CanvasMesh](../Core/CanvasLayer.cs)，包含顶点、32 位索引、样式和按绘制顺序排列的批次。画布重绘或释放后，旧网格失效。内容、尺寸和缩放不变时可以复用网格，移动面板只需更新变换。

- [相机渲染图](../Runtime/Rendering/CameraGraph.cs) 在后处理和输出之间插入 `UI`，插帧时也绘制当前面板。没有画布时跳过该阶段。前向和实时延迟路径支持世界空间遮挡。按下鼠标时，`IsCanvasPointVisible` 同步读回一个深度值，可能等待 GPU。拖动和屏幕控件无需读回。没有场景深度的路径只做投影合成。
- [Vulkan 后端](../Runtime/SceneRenderer.Canvas.cs) 通过引擎缓冲池提交几何与样式。相邻图元使用兼容的纹理和遮罩时合为一次 `vkCmdDrawIndexed`。切换纹理时保留半透明叠加顺序。[帧槽](../Runtime/Vulkan/RenderSlot.Canvas.cs) 分别缓存网格和纹理，等各自的提交完成后回收不再使用的资源。
- [UI 着色器](../resources/ui.shader) 计算圆角、描边、线段、渐变和软阴影，在线性空间做预乘 Alpha 混合。`Image` 接收 `CanvasTexture(width, height, rgba)`，输入是紧密排列、未预乘的 sRGB RGBA8。
- `Clip(box, draw)` 对矩形取交集。`Mask(box, radius, draw)` 和 `Mask(box, texture, draw)` 分别应用圆角和图片 Alpha，最多嵌套 16 层。同一条嵌套链可以使用一张遮罩图片。鼠标命中也检查裁剪区、圆角和遮罩透明度。

![自研图元、裁剪、透明叠加和中英文距离场文字](Primitives.png)

## 文本输入

[TextBox](UiCanvas.Widgets.cs) 首次点击全选，再次点击定位光标。左右移动、按住 Shift 选取、Backspace 和 Delete 都以 Unicode 字素簇为单位，组合重音和连在一起的表情可以一次选取或删除。聚焦时缓存边界和文字宽度，点击用二分查找定位。

[UiCanvas.Input](UiCanvas.Input.cs) 接受逐个 UTF-16 字符，也接受一次完整的单行文本。逐字符输入时会等到代理项配对再修改文本。长度上限 `limit` 按 UTF-16 代码单元计算，超限时保留原选区和内容。运行 `dotnet run --project testcase/Rendering -c Release -- --ui-input` 检查输入和长文本点击开销。

## 字体

[TrueType 解析器](TrueType.cs) 读取 `.ttf` 文件或 `.ttc` 集合中的第一套字体，支持简单和复合轮廓，跳过字体提示指令。默认从系统读取字体。Windows 优先使用 Segoe UI、Segoe UI Semibold 和 Consolas，中文优先回退到微软雅黑。Linux 可使用 DejaVu 和 Droid Sans Fallback。程序不附带系统字体。可将有授权的字体文件字节传给 `new FontAtlas(regular, strong, mono, fallback)`，同一 UI 线程上的多个画布可以通过 `new UiCanvas(fonts: atlas)` 共享缓存。当前支持 TrueType 的 `glyf` 轮廓，尚未实现 CFF、复杂文字塑形和双向排版。

测量文字只读取字形度量。首次绘制字形时，CPU 根据轮廓生成[距离场](GlyphField.cs)，写入 [640×640 图集页](FontAtlas.cs)。RGB 保存多通道距离场（MSDF），Alpha 保存单通道距离场（SDF）。着色器按屏幕像素覆盖范围混合两种结果。不同字号共用字形，每个帧槽只上传新增的矩形区域。单个图集默认缓存 32 页，使用 `new FontAtlas(pageLimit: 4)` 可将上限设为 1 至 32。缓存满后按最近绘制顺序淘汰最久未使用的页。字符映射表按需分配，最多保留 8,192 个映射。

`PageCount`、`GlyphCount` 和 `TexelBytes` 只统计缓存内的页、字形和像素数据，`EvictedPages` 累计记录因容量淘汰的页数。`Clear()` 释放缓存对字形、图集页和映射的引用，保留已加载的字体。仍在显示的画布和渲染帧槽会继续持有旧页，直到画布重绘或销毁、帧槽不再使用这些页。换页不改写旧纹理。用 `dotnet run --project testcase/Rendering -c Release -- --ui-atlas` 检查连续输入、跨画布复用和换页。

同一个图集会复用轮廓点和边线数组，超过 512 个点或 1,024 条边的临时容量在字形生成后释放。硬件支持时按行对相邻像素执行 SIMD 计算。用 `dotnet run --project testcase/Rendering -c Release -- --ui-fonts` 测量首次生成开销。可在相同系统字体下对比默认和 `DOTNET_EnableHWIntrinsic=0` 两次运行的 `Font texels` 校验值。

## 实测开销

在仓库根目录运行 `dotnet run --project testcase/Rendering -c Release -- --ui`。上图和数据来自 NVIDIA GeForce RTX 4080、Vulkan 1.4 上的[实机读回测试](../testcase/Rendering/UiCases.cs)。1600×900 下，默认灯塔面板有 1,996 个顶点、2,994 个索引和 1 个绘制批次。

| 单个帧槽的状态 | 几何与样式上传 | 纹理上传 |
| --- | ---: | ---: |
| 首次显示 | 63,672 字节 | 402,568 字节 |
| 悬停在 Weather 开关 | 19,391 字节 | 0 字节 |
| 静止时每帧 | 0 字节 | 0 字节 |

首次上传共 466,240 字节，较旧版整张面板的 1,239,424 字节减少 62.4%。预热后连续 32 帧的 `UI` 阶段 GPU 耗时中位数为 0.0316 ms，P95 为 0.0323 ms。计时不包含场景渲染或 CPU 字形生成。传输量与实际显存占用分开统计，每个 RGBA8 图集页的像素容量为 1,600 KB，实际分配还受设备对齐影响。

每个帧槽最多使用 256 KB 主机内存缓存画布的顶点、索引和样式数据。网格版本变化时，各缓冲分别跳过未变化的前缀和后缀，只写入中间的连续区间。放不下的流会完整上传。移除图层后，帧槽在下次使用时释放对应缓存。灯塔面板在本次测试中每帧槽占用 65,024 字节。

`SceneRenderer.LastCanvas` 提供最近提交的顶点数、索引数、绘制次数、纹理数、分项上传量和当前帧槽的 `GeometryCacheBytes`。`CanvasUploadBytes` 是累计上传字节数。打开 `ProfilePasses` 后，可从 `LastPassTimings` 查看 `UI` 阶段的计时。
