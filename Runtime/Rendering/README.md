# 三维绘制

从根目录运行 `dotnet run -c Release -- --demo` 可独立打开三维示例。启动参数 `--scene 路径` 支持原三角形文档与多对象场景。`--project 工程目录` 读取编译产物中的启动场景，还可以在后面加 `--scene 相对路径` 读取工程 Assets 内的场景源文件。工程在 Editor 或 AssetBuilder 构建后即可交给 Player。运行时不引用 glTF、PNG、JPEG 导入器或 Shader 编译器。

[SceneFrame](SceneFrame.cs) 从相机和对象构建与后端无关的队列。先计算世界包围盒和视锥可见性，再按 Shader、纹理、采样器、网格和子网格排列批次。模型和图像使用资源租约。拾取先检查包围盒，再求最近的三角形交点。Game 使用主相机，停用主相机时查找其他相机，空场景提供默认视角。

[IRenderDevice](SceneFrame.cs) 的 Vulkan 实现为 [SceneRenderer](../SceneRenderer.cs)。每个网格共享一份设备本地顶点和索引数据，实例流传递模型矩阵、颜色与 UV 缩放。材质支持 Shader、关键词、贴图、颜色、曝光和 UV 平铺。MeshRenderer 可单独覆盖颜色与贴图。自定义 Shader 参照 [mesh.shader](../../resources/mesh.shader) 的顶点输入、96 字节场景常量和片元采样器接口。内置组合支持 GRAYSCALE 或 BGR 与 UNLIT 叠加。

[可编程渲染管线](SRP.md) 使用 [RenderGraph](RenderGraph.cs) 编译单写入者资源依赖，计算读写状态转换和同类型临时资源的复用槽。同一相机图连接上传、场景绘制、自定义通道与呈现或读回。逐项开销和比较方法见 [84 项性能报告](PROFILES.md)。每个帧槽持有独立命令池、描述符、实例缓冲、时间戳和可复用的 D32 深度图。窗口轮换两个帧槽，共享图像通过外部信号量与合成器同步。VMA 分配图像、设备本地几何及暂存内存。缓冲切换算法时已提交的数据按围栏延迟回收，纹理在最后一次使用完成后销毁。

管线按输出格式与两个阶段的内容哈希缓存，使用设备生命周期内的 VkPipelineCache。请求的组合最多两个并行编译，`PrewarmAsync` 可在确定目标格式后显式预热。不导入未选择的组合。编译任务与传输命令录制重叠，首次绘制仍可能等待。缓存按完成序号淘汰冷管线。

`RenderStatistics` 的 GPU 时间为上一已完成帧从命令开始到结束的设备时间，不含 CPU 等待与显示。无时间戳能力时留空。BufferCapacity 统计几何、暂存、实例池、光追加速结构和采样历史的缓冲块容量。ImageBytes 统计 VMA 的深度图和纹理分配，不含交换链、合成器、驱动和测试读回目标。两项单位都是字节。

## 硬件路径追踪

在 Scene settings 启用 Path Tracing，或打开[浴室示例](../../Examples/Bathroom/README.md)。选择支持 `VK_KHR_ray_query` 的设备时，SceneFrame 除了可见队列还保留全部激活的几何，包括屏幕外的反射物和遮挡物。不支持时保留前向预览，Editor 提示 RT unavailable。路径追踪使用 [pathtrace.shader](../../resources/pathtrace.shader) 和场景材质参数，自定义前向材质代码只在前向模式执行。

[TraceGeometry](TraceGeometry.cs) 汇总世界空间三角形、材质和按发光功率加权的光源分布。[TraceScene](../Vulkan/TraceScene.cs) 通过 VMA 分配设备缓冲，先构建 BLAS，再构建引用它的单实例 TLAS。构建暂存内存在提交完成后回收。几何、变换、贴图或材质变化会重建静态场景。镜头变化只重置采样，调整分辨率复用管线和加速结构。整个场景最多使用 16 个不同的纹理与采样器组合，包含默认白纹理。

