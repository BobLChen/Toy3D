# 用 C# 编写 Toy3D 渲染管线

[ProjectRenderPipeline](../../Scripts/Scene/ProjectRenderPipeline.cs) 同时供 Editor 和 Player 使用。每个 [SceneFrame](SceneFrame.cs) 用资产创建一个独立的 [RenderPipeline](RenderPipeline.cs)，释放视图时释放管线。未指定资产时使用场景默认管线。单文件三角形示例拥有独立的绘制循环。

设计参考 Unity 的 [RenderPipelineAsset.CreatePipeline](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Rendering.RenderPipelineAsset.CreatePipeline.html)、[RenderPipeline](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Rendering.RenderPipeline.html) 和 [Render Graph 通道声明](https://docs.unity3d.com/6000.0/Documentation/Manual/urp/render-graph-write-render-pass.html)。Toy3D 在本地运行 C# 和 Vulkan。图编译与逐帧命令录制分开，帧槽沿用现有围栏与交换链。

## 从项目入口开始

下面的两个方法可以直接放入项目的 `CameraPipeline` 类。第一个方法仅覆盖本视图的阴影和景深。第二个方法给场景添加全屏颜色调整。

```csharp
public override void ConfigureCamera(SceneWorld scene, ref CameraPipelineSettings settings)
{
    if (settings.Path != RenderPath.Realtime) return;
    settings.Shadows = ShadowFilter.Variance;
    settings.SetFeature(RenderFeature.DepthOfField, false);
}

public override GraphTexture RecordRenderGraph(CameraGraph graph)
{
    var source = graph.DrawScene();
    var shader = Toy3D.Shaders.ShaderVariant.Load(
        System.IO.Path.Combine(System.AppContext.BaseDirectory, "resources", "blit"));
    return graph.Blit("Cool tint", source, shader, new(0.94f, 0.97f, 1, 1));
}
```

- `ConfigureCamera` 每帧先于场景裁剪、网格流送和加速结构准备执行。可以选择 Forward、Realtime、PathTracing 三种路径。若硬件或场景不支持光追，图按可用路径记录。功能开关使用 [84 个稳定 ID](../../Scene/RenderFeature.cs)。组件保留作者设置，管线不会将覆盖值写回场景。关闭功能强制禁用，开启功能仍遵守互斥模式、组件参数和设备能力。
- [CameraGraph](CameraGraph.cs) 对每个视图布局记录一次。路径、尺寸、格式、历史回放、通道组合变化会重录。改动会影响图形状或捕获常量的自定义字段时调用 `Invalidate()`。Debug 原生热重载更新后自动重新记录。逐帧数据可通过 [RasterContext.Frame](RasterContext.cs) 获取。
- `DrawScene` 返回场景颜色。也可以用 `Clear` 从空白图开始。`Blit` 接受自定义 [单文件着色器](../../resources/blit.shader)。顶点阶段生成全屏三角形，片元阶段取第 0 组第 0 号采样器及 16 字节推送常量。每次写入都返回新版本。
- `AddRasterPass<T>` 接受强类型数据与录制委托。进入委托时已开启 Vulkan 动态渲染，输入已转换为片元只读布局。应用负责覆盖输出、绑定兼容的绘制状态以及自有设备资源的生命周期。命令缓冲和图像视图仅在本次执行中借用。不要在回调中提交队列、结束渲染或保留句柄。完整用例见 [PipelineCases.cs](../../testcase/Rendering/PipelineCases.cs)。

## 调度与内存

[实时图](RealtimePipeline.cs) 声明可见性、光照、环境、特效与成像的输入输出。前向、路径追踪、实时和历史回放均使用一张 [RenderGraph](RenderGraph.cs) 连接上传、场景、项目通道及输出。多个效果可共用一次着色。固定绑定的常驻缓存和历史由 Vulkan 后端维护，跨帧保留。通道内的多级计算仍在同一录制函数中执行局部同步。

[图编译器](CompiledCameraGraph.cs) 从最终输出回溯、剔除无用分支，按资源依赖生成执行表。临时颜色在最后一位读者结束后才能复用。每个帧槽独立分配，围栏完成后按当前图释放多余的颜色及深度附件。相机图最多支持 256 个活跃通道，GPU 诊断图显示前 64 个。`SceneRenderer.LastGraph` 提供完整执行表、转换和依赖。每个节点的 `Techniques` 列出可能使用该通道的功能，实际执行取决于场景、参数和设备能力。关闭场景中 Render Graph 选项会使用同一张图的保守同步策略，并隔离光照和水面附件。

## 复现

在工程根目录使用全新的输出目录。对照测量和逐通道查询分开执行。[实测报告](PROFILES.md) 列出每项的开关差值、帧耗时和优化。`--compare-frames` 的两个参数分别是用 `--load` 导出的参照目录和候选目录。

```powershell
dotnet run --project testcase/Rendering -c Release -- --srp
dotnet run --project testcase/Rendering -c Release -- --profile-features "$env:USERPROFILE\Documents\Codex\Toy3D-Profiles" --steady
dotnet run --project testcase/Rendering -c Release -- --load "$env:USERPROFILE\Documents\Codex\Toy3D-Frames"
dotnet run --project testcase/Rendering -c Release -- --compare-frames $reference $candidate
```

在自己的宿主中设置 `SceneRenderer.ProfilePasses = true`，下一次已完成帧的 `LastPassTimings` 会给出 CPU 录制和 GPU 时间。队列没有时间戳能力时 GPU 列为空。关闭查询后再测整帧。性能报告中的 GPU 时长按时间戳有效位与设备周期换算。`ThreadAllocatedBytes` 只统计调用线程在该通道录制期间的托管分配，不含图构建、工作线程、驱动和显存。CPU 录制不含围栏等待，端到端串行时间包含场景构建、提交和等待。

## 已完成帧的渲染图

开启 `ProfilePasses` 后，`CompletedGraphs` 和 `CompletedSubmission` 对应同一次已完成的提交。第 0 项是最终输出图，其余为分屏相机，每张图的 Timings 与 Graph.Passes 一一对应。Graph 只含只读元数据，可以长期引用。Timings 的底层缓冲区会复用，保留数据需在下一次完成前复制。关闭采集后，新完成的未采集帧返回空表。`LastGraph` 仍指最近录制的图，在异步提交时可能比已完成帧新。

`RenderPassPlan.Uses` 包含每次资源访问，连续只读操作可能不需要 Transitions。编辑器的 JSON 导出按布局对象共享元数据，graphs 中同一个 id 仅在首次出现时写出 layout。输出图复用帧顶层的 passes 前缀，长度为 layout.Passes 的数量，后面是各视图总计。各相机的逐通道时间在对应的 graphs 条目内。
