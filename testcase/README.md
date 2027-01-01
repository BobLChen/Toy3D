# Toy3D 测试用例

[软团擂台](../Game/ClayClash/README.md) 用 `dotnet run --project testcase/ClayClash -c Release` 验证[同机双人输入、弹性形变、拳摔判定、回合胜负、三档 NPC 和声音混合](ClayClash/Program.cs)。追加 `-- --gpu` 检查[菜单、击退回弹、抓摔、单人挑战和结算画面](ClayClash/Pictures.cs)。

[星屿](../Game/Starfall/README.md) 的[规则测试](Starfall/Program.cs)用 `dotnet run --project testcase/Starfall -c Release` 测试四向合并、星能换位、输入、撤销、存档和音效数据。[无尽模式](Starfall/EndlessCases.cs) 覆盖百万次幂合并和存档迁移。[对战](Starfall/DuelCases.cs) 测试房间配对、双向输入和计分，[音频](Starfall/SoundCases.cs) 测试循环配乐和合并音效。追加 `-- --gpu` 读回数字、闪电和宽窄窗口的对手棋盘。单独追加 `-- --room-test` 验证[房间流程](Starfall/RoomCases.cs)，覆盖申请、拒绝、重新等待、满员和手动加入，并启动两个进程验证自动发现、房主开赛和进度同步。

[烟雨西湖](../Game/WestLake/README.md) 用 `dotnet run --project testcase/WestLake -c Release` 验证[地图、游览、建造与存档](WestLake/Program.cs)。追加 `-- --gpu` 检查[延迟渲染和经典版切换](WestLake/RenderingCases.cs)，或用 `-- --quality` 运行[画质回归](WestLake/QualityCases.cs)。三款游戏的 GPU 测试共用[离屏渲染和读回工具](RenderSupport/RenderTestTarget.cs)。

[BufferMemory](BufferMemory/BufferMemory.csproj) 集中测试 TLSF、First Fit、Linear 和 Buddy，包含原来的 Buffer 回归测试。[本机实测报告](BufferMemory/RESULTS.md) 包含分配、释放、内存占用和 GPU 读回结果。

[HotReload](HotReload/HotReload.csproj) 先递归核对 Player 和 Editor 的 MSBuild 编译项与 SDK 监听清单，再在临时目录写入 C# 源码，验证脚本模式的连续保存、原子替换、编译和激活失败恢复、增删文件、关闭时丢弃排队中的更新及旧程序集回收。运行 `dotnet run --project testcase/HotReload -c Release`，不需要 GPU。另见[编辑器测试与断点调试](../HotReload/README.md)。

[EditorTools](EditorTools/EditorToolSmokeTest.cs) 使用真实的 Editor 窗口和临时脚本目录，检查从菜单新建 C# 工具、更新按钮及回调、修改子目录中的辅助类、错误恢复、保留输入值、浮动、重新停靠和删除。运行 `dotnet run --project Editor -c Debug -- --smoke-test --tools`，需要 Vulkan 1.4 设备。

[实体调度](Core/EntityCases.cs) 用 `dotnet run --project testcase/Core -c Release -- entities` 比较 262,144 个实体逐行的串行和并行结果、线程分配、列迁移和异常恢复。为减少即时编译影响，可对编译好的测试程序设置 `DOTNET_TieredCompilation=0`。用 `dotnet run --project testcase/Rendering -c Debug -- --entities` 检查实例渲染、材质、剔除和实体拾取，可追加空目录保存图片。[Editor 测试](Editor/SceneSmokeTest.cs) 使用 `--scene (Resolve-Path Examples/Physics/Assets/Field.toy3d).Path --smoke-test`。

[常驻音频混音](Assets/MixerCases.cs) 用 `dotnet run --project testcase/Assets -c Release -- --mixer` 逐样本核对单声道和立体声、空间声像、音量、暂停、短循环与精确结束，测量 128 路常驻声音混合 512 帧的耗时和分配量。设置 `DOTNET_EnableHWIntrinsic=0` 可验证标量回退。输出在内存中检查，不打开音频设备。

[资源依赖](Assets/CatalogCases.cs) 用 `dotnet run --project testcase/Assets -c Release -- --catalog` 检查 128 层依赖上限、不同清单顺序、循环、缺失资源与并发反向查询。首次调用 `AssetCatalog.Dependents` 才构建当前清单的反向索引，返回顺序与清单一致。同一来源多次引用只返回一条。读取 `AssetRecord.Dependencies` 得到独立快照，修改依赖请用 `with` 构造新记录并重建目录。

