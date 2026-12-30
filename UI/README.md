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

引用 [Toy3D.UI](Toy3D.UI.csproj) 和 [Runtime](../Runtime/Toy3D.Runtime.csproj)。UI 仅依赖 Core 与 SkiaSharp。每个面板保留一个可释放的 `UiCanvas`。用稳定且唯一的字符串标识控件。控件回调修改模型并触发重绘，外部修改后调用 `Invalidate()`。下例中的 `frame` 是当前相机的 `SceneFrame`。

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

## 绘制与开销

- 只在内容、分辨率或缩放变化时将面板栅格化为预乘 RGBA8。每个在途帧独立缓存纹理。更新时上传该面板，隐藏后在各自的帧栅栏完成时释放纹理。提交前保持画布像素不变。
- [合成阶段](../Runtime/SceneRenderer.Canvas.cs) 在相机后处理结束后按加入顺序绘制，使用 [UI 着色器](../resources/ui.shader) 做线性空间混合。每层增加一个绘制调用和两个三角形。1600×900 的示例面板为 368×842，每个帧槽首次上传 1,239,424 字节，静止时复用。可用 `SceneRenderer.CanvasUploadBytes` 的差值测量传输。
- 前向和实时延迟路径提供深度遮挡。世界空间按下时，`IsCanvasPointVisible` 同步读取上次提交的一个深度值，可能等待 GPU。拖动和普通屏幕控件无需此读回。没有场景深度的管线（如路径追踪）只做投影合成。
- 在工程根目录运行 `dotnet run --project testcase/Rendering -c Debug -- --ui`。两张配图来自 [GPU 读回测试](../testcase/Rendering/UiCases.cs)，使用 NVIDIA GeForce RTX 4080、Vulkan 1.4 和 Release 构建。