[PathTracer](../Vulkan/PathTracer.cs) 每帧每像素追踪一条路径，在 GPU 累积线性 HDR 值和亮度二阶矩。相邻帧和滤波各轮之间使用同步屏障。历史缓冲每像素 80 字节，包含累积值、法线与深度、底色和两份滤波中间结果。达到 1024 次采样后只做输出处理，静止的 Editor 停止请求新帧。调曝光、泛光和降噪可直接重用累积结果。

## 海岬渲染路径

[Windward Headland](../../Examples/Headland/README.md) 在场景中启用 [Coast 组件](../../Scene/Coast.cs)。[CameraGraph](RealtimePipeline.cs) 声明资源依赖，[图编译器](CompiledCameraGraph.cs) 生成执行计划，[Vulkan 后端](../Vulkan/CoastRenderer.Passes.cs) 录制场景上传、几何展开、材质页烘焙、剔除、级联阴影、G-buffer、Hi-Z、天空、光线查询、延迟光照、屏幕空间效果、海面、大气、透明物体、流体、粒子、重建、曝光、泛光和合成。各通道由同一图形与计算队列执行，跨通道用同步屏障保护。阴影与天空使用独立分辨率。分辨率、输出格式或分配策略变更会重建视图资源。

### 在普通场景中启用

在 Hierarchy 里点场景名取消选择，在 Inspector 的 Rendering 下点击 **Add real-time rendering**。已有组件时用 **Open rendering controls** 定位。也可以在一个节点上手动添加 Coast。入口会复用现有的 Coast Lighting、Coast Film 和 Sun And Sky，缺少时补上。这个操作可以撤销。启用的 Coast 优先于 Scene settings 中的 Path Tracing。禁用该组件可回到原渲染器。

新建组件默认关闭 Terrain 和 Beacon。普通网格、光照和后处理无需海岛资源即可使用。开启 Terrain 可以生成连续山地，或读取下文的高度页。Beacon 会添加灯塔及灯光，和 Terrain 同时使用会恢复海岬地形。水面、烟雾和火星分别由 Ocean 和 Coast Effects 组件控制。Spray Center 是 XZ 平面上的喷溅中心，Spray Radius 以米为单位。旧版场景在读取时迁移到组件版本 2，保留原有内容和自定义参数。

### 渲染功能检查

[实施与验收](PLAN.md) 按技术记录证据。选择带 Coast 的节点，在 Inspector 的 Rendering 中用左侧开关控制功能。每行的 Debug 切换对应视图，Exit debug 返回主画面。可以通过 `Coast.SetFeature(RenderFeature.HiZ, false)` 单独关闭功能，`Coast.DebugFeature` 选择诊断项目。禁用列表和调试视图随场景保存。旧场景的空列表保留原始配置。

[RenderGraph](RenderGraph.cs) 从最终显示输出反向收集依赖，按所需计算、光栅和传输阶段同步。关闭 Render Graph 优化后同一张图使用完整屏障并保留独立的照明和水面图。启用渲染图且无需光追时，两者在不同阶段使用同一张图。VSM 关闭时只保留 1×1 描述符占位图。更改共享图像绑定前等待使用中的帧槽。

| 视图 | 解读 |
| --- | --- |
| Render Graph | 行依赖青色列，顺序见通道记录。对角线绿色为图形、蓝色为计算、橙色为传输，固定顺序用灰色 |
| Deferred | 左上为底色，右上为法线，左下为粗糙度和金属度，右下为速度和深度。关闭延迟光照后，片元直接着色，左上显示光照结果，太阳阴影用光栅回退 |
| GPU driven | 对数长度代表各批次实例数。纯网格场景四行依次为总数、可见、视锥外和遮挡。带地形时前 6 行为相机，再 6 行为阴影，随后是远地形与普通网格。蓝色表示 GPU，橙色表示 CPU。关闭后 CPU 构建列表并直接绘制，跳过依赖 GPU 间接命令的遮挡剔除 |
| Hi-Z | Depth Mip 选择层级。关闭后显示原始深度，剔除只对不超过 8×8 的像素区域逐点测试 |
| Frustum / Occlusion | 相机周围 256 米俯视图，白色表示相机，绿色为保留，红色为视锥外，橙色为被遮挡。每米显示优先级最高的结果 |
| Mesh Shader / VRS | 绿色表示实际走 Mesh Shader 的草簇或 2×2 着色的远地形。设备能力不足时回到顶点着色或正常着色率 |