[实时协作](Assets/LiveCases.cs) 用 `dotnet run --project testcase/Assets -c Release -- --live` 检查并发写入、过期版本、预制体根和 64 步撤销重做。[双进程测试](Editor/LiveSmoke.cs) 用下方的 `--merge-project` 生成测试工程，在两个终端将 `TOY3D_TEST_LIVE` 设为同一个新的 .toylive 绝对路径。先运行 `dotnet run --project Editor -c Release -- --project 测试工程绝对路径 --smoke-test --live-host`，文件出现后在另一个终端用 `--live-guest` 代替 `--live-host` 启动。只对新生成的测试工程运行。

[场景合并](Assets/MergeCases.cs) 用 `dotnet run --project testcase/Assets -c Release -- --merge` 检查对象和字段合并、分区预制体、冲突选择、引用校验、并发保存和撤销。用 `--merge-project 新目录` 生成 Editor 测试项目。在环境变量 `TOY3D_TEST_OUTPUT` 指向空目录时，通过 `--project 测试项目 --smoke-test` 检查冲突 UI，测试会编辑生成的场景和预制体。

[实体破碎](Assets/SolidCases.cs) 用 `dotnet run --project testcase/Assets -c Release -- --prism` 检查多材质 glTF 切割、封口、质量、PhysX 碰撞、存档与预计算。用 `dotnet run --project testcase/Rendering -c Debug -- --prism` 检查拾取、撞击、读档重建与复原，可追加空目录导出四张实机图。Editor 运行 `--scene (Resolve-Path Examples/Physics/Assets/Prism.toy3d).Path --smoke-test` 验证暂停时的破碎和复原。

[输入映射](Physics/InputCases.cs) 用 `dotnet run --project testcase/Physics -c Release -- --input` 对照四名玩家的动作值、按下与松开事件，检查连续固定步、鼠标增量清零、重复绑定、手柄断开和重新绑定，并报告 64 条和 1,024 条绑定下的分发时间与分配量。

[Physics](Physics/Program.cs) 用 `dotnet run --project testcase/Physics -c Release` 在 CPU 上运行真实 PhysX。检查刚体与碰撞体、运动学目标、连续碰撞、过滤与触发器、射线、脚本和层级、多个场景的生命周期，以及 128 个刚体连续模拟 600 步。用 `dotnet run --project testcase/Rendering -c Debug -- --physics` 验证撞击、重播、变换同步和 Vulkan 像素，末尾可追加新的空目录保存三张实机图。用 `dotnet run --project Editor -c Release -- --project (Resolve-Path Examples/Physics).Path --smoke-test` 检查 Inspector 添加组件、撤销、暂停、单步和还原。

[RenderDoc 回放](Rendering/RenderDoc.ps1) 需要 Windows、已安装的 RenderDoc Vulkan 层和 Release 构建。执行 `./testcase/Rendering/RenderDoc.ps1 新目录` 验证分屏、相机和通道分组、绘制与计算命令、缩略图及一次回放。可加 `-Player 已打包的SignalRun程序路径`。Editor 用例在环境变量 `TOY3D_TEST_RENDERDOC` 指向新 .rdc 文件时运行 `dotnet run --project Editor -c Release -- --project (Resolve-Path Examples/Relay).Path --smoke-test --renderdoc`，核对未保存分屏、同名保护和继续播放。

[网格拾取](Rendering/PickingCases.cs) 用 `dotnet run --project testcase/Rendering -c Release -- --picking` 对照逐三角形结果，测量 131,072 个三角形在顺序和打乱索引时的耗时、分配量和索引占用。每个视角默认给 [SceneFrame](../Runtime/Rendering/SceneFrame.Picking.cs) 的拾取索引留出最多 32 MB，`PickIndexBytes` 只统计实际使用的数组容量。设置 `PickIndexBudget = 0` 可释放索引并使用直接检测。首次查询、少于 256 个三角形的子网格或预算不足时也会直接检测。重复拾取会按需细分包围盒，实例共用同一网格的子网格索引。更新顶点或拓扑时须提交新的 `MeshData`，下一帧不再提交的网格会释放对应索引。

