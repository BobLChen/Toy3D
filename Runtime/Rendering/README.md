# 三维绘制

从根目录运行 `dotnet run -c Release -- --demo` 可独立打开三维示例。启动参数 `--scene 路径` 支持原三角形文档与多对象场景。`--project 工程目录` 读取编译产物中的启动场景，还可以在后面加 `--scene 相对路径` 读取工程 Assets 内的场景源文件。工程在 Editor 或 AssetBuilder 构建后即可交给 Player。运行时不引用 glTF、PNG、JPEG 导入器或 Shader 编译器。

[SceneFrame](SceneFrame.cs) 从相机和对象构建与后端无关的队列。先计算世界包围盒和视锥可见性，再按 Shader、纹理、采样器、网格和子网格排列批次。模型和图像使用资源租约。拾取先检查包围盒，再求最近的三角形交点。Game 使用主相机，停用主相机时查找其他相机，空场景提供默认视角。

[IRenderDevice](SceneFrame.cs) 的 Vulkan 实现为 [SceneRenderer](../SceneRenderer.cs)。每个网格共享一份设备本地顶点和索引数据，实例流传递模型矩阵、颜色与 UV 缩放。材质支持 Shader、关键词、贴图、颜色、曝光和 UV 平铺。MeshRenderer 可单独覆盖颜色与贴图。自定义 Shader 参照 [mesh.shader](../../resources/mesh.shader) 的顶点输入、96 字节场景常量和片元采样器接口。内置组合支持 GRAYSCALE 或 BGR 与 UNLIT 叠加。

[RenderGraph](RenderGraph.cs) 编译单写入者资源依赖，计算读写状态转换和同类型临时资源的复用槽。实际绘制包含上传、前向绘制、呈现或读回。每个帧槽持有独立命令池、描述符、实例缓冲、时间戳和可复用的 D32 深度图。窗口轮换两个帧槽，共享图像通过外部信号量与合成器同步。VMA 分配图像、设备本地几何及暂存内存。缓冲切换算法时已提交的数据按围栏延迟回收，纹理在最后一次使用完成后销毁。

管线按输出格式与两个阶段的内容哈希缓存，使用设备生命周期内的 VkPipelineCache。请求的组合最多两个并行编译，`PrewarmAsync` 可在确定目标格式后显式预热。不导入未选择的组合。编译任务与传输命令录制重叠，首次绘制仍可能等待。缓存按完成序号淘汰冷管线。

`RenderStatistics` 的 GPU 时间为上一已完成帧从命令开始到结束的设备时间，不含 CPU 等待与显示。无时间戳能力时留空。BufferCapacity 统计几何、暂存、实例池、光追加速结构和采样历史的缓冲块容量。ImageBytes 统计 VMA 的深度图和纹理分配，不含交换链、合成器、驱动和测试读回目标。两项单位都是字节。

## 硬件路径追踪

在 Scene settings 启用 Path Tracing，或打开[浴室示例](../../Examples/Bathroom/README.md)。选择支持 `VK_KHR_ray_query` 的设备时，SceneFrame 除了可见队列还保留全部激活的几何，包括屏幕外的反射物和遮挡物。不支持时保留前向预览，Editor 提示 RT unavailable。路径追踪使用 [pathtrace.shader](../../resources/pathtrace.shader) 和场景材质参数，自定义前向材质代码只在前向模式执行。

[TraceGeometry](TraceGeometry.cs) 汇总世界空间三角形、材质和按发光功率加权的光源分布。[TraceScene](../Vulkan/TraceScene.cs) 通过 VMA 分配设备缓冲，先构建 BLAS，再构建引用它的单实例 TLAS。构建暂存内存在提交完成后回收。几何、变换、贴图或材质变化会重建静态场景。镜头变化只重置采样，调整分辨率复用管线和加速结构。整个场景最多使用 16 个不同的纹理与采样器组合，包含默认白纹理。

[PathTracer](../Vulkan/PathTracer.cs) 每帧每像素追踪一条路径，在 GPU 累积线性 HDR 值和亮度二阶矩。相邻帧和滤波各轮之间使用同步屏障。历史缓冲每像素 80 字节，包含累积值、法线与深度、底色和两份滤波中间结果。达到 1024 次采样后只做输出处理，静止的 Editor 停止请求新帧。调曝光、泛光和降噪可直接重用累积结果。