### 世界和绘制

- [CoastTerrain](CoastTerrain.cs) 以 16 米区块开始，围绕相机维护 7 层 Geometry Clipmap。内层 8×8 页，外层每圈 48 页，最多 352 页。每页存 33×33 个高度、梯度和材质混合样本。重复边界和侧边裙带遮挡 LOD 裂缝。细页接边采用粗页的分段线性高度，交点优先使用同层已导入的高度值。消除接缝时不修改渲染线程正在使用的缓存。在 XZ 平面每 128 米移动浮动原点。相机、网格、光追加速输入和级联阴影在平移后计算，CPU 世界坐标仍为单精度，无法恢复输入时已丢失的精度。
- [CoastVisibility](CoastVisibility.cs) 按物体类别为主视图和阴影划分索引区，过渡中的松树可以同时写入两个绘制组。地形实例及索引根据首帧驻留量按 2 的幂分配，至少容纳 512 个实例。超出容量立即增长，连续 120 帧用量不超过四分之一后收缩。GPU 剔除后用 352 位掩码分别恢复近景和远景地形块的原始顺序。相邻地形块边缘深度相同时，GPU 和 CPU 按相同顺序提交，避免静止画面闪动。
- [TerrainLayout](TerrainLayout.cs) 按左闭右开区间查询世界区块。禁用 Geometry Clipmap 时改用距离自适应四叉树。禁用 Terrain LOD 时仅保留固定分辨率的 8×8 近区。禁用 World Partition 会整批替换区域，禁用 World Streaming 会固定当前区域。
- 首次加载同步生成完整地形。此后每次移动以一个后台批次准备缺页，最多 8 个并行任务。如果相机连续向前移动，只有与目标相邻、比现有驻留区更近且内容和布局兼容的中间批次可以先提交。随即补齐目标区域。折返、远距离跳转或更换数据源时取消失效批次。新数据就绪前渲染上一批完整页面。最多同时存在一批驻留数据和一批待提交数据，每批上限 352 页。瞬移后可能短暂看到旧地形。加速结构重建与上传仍在渲染线程执行。
- 虚拟纹理按层级和世界区块查询环形页表。物理页槽可重用，移动时只上传新页和接缝有变化的页。CPU 和 GPU 各自生成可见页位图，完成后通过 VisiblePages 查看主视图使用量。关闭虚拟纹理后直接使用物理页号。[bake.comp.glsl](../../resources/coast/bake.comp.glsl) 在 GPU 运行时为新页合成草地和小径。关闭 Runtime Virtual Texture 时片元直接计算材质，重新开启后全量重烘焙一次。当前用途是地形高度与材质，数据存储在分页缓冲区中。没有通用磁盘纹理反馈、缺页中断或硬件稀疏驻留。
- PCG 根据种子、坡度和高度放置松树、草簇和岩石。[BeaconMesh](BeaconMesh.cs) 生成灯塔、房屋和围栏。PVS 对 8 米观察格和整个物体包围盒之间的截面逐块检查，只有截面全部位于地形之下时才排除该区块。缓存最多 64 个观察格。PVS 只影响主视图，保留阴影和光线查询所需的潜在遮挡物。只改变观察格时可直接更新可见性，无需重建光追加速结构。树和草独立控制密度。近树在 47 至 59 米之间与远树进行互补覆盖过渡，树冠和草叶向运动矢量提供风致位移。[远树图集](../../resources/coast/impostor.comp.glsl) 以实际的松树几何烘焙 8 个方向，每个方向 48×96，保存法线、树干标记、明暗和覆盖率。绘制时双线性采样相邻方向。阴影使用光源方向。接近垂直视线时逐渐回到几何松树。
- [cull.comp.glsl](../../resources/coast/cull.comp.glsl) 做视锥剔除、当前帧 Hi-Z 遮挡测试和远树 LOD 选择，生成间接绘制命令。先绘制地形、建筑和占据较大视角的场景物体，按覆盖区域的最大深度剔除细节，再补画并重建最终深度链。[深度金字塔](../../resources/coast/hiz.comp.glsl) 每个工作组连续归约最多四级。近树使用几何，远树使用相机朝向的 Billboard Impostor。关闭 Billboard 后卡片朝向固定，关闭 Impostor 改用几何。支持时地形第 2 级起使用 2×2 VRS，草地走 [Mesh Shader](../../resources/coast/meadow.mesh.glsl)。普通顶点路径复用相同的生成函数。
- [普通网格间接绘制](../Vulkan/CoastRenderer.Meshes.cs) 复用已排序的阴影候选批次。GPU 使用包围盒对候选进行视锥测试，并按批次将可见实例写入紧凑的顶点流。大物体先写深度，第二次剔除后每批通过 vkCmdDrawIndexedIndirect 绘制细节。两轮间同步顶点读取和计算写入，首实例始终为零。CPU 仍准备候选、材质、索引和阴影提交。缓冲容量按需增长，连续 120 帧不超过四分之一时收缩。超出设备存储范围或派发上限时该帧改用 CPU 绘制。透明合成与阴影单独提交。
- Editor 新增的网格使用 [CoastObject](../../resources/coastObject.shader)，复用网格、实例、贴图和采样器，进入级联阴影和 G-buffer。实例携带材质粗糙度、金属标志、自发光与上次构建的变换。相机外仍可能投影的网格保留在阴影批次中。自发光材质采用无光照路径，透明度使用裁剪。[表面着色器节点图](../../Editor/Studio/README.md#着色器节点图) 支持实时前向、延迟、阴影和透明绘制。手写的自定义前向 Shader 在普通三维场景执行。程序化地形、树和草通过组件调节，不单独创建层级节点。

### 普通网格流送

在 Mesh Renderer 勾选 **Stream With World** 即可随相机加载和释放网格，无需启用地形。未勾选的节点沿用原来的加载策略。流送只控制模型、贴图和绘制，场景节点、脚本与模拟保持活动。

[MeshStreaming](MeshStreaming.cs) 以节点世界坐标的 XZ 轴心归入网格，Mesh Cell Size 是格宽，Mesh Distance 是相机到格子最近点的激活半径，默认分别为 32 米和 256 米。关闭 World Partition 后按轴心距离计算。大建筑应按区域分块，或取消流送以保留跨区投影。关闭 World Streaming 固定观察位置。World Partition 视图给格子分色，World Streaming 显示驻留、冻结和始终加载的网格。状态栏列出网格、资源、加载中与失败的数量。

激活范围外多预取一格，Mesh Prefetch MB 控制这圈资源的未压缩文件字节预算，设为 0 关闭预取。激活范围内的资源不受该值限制。每个 SceneFrame 最多同时等待 8 条加载请求，预取只占用前 4 个名额。后台解码模型和实际选中子网格需要的外部贴图。失效请求即使已开始解码也不会进入新队列。失败记录留到离开区域或资源目录重载。所有租约释放后，资源是否继续留在 CPU 缓存由项目 CacheMB 决定。新资源的 Vulkan 上传和光追拓扑变更仍可能引起帧耗时升高。

自定义宿主在 `SceneFrame.StreamStatus.Loading` 为真时继续构建和渲染下一帧。Editor 和 Player 已接入。重复提交同一份静态队列不会接收新模型。

### 导入高度图

在工程的 `Assets/Terrain/{level}/{x}_{z}.r32` 放置高度页，如 `Assets/Terrain/0/-1_0.r32`。由现有 AssetBuilder 作为二进制资产构建。每页按 Z 行、X 列存放 33×33 个小端单精度浮点数，含两侧边界，无文件头，单位为米。第 0 级覆盖 16 米，第 6 级覆盖 1024 米。高度必须有限且绝对值不超过 32000。交界处以粗页为准。同层的重复边界建议采用相同数据。

有资源的区块优先使用工程高度。缺少资源时生成默认地形。损坏数据按页回退并输出数量。关闭 Procedural Generation 后缺失高度为零，关闭 Heightmap 后忽略所有高度输入。PCG 控制随地形生成的树、草和岩石。Editor 的 World & terrain 和 Vegetation 分组提供相应视图，蓝色表示导入的高度页，绿色表示生成的高度页。

### 光照和海洋

- 线性 HDR 采用 GGX、相关 Smith 遮蔽和 Schlick 菲涅耳。[IBL](../../resources/coast/prefilter.comp.glsl) 将 256×128 天空、余弦漫反射积分、五档粗糙度的镜面预过滤和 64×64 双通道 BRDF 积分表放在 256×320 的 RGBA16F 图集内。天空条件变化时更新光照，积分表在视图创建后只算一次。环境经度接缝使用环绕过滤。
- [CSM](../../resources/coast/shadow.glsl) 用 3072×1024 深度图集，以 24、90、380 米为各级半径。投影对齐纹素，在每级外缘平滑过渡。关闭级联后保留最远级。[GPU 剔除](../../resources/coast/cull.comp.glsl) 与 [CPU 回退](CoastVisibility.cs) 均按光空间包围球标记覆盖的级联。候选索引低 16 位为物体编号，高 16 位存放拒绝掩码。每个地形页只有一个地形实例，GPU 在同一块间接缓冲内单独排列每级要绘制的地形，诊断图仍按去重后的候选总数显示。Shadows 组选择 PCF、PCSS、VSM 或光追，取消当前选择后使用硬阴影。PCF 的 Filter Radius 以纹素为单位，PCSS 和光追的 Sun Radius 控制太阳角半径。VSM 使用中心化深度的一阶与二阶矩，各级独立过滤。
- [屏幕空间采样](../../resources/coast/indirect.comp.glsl) 按米计算半径。SSAO 计算近邻遮挡，HBAO 积分双向地平线上升角，GTAO 积分法线投影切片的可见弧。SSGI 根据两端法线、屏幕边界和连线深度拒绝贡献，和光追间接光在远处交接。[双边滤波](../../resources/coast/screen.comp.glsl) 复用稍后存放雾的 RGBA16F 图像。SSR 检查深度、厚度及命中法线，向边界与粗糙表面衰减。屏外信息仍依赖环境光。
- 在 Materials & light、Shadows 和 Ambient occlusion 分组选择 Debug 可临时预览一种方法。SSGI 视图用 log₂(1 + 32 × 辐亮度) 显示暗部。SSR 的水面青色表示命中置信度。光追视图红、绿、蓝分别表示太阳遮挡、环境遮挡与间接光。
- [混合光追](../Vulkan/CoastRenderer.Rays.cs) 按需构建 BLAS/TLAS，计算着色器复用地形和植物顶点生成逻辑。光追包含近两级地形、岩石、近树、灯塔和场景网格。草叶、远树卡片和海面不进入加速结构，透明裁剪使用不透明近似。[rayQuery](../../resources/coast/rays.comp.glsl) 计算近场太阳阴影、半径和每像素采样数（1 至 32）可调的 RTAO 和 1 至 4 次余弦加权漫反射。70 至 84 米的阴影逐渐回到级联图，90 至 110 米衰减光追间接光和遮蔽。分区内容、网格或子网格变化会等待在途帧并重新创建，快速飞行可能出现耗时尖峰。仅变换变化时复用 BLAS 与 TLAS，分批上传变动的顶点并执行原地更新。为限制持续形变的层次退化，每第 64 次更新在同一缓冲区内重新构建。有场景网格时会保留更新所需的暂存区。Coast Lighting 中的 Denoise Indirect 控制基于深度和法线的联合双边滤波，可在 GI、SSGI 和 AO 视图中检查原始信号。Reflection Thickness 控制 SSR 的命中容差。最低 Vulkan 配置没有启用光追或 NGX 扩展时，阴影和遮蔽分别回退到 PCSS 和 GTAO，DLSS 按 TAAU、空间放大的顺序回退。
- [天空](../../resources/coast/sky.comp.glsl) 对半径 6,360 公里的球体及 80 公里大气层求交，视线与阳光路径分别用 32 和 12 步非均匀积分。Rayleigh 与 Mie 可独立启用。Multiple Scattering 将太阳天顶角与海拔映射到 32×32 查找表，用 32 方向积分估计一次散射和反照率，以各向同性近似求更高阶散射。修改气溶胶浓度或散射开关后重算，沿用环境图空余区域。漫反射先按立体角把整张天空归并为 64×32 个区域，再做余弦加权积分。
- [大气](../../resources/coast/atmosphere.comp.glsl) 在 640 至 1,050 米层内采样云。[低频格点](../../resources/coast/lattice.comp.glsl) 在云、噪声与步进均启用且存在云量时才占用额外的 512 KB。格点范围外按原公式计算。用剩余噪声幅度上界跳过空区，沿光源方向采样消光计算自遮挡。云、雾独立调整 4 至 96 步并可提前结束。高度雾使用指数分布解析积分。关闭 Ray Marching 保留解析天空近似和高度雾。使用 GPU 读回与独立积分比对的方法见[大气测试](../../testcase/Rendering/AtmosphereCases.cs)。
- `SunAndSky.SunAt` 接受经过秒数和循环开关。Day Length Seconds 表示完整一日的模拟用时，零表示固定时刻。方向在午夜连续，Hour 是初始小时。直接设置 Weather 和 Intensity 立即切换天气。脚本调用 `sky.ChangeWeather(Weather.Snow, 0.8f, 5, coast.Elapsed)` 用五秒过渡到八成降雪。降雨和降雪的权重在模拟时钟上插值，暂停时保持不变。中途改变目标时从当前混合值重新过渡。保存的场景包含目标天气和强度，运行中的过渡进度仅在内存中保留。
- [海洋](../../resources/coast/fft.comp.glsl) 在 48 米周期域迭代 Phillips 频谱，使用两趟 128 点逆 FFT，每趟归一化。频谱和 Gerstner 波可独立关闭。[Gerstner 波](../../resources/coast/waves.glsl) 用 Newton 法求水平位移的逆映射，从雅可比矩阵计算坡度，总陡度限制在 0.9。[泡沫](../../resources/coast/foam.comp.glsl) 采用 128×128 双缓冲场，依据波峰和坡度注入，沿风和梯度反向追踪并按半衰期衰减。时间倒退或跳过超过 0.5 秒时重新初始化。周期域用平滑重叠处理短波接缝。场数据占 512 KB，另有 256 KB 用于频域和波高。
- [水面通道](../../resources/coast/ocean.comp.glsl) 用波高与斜率修正水面交点，分通道吸收系数以每米计。非偏振菲涅耳方程处理水下临界角和全反射。调试图的红绿蓝分别表示界面反射、绿通道透射率和界面折射权重。屏外反射回退到天空或深水散射。近水平视角下，有限次数求交可能漏掉多个交点中的最近一点。

### 特效和时域重建

- [CPU 粒子](CoastParticles.cs) 支持配置发射器位置、数量（最多 128）、条带宽度和轨迹寿命。[轨迹](ParticleTrail.cs) 保存最多 9 个世界位置，按时间和距离更新，跳跃超过 3 米时断开。[带状几何](../../resources/coast/ribbon.glsl) 以共用端点构成每段的两个三角形，在计算着色器内投影并做透视校正的 UV 插值。
- [GPU 粒子](../../resources/coast/emit.comp.glsl) 容纳 1,024 个浪花和 7,168 个降水粒子。计算模拟关闭时按当前时刻解析求解。16 帧图集支持空间和帧间插值。64×64 流动贴图和 16³ 周期向量场分别用于平面流动和三维速度采样。[烟雾](../../resources/coast/fluid.comp.glsl) 使用 128×128 网格平流速度、密度和温度，32 次 Jacobi 迭代求压力，每轮调度在带边界的共享网格上完成四次迭代，最后投影速度并封闭边界。
- [透明合成](../../resources/coast/particles.comp.glsl) 使用 16×16 像素分箱，每格 298 个 32 位字，含两级位图和计数。首次出现粒子任务时分配分箱。空闲帧跳过清零和位图读取，仍合成透明物体与烟雾，连续空闲 120 帧后收回分箱空间。9,216 个候选图元全部可寻址，按稳定 ID 遍历。用逐像素的带状几何深度与 D32 重建的场景距离软化交界，保留更近的水面。场景材质勾选 Transparent 可加入加权混合 OIT，与粒子和烟雾合成。网格通过深度检查，复用已消费完的水面和反照率附件累加颜色、权重与光学厚度，不写入不透明深度。关闭 OIT 后改用普通预乘透明混合。加权混合是近似解，无法重现多层折射，透明材质暂不参与光追和阴影。
- 材质上的 Dissolve 在不透明、透明和光栅阴影中共用世界空间遮罩。Coast Effects 的 Dissolve 用于灯塔。光线查询对这些遮罩使用候选命中测试，可剔除已消失的表面。每个实例用 32 字节记录颜色、溶解、自发光和金属度，位于顶点缓冲尾部。只改这些数值时更新材质表并清空时域历史，加速结构无需更新。Distortion Source 是世界坐标，Distortion Radius 以米为单位，前景遮挡时不扭曲。Noise Frequency 调整溶解、热扰动和烟雾细节噪声，使用场景种子。Flow Speed 为双相平流的每秒周期数，负值反向。
- [TAA/TAAU](../../resources/coast/temporal.comp.glsl) 使用 Halton 抖动、邻域最近表面的运动矢量、深度拒绝、YCoCg 方差裁剪和双历史缓冲。TAA 维持显示分辨率，TAAU 和 [DLSS 超分辨率](../../Tools/Dlss/README.md) 采用 Scale。NGX 不可用时回退到 TAAU，若 TAAU 被禁用则仅作空间重采样。正交相机按屏幕像素平移采样位置，各处沿平行射线采样。水面、雾和粒子遮挡使用对应像素在相机平面上的起点。切换视图、相机跳跃、流送网格集合变化、投影改变或时间倒退会重置历史。
- [插帧](../../resources/coast/interpolate.glsl) 重投影相邻两个 HDR 帧，利用深度和局部搜索合成中间帧。先显示中间帧，下次呈现输出后一真实帧。增加一次呈现延迟，不增加模拟频率。快速转动、透明物体和反射附近仍可能有残影。此处采用引擎内插值，NGX 仅用于超分辨率。
- [曝光](../../resources/coast/exposure.comp.glsl) 在 64×64 个样点上统计 256 档亮度，剔除两端各 82 个样点，再按对数均值和模拟时长调整。曝光速度单位为每秒。重建后在曝光通道为光晕计算一次 3×3 光源可见性，合成时所有像素共享结果。泛光采用软阈值、四级降采样与帐篷滤波重建。[合成](../../resources/coast/post.glsl) 包含焦平面景深、速度模糊、径向色差、局部极值限制锐化、光晕、暗角、色调映射、调色、颗粒、sRGB 抖动与法线及深度描边。HDR 指内部线性浮点渲染，最终输出为 SDR。
- [LUT](ColorLut.cs) 将标准三维 `.cube` 文件放入工程 Assets 下并构建资源，在 CoastFilm 的 Lut Path 中填写相对 Assets 的目录项名称。支持红色变化最快、边长 2 至 65 的三维表及 DOMAIN_MIN 和 DOMAIN_MAX，文件上限 16 MB。加载时重采样到 17³，按 Lut Strength 混合。留空时根据 Lift 和 Gain 生成。无效资源会输出诊断并回退到 Lift 和 Gain。
- `RenderStatistics` 的场景实例、剔除和三角形计数从已完成帧的间接命令读回，统计主视图提交量。VMA 容量包括分页、特效、历史和加速结构，未计入驱动或 NGX 内部资源。