[Rendering](Rendering/Program.cs) 用 `dotnet run --project testcase/Rendering -c Debug` 检查渲染图、1,001 个对象的剔除和批处理、三角面拾取、Vulkan 浮点目标的像素、深度、纹理热更新、分配算法切换、变体预热与资源回收。[MeshStreamingCases](Rendering/MeshStreamingCases.cs) 用带外部材质的双子网格 glTF 验证按需预取、冻结、负坐标、快速折返、目录刷新、错误资源隔离和 24 份贴图的并发加载与回收。加 `-- --cpu` 只执行 CPU 检查。窗口缩放测试使用 `dotnet run -c Debug -- --demo --profile-frames 60 --exercise`。

[UiCases](Rendering/UiCases.cs) 用 `dotnet run --project testcase/Rendering -c Debug -- --ui` 测试 UI 控件、光标和焦点、裁剪、缩放、世界空间投影与深度拾取。逐项点击 84 个开关和对应诊断按钮，核对场景、相机与 Vulkan 渲染状态，再修改并恢复灯塔场景的 95 个参数控件。[UiGpuCases](Rendering/UiGpuCases.cs) 覆盖 32 位索引、字体图集增量上传、图元像素、嵌套遮罩、透明合批顺序和四种分配算法切换。用 Release 构建测量静止面板 32 帧的 GPU 耗时和悬停上传量。末尾可追加一个新目录，保存 `ui-primitives.png`、`headland-ui.png` 和 `headland-world.png`。用 `dotnet run -c Release -- --showcase --profile-frames 60 --exercise` 检查 Player 在交换链重建后继续呈现。

[SceneRenderingCases](Rendering/SceneRenderingCases.cs) 用 `dotnet run --project testcase/Rendering -c Debug -- --scene` 在没有示例资源的空场景中增加、切换和移除渲染内容。核对 84 组保存与重开、旧组件迁移、空加速结构、透明与不透明切换、地形池回收和原渲染器恢复。另以 4,098 个实例对照 CPU 和 GPU 绘制、帧内遮挡、两种相机、缓冲收缩与扩容，并在最低 Vulkan 配置重复。正交相机额外核对不同距离下的 TAA 与 TAAU 运动误差、平面深度和高度雾。Debug 构建收到校验层报告的规范错误时，用例直接失败。另用 `dotnet run --project Editor -c Release -- --demo --smoke-test` 验证实际设置入口及撤销。

[渲染图编译](Rendering/GraphCases.cs) 用 `dotnet run --project testcase/Rendering -c Release -- --graph` 检查多个读取阶段切换资源状态、连续加载并混合颜色附件，以及导入资源的执行依赖。随机生成的图使用线性首次适配算法核对槽位编号和复用依赖。额外两组宽度分别为 16 和 2,048 个槽位的压力用例报告 CPU 编译时间和托管分配量。

[PipelineCases](Rendering/PipelineCases.cs) 用 `dotnet run --project testcase/Rendering -c Debug -- --srp` 检查自定义管线、全部 84 个覆盖值、通道剔除、临时资源复用、历史回放、显式失效重录与 GPU 读回。[FeatureProfileCases](Rendering/FeatureProfileCases.cs) 用 `dotnet run --project testcase/Rendering -c Release -- --profile-features "$env:USERPROFILE\Documents\Codex\Toy3D-Profiles" --steady` 逐项测量正常成像的开关对照，输出逐帧、逐通道和汇总 CSV。每次使用新目录。省略 `--steady` 可快速检查覆盖。时间戳、回退和统计方法见 [性能报告](../Runtime/Rendering/PROFILES.md)。

[LoadCases](Rendering/LoadCases.cs) 用 `dotnet run --project testcase/Rendering -c Release -- --load` 在一个设备上连续切换 84 项功能和诊断视图，然后分别测量 720p TAA、1080p TAAU 与 1080p TAA 的 GPU 中位数、P95、调用线程分配量、缓冲池与图像容量。追加新的空目录可导出全部 84 张诊断图和三张移动镜头截图。用 `--compare-frames 参照目录 候选目录` 比较两套导出图。Render Graph 示意图随调度变化单独检查，其余按像素误差和异常像素比例判定。真实 NGX 可用时检查硬件路径，在其他设备上允许对应回退。使用 Debug 构建检查同步和生命周期，测量性能请使用 Release 构建。加 `-- --travel` 单独执行 640×360 的跨区测试。相机按模拟时间每帧前进 1 米，连续两次往返 512 米的路段，核对 2,048 帧的地形更新、加速结构、返回时的容量和帧耗时。

[VisibilityCases](Rendering/VisibilityCases.cs) 用 `dotnet run --project testcase/Rendering -c Release -- --visibility` 检查图调度、开关序列化、实际深度和间接命令。逐级读回地形投影数量，检查关闭级联时的单级路径并对照 CPU 回退。可在参数末尾附加一个新的空目录，导出诊断图。用 `dotnet run --project Editor -c Release -- --project (Resolve-Path Examples/Headland).Path --smoke-test` 验证 Inspector、撤销、缩放与播放。

[FilmCases](Rendering/FilmCases.cs) 用 `dotnet run --project testcase/Rendering -c Release -- --film` 验证 LUT 导入、曝光直方图、焦平面、成像通道、时域历史和插帧帧序。追加空目录可导出画面。另用 `--dlss` 强制检查本机 NGX 实际评估。

[ParticleCases](Rendering/ParticleCases.cs) 用 `dotnet run --project testcase/Rendering -c Release -- --particles` 检查 CPU 轨迹、GPU 状态和暂停、流体投影、密集分箱、透明乱序、遮挡和调试开关。同一命令的 [EffectCases](Rendering/EffectCases.cs) 读取拖尾几何，核对深度软化曲线、遮挡、流动场、噪声和光栅及光追阴影中的材质溶解。可追加空目录导出画面。

[OceanCases](Rendering/OceanCases.cs) 用 `dotnet run --project testcase/Rendering -c Release -- --ocean` 检查频谱共轭性、直接离散傅里叶求和、Gerstner 位移与坡度、泡沫平流与衰减、界面吸收和全反射。可追加空目录导出画面。

[AtmosphereCases](Rendering/AtmosphereCases.cs) 用 `dotnet run --project testcase/Rendering -c Release -- --atmosphere` 验证昼夜周期、暂停、天气交叉过渡、大气单次散射独立积分、多次散射稳定性、水平高度雾、均匀云层透射和云雾采样误差。可追加空目录导出画面。

[LightingCases](Rendering/LightingCases.cs) 用 `dotnet run --project testcase/Rendering -c Release -- --lighting` 核对 GPU 材质参数、网格运动、GGX 响应、天空预积分、滤波半径、光追反弹及镜头外遮挡物。可追加空目录导出调试图。没有硬件支持时跳过光追读回。[IndirectCases](Rendering/IndirectCases.cs) 随此命令验证解析墙角、发光面遮挡、去噪、材质更新、连续 66 次光追加速结构更新和释放、级联过渡与反射交点。另在最低 Vulkan 配置的独立逻辑设备上核对实际回退。

[TerrainCases](Rendering/TerrainCases.cs) 用 `dotnet run --project testcase/Rendering -c Release -- --terrain` 检查分区覆盖、粗细接缝、流送取消、导入高度页与损坏回退、植被密度、PVS 和 GPU 调试视图。额外核对快速跨区时的中间结果、折返丢弃，以及 PVS 切换前后主视图、阴影和光追的实例计数及加速结构复用。还会执行 [VegetationCases](Rendering/VegetationCases.cs)，核对远树图集、风动、两套剔除命令、地形切换和远距离网格精度。可追加空目录导出画面。

[GraphicsCases](Assets/GraphicsCases.cs) 随 Assets 组运行。覆盖 PNG/JPEG、非二次幂及单像素边长、线性和 sRGB Mip、glTF/GLB、交错数据、三种索引宽度、子网格、贴图、采样器、依赖和损坏文件。

[脚本调度](Scene/ScriptCases.cs) 用 `dotnet run --project testcase/Scene -c Release -- --scripts` 测量 16,385 个节点中 256 个脚本的稳定更新与单脚本启停，核对 `Start`、`Stop` 和 `Update` 回调中的修改、父级激活、复制和删除。新增或移除脚本后会重新收集有序列表，切换激活状态时复用已有列表。

[场景层级](Scene/HierarchyCases.cs) 用 `dotnet run --project testcase/Scene -c Release -- --hierarchy` 检查重挂、环与深度限制、复制、删除和重载。压力测试将增量维护的子节点顺序与整场景分组结果对照，并报告 8,196 个节点下的重挂与删除开销。`GameObject.Children` 提供直接子节点的只读视图，层级修改后需重新获取。

[Scene](Scene/Program.cs) 用 `dotnet run --project testcase/Scene -c Release` 验证层级变换与深度限制、跨场景引用、序列化、预制体、组件和 10,000 次固定更新，覆盖多选、操作失败回滚、合并拖动、撤销重做、暂停单步和播放还原。

## 三维编辑器与独立启动

[SceneSmokeTest](Editor/SceneSmokeTest.cs) 通过真实 Avalonia 窗口模拟检查器输入、三种手柄拖动、层级拖动和空间切换。还会检查多选、撤销、重复操作、隔离播放、暂停和单步。单独运行 `dotnet run --project Editor -c Release -- --demo --smoke-test` 即可。添加 `--test-output` 并指定一个新的空目录还会建立示例工程、应用贴图、保存、重新打开，核对编译后的场景与编辑存档。该选项保留输出，方便独立启动 Player。

```powershell
$project = Join-Path $env:USERPROFILE ("Documents/Codex/Toy3D-Scene-" + [guid]::NewGuid().ToString("N"))
dotnet run --project Editor -c Release -- --demo --smoke-test --test-output $project
dotnet run -c Release -- --project $project --profile-frames 60
```

## 运行引擎基础模块测试

[Core 测试程序](Core/Program.cs) 只需要 .NET 11 SDK。在仓库根目录运行第一条命令会执行所有测试组。第二条命令演示按组运行，支持一次选择多个组。任一断言失败时进程退出码为非零。

```powershell
dotnet run --project testcase/Core -c Release
dotnet run --project testcase/Core -c Debug -- objects reflection serialization
```

| 测试组 | 验证内容 |
| --- | --- |
| [core](Core/CoreCases.cs) | 依赖顺序、缺失与循环依赖、初始化回滚、逆序清理、固定步长与暂停、取消、主线程调度和 4,096 个并发投递 |
| [geometry](Core/GeometryCases.cs) | 变换分解与镜像缩放、视锥剔除、射线和三角形求交、不同宽高比的透视及正交投影往返 |
| [services](Core/ServiceCases.cs) | 帧内存、对象池、后台任务依赖、取消、日志过滤、断言和文件转义 |
| [objects](Core/ObjectCases.cs) | 10,000 个对象的身份、查询、隔离、释放、弱句柄失效、生命周期异常与重入 |
| [reflection](Core/ReflectionCases.cs) | 注册冲突、继承与私有字段、Inspector 排序过滤、非法声明、精确数值边界、只读、空值及引用归属 |
| [serialization](Core/SerializationCases.cs) | 标量与集合、对象图、迁移、损坏输入、读写大小限制、文件替换失败和临时文件清理 |
| [integration](Core/IntegrationCases.cs) | 驱动 2,048 个对象组成的环，加载失败回滚、反复换入、GUID 和对象实例区分、停止后释放 |

另运行 `dotnet run --project Editor -c Debug -- --smoke-test` 可验证真实 Inspector、场景读写、非法关键字回滚和 Player 文档，需 Vulkan 1.4 设备。测试生成的文件位于用户目录下的 `Documents/Codex`，路径输出到终端，用毕自动清理。

## 运行资源测试

`dotnet run --project testcase/Assets -c Release` 测试 128 次并发请求的单次加载、取消、引用释放和预算回收。临时工程覆盖同内容去重、路径越界拒绝、重命名、增量构建、损坏文件、依赖图校验、真实 Shader 包含文件变化、失败保留上一版以及文件监视。需要 PATH 中的 `glslc`。输出的分配量只统计调用线程。

[ImportCases](Assets/ImportCases.cs) 和 [ArchiveCases](Assets/ArchiveCases.cs) 覆盖 FBX 实例与材质槽、动画轨道、扩展属性与压缩数组、外部文件边界、删除源文件后重建、旧版兼容、分块校验、BC 格式与 VFS 局部读取。可按需运行以下检查。

```powershell
dotnet run --project testcase/Assets -c Release -- --imports
dotnet run --project testcase/Rendering -c Debug -- --imports
dotnet run --project testcase/Assets -c Release -- --verify-imports D:\ToyProject
```

最后一条命令遍历已导入 FBX 的工程，检查每个字段的校验和、层级、资源引用、动画轨道、蒙皮及变形数据，贴图按默认 BC 格式验收。渲染测试在源文件移除后重建目录、保存并重新加载场景，对两个材质区及 BC1 至 BC7 做 Vulkan 回读。Editor 的 `--demo --smoke-test --test-output 空目录` 可追加 `--test-import 外部模型.fbx`，使用含三角网格的模型检查导入、添加到场景、保存与重新打开。

## 运行着色器测试

[着色器测试](Shaders/Program.cs) 使用 .NET 11 SDK 和 PATH 中的 `glslc`、`spirv-val`。第一条命令无需 GPU。第二条包含全部 CPU 测试，还需要支持 Vulkan 1.4 和 RGBA32F 颜色附件的设备。Debug 构建会尝试启用 Vulkan 校验层。指定 `--gpu` 时设备不可用会导致测试失败。

```powershell
dotnet run --project testcase/Shaders -c Release
dotnet run --project testcase/Shaders -c Debug -- --gpu
```

- [语法与编译](Shaders/Program.cs) 检查关键字互斥、1,024 种组合的索引往返、超限拒绝、包含路径、条件 Pass、阶段匹配、描述符数组和编译失败后保留旧产物。
- [三角形变体](Shaders/TriangleShaderCases.cs) 重新编译 [triangle.shader](../resources/triangle.shader)，逐一对照构建产物的六种组合。核对七份独立 SPIR-V、三份阶段布局、两套属性的索引复用，以及材质默认字节、绑定和推送常量。缺失、截断和损坏测试只改动临时输出。
- [GPU 读回](Shaders/TriangleGpuCases.cs) 通过 Runtime 在横、竖两种尺寸的浮点图像上绘制。每种组合检查默认值、着色与透明度、曝光和饱和度边界、变换、隐藏及恢复。CPU 在像素中心计算颜色，跳过可能受光栅化舍入影响的三角形边缘，要求每个 RGBA 通道的绝对误差不超过 0.0015。浮点读回可以区分 `UNCLAMPED` 保留的负值和超出 1 的亮度。
- GPU 测试同时跟踪顶点和材质的 TLSF 分配。它会移除临时变体文件，检查已有管线复用、隐藏后释放、重建失败后的回收，以及文件恢复后的重试。测试退出时核对所有上传区间均已释放。

## 运行显存测试

在仓库根目录执行。第一条运行 CPU 端用例，依赖 NuGet 包中的 VMA 原生库，无需创建 Vulkan 设备。第二条包含全部 CPU 用例，另在支持 Vulkan 1.4 的设备上运行无窗口测试。

```powershell
dotnet run --project testcase/BufferMemory -c Release
dotnet run --project testcase/BufferMemory -c Release -- --gpu
```

程序在控制台输出 Markdown 表格，断言失败时返回非零退出码。性能比较请使用 Release 构建，测试项目已关闭分层编译。机器负载、CPU 频率、运行库与驱动版本都会影响读数。每项测量使用 1024 进制的 KB 和 MB。

## 分配行为

- [基础回归](BufferMemory/Program.cs) 检查中间空洞、非法对齐、重复释放、失效句柄、跨池误用、算法切换和提交序号乱序回收。Buddy 还覆盖逐级拆分与合并、相邻但不互为伙伴的空闲块、非 2 的幂容量、超大对齐和 64 位上限。
- [边界测试](BufferMemory/StressCases.cs) 逐字节覆盖 1 至 4,096 B，并增加 2 的幂附近和 1.5 倍的尺寸，最大 64 MB。每个尺寸在 1 B 至 64 KB 的 17 档对齐下都先申请 1 B，再验证两个区间的边界、对齐和互不重叠。Buddy 可以从块尾的小块开始分配。单独检查跨 4 GB 的 64 位偏移。四种算法都要能在 4 GB 区间之后分配两个连续的 64 KB 区间。另一个边界用例中，4 GB 加 1 B 的申请会让 Buddy 独占整个非 2 的幂容量的块，其他三种算法仍能使用尾部空间。这些都是虚拟区间。
- [压力测试](BufferMemory/StressCases.cs) 分为 1–256 B、257 B–4 KB、4–64 KB、64 KB–1 MB、1–16 MB、16–64 MB、跨数量级混合七组。每组跑四种释放顺序，每种使用种子 1234 至 1237。每条轨迹有 128 个槽位、16,384 次申请。每次检查对齐、边界和重叠，结束后申请整个块验证回收。
- 每种算法接收相同的尺寸、对齐和槽位序列。固定容量下，申请未满足时该槽位留空，后续轨迹不变。每八轮清空一次，栈模式每轮逆序释放。FIFO 依次替换，Random 随机替换，Holes 保留奇数槽位、重复替换偶数槽位。每种算法的压力测试共 1,835,008 次申请。表中未满足的请求包含可用空间不足、对齐、碎片及复用规则的影响。

## 耗时与内存口径

[性能测试](BufferMemory/PerformanceCases.cs) 直接调用生产代码的 `IRangeAllocator.TryAllocate` 和 `Free`，包含 C# 容器和原生调用开销。各算法重放种子 2026 预先生成的同一批请求。每批分别求出含最坏对齐填充的总长度和按 Buddy 规则取整后的总长度。取该场景所有批次的最大值，向上取整为 2 的幂，作为四种算法共用的虚拟容量。固定容量压力测试与真实 GPU 池的容量保持原值。任何一次分配失败都会终止计时。计时期间不生成随机数、不做重叠扫描、不调用 GPU。每组预热 16 批，正式测 320 批。

- 常规批次分配 512 次后全部释放。回填批次分配 512 个区间，释放偶数项，再申请 256 个区间，最后打乱剩余区间的释放顺序。七组计时合计每种算法各分配和释放 1,228,800 次。
- 计时以批次为单位，用 `Stopwatch.GetTimestamp` 的差值除以实际操作数。P50 和 P95 描述一批操作的平均耗时分布。吞吐量取分配与释放总次数除以总计时时长。热循环新增量只统计当前线程的托管分配，不能据此推断原生分配量。

[内存测试](BufferMemory/MemoryCases.cs) 单独测量 32 MB 虚拟块的分配器状态，使用 0、64、1,024、4,096 个活跃区间。分别放大到 256、256、64、16 个分配器再取平均。调用方的偏移数组预先分配，并保留到最后一个快照之后。

- 托管存活量用 [GC.GetTotalMemory](https://learn.microsoft.com/dotnet/api/system.gc.gettotalmemory) 在基线、填充后和全部释放后三个阶段分别执行完整 GC，再按堆大小差值估算。托管累计新增量来自 `GC.GetAllocatedBytesForCurrentThread`，包含创建、填充和释放期间已经废弃的旧数组。
- TLSF 和 Linear 的原生占用取 [Windows HeapSummary](https://learn.microsoft.com/windows/win32/api/heapapi/nf-heapapi-heapsummary) 的默认进程堆已分配字节差值。它包含运行库开销，也可能受同进程其他原生分配影响。报告列出销毁后相对基线的差值，供判断噪声。系统不支持该接口时以“—”标注缺失值。First Fit 和 Buddy 只使用托管容器。
- [VMA 3.4.0 虚拟块源码](https://github.com/GPUOpen-LibrariesAndSDKs/VulkanMemoryAllocator/blob/v3.4.0/include/vk_mem_alloc.h#L9555-L9572) 为内部元数据分配器传入空回调。只统计虚拟块创建回调会漏掉增长的内部存储。
- 释放后保留量在全部区间归还、分配器仍存活时采样。容器和内部元数据池可保留容量供复用。平均每区间包含分配器固定成本。以上数据均不包含 Buffer 内容、设备内存和 `BufferPool` 的提交回收队列。
- Buddy 取整测试复用相同的尺寸和对齐序列。`ReservedBytes` 记录当前分配实际预留的字节数，额外占用率为（预留量 − 请求量）÷ 请求量。该开销占用 Buffer 内的空间，与 CPU 元数据分开统计。

## GPU 验证

[设备内存测试](BufferMemory/GpuPoolCases.cs) 为每种算法单独创建 VMA 分配器和 2 MB 一块的设备 Buffer 池，128 轮共分配并释放 163,840 个真实区间。每轮有一个整块请求，其余尺寸随机覆盖 1 B 至 256 KB 的多个数量级。每轮完整填充一次，再隔项释放、回填三次。分别记录各次填充后的用户有效字节、[VMA 分配字节和底层设备内存块字节](https://gpuopen-librariesandsdks.github.io/VulkanMemoryAllocator/html/statistics.html)。采样局限于该 VMA 实例，不能用于推断整张显卡的驻留量。

[GPU 复制测试](BufferMemory/GpuCopy.cs) 在同一次提交里复制四种算法各 256 个区间，共 1,024 个区间，尺寸从 4 B 到 256 KB。切换策略后检查未完成的区间仍被保留，等待 Fence，再逐字节核对每次读回。
