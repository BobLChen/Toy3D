# PC 3D 引擎功能对照

按开工时的 main 分支 `9833f95` 盘点。对照 [Unity 6 手册](https://docs.unity3d.com/6000.0/Documentation/Manual/UnityManual.html)、[Unreal Engine](https://dev.epicgames.com/documentation/en-us/unreal-engine/understanding-the-basics-of-unreal-engine) 和 [Godot 功能列表](https://docs.godotengine.org/en/stable/about/list_of_features.html)。同一类功能按项目里能实际操作的范围记录。当前验证目标是 Windows x64、Vulkan 1.4，其他桌面系统另行验证。

| 模块与参照 | 起点 | 已补能力与边界 |
| --- | --- | --- |
| 引擎核心、资源 | C# 模块、固定步长、反射序列化、GUID、增量导入、资源租约 | [C# 游戏脚本](Scripts/Gameplay/README.md)、第三人称相机、发布包预制体与材质实例、场景切换、[分区预制体流送](Scene/SceneStreaming.cs)、初始化失败回退、存档槽、指定版本迁移与 PC 偏好设置。支持[多人分区编辑和三方合并](Editor/Studio/README.md#多人分区编辑和合并)，支持[批量实体与并行任务](Core/README.md#批量实体与并行任务)和[实体渲染](#实体渲染)，支持[共享目录实时协作](Editor/Studio/README.md#实时协作) |
| 图形、UI | [Vulkan 渲染](Runtime/Rendering/PLAN.md)、Shader 变体、GPU 缓冲区分配、运行时 UI、Avalonia 编辑器 | 点光、聚光、[局部光阴影](#局部光与特效)、网格粒子、[GPU 粒子模拟](#gpu-粒子模拟)、[粒子节点图](Editor/Studio/README.md#粒子节点图)、[材质贴图节点图](Editor/Studio/README.md#材质贴图节点图)、[逐帧渲染图检查](Editor/Studio/README.md#渲染图检查)。支持[表面着色器节点图](#表面着色器节点图)和 [RenderDoc 逐绘制检查与回放](Editor/Studio/README.md#renderdoc-抓帧与回放) |
| [PhysX 物理](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Physics.html) | 单碰撞体、刚体、接触、触发、最近射线 | 多命中、重叠、扫掠、胶囊角色、五种关节、网格碰撞、四轮车、[布料自碰撞](Scene/Physics/Cloth.SelfCollision.cs)、[布料撕裂](Scene/Physics/Cloth.Tearing.cs)、[导入网格布料](Examples/Physics/README.md#导入网格布料)、[风吹布料与分级破碎](Examples/Physics/README.md#布料和破碎)。对照 [UE 物理](https://dev.epicgames.com/documentation/en-us/unreal-engine/physics-in-unreal-engine)，已支持[封闭实体切割与破碎](Examples/Physics/README.md#实体网格破碎)，每个切面需要一条简单闭合轮廓，碎片采用凸包碰撞 |
| 动画 | FBX 曲线、蒙皮、变形资产读取 | FBX 变换和 .anim 播放、事件、过渡、[GPU 和 CPU 蒙皮](Runtime/SceneRenderer.Skinning.cs)、渐进形态动画、双骨骼 IK、Editor 拖动、[一维混合树](Scene/AnimationPlayer.Blend.cs)、[二维混合空间](Scene/BlendSpace2D.cs)、[骨骼动画重定向](Tools/AssetBuilder/AnimationRetargeter.cs)。支持[足底贴地和锁定](Scene/TwoBoneIK.Foot.cs)、[全身 IK](#全身-ik)、[动作匹配和姿态搜索](#动作匹配)。目前每个播放器在首次播放时构建索引 |
| [音频](https://dev.epicgames.com/documentation/en-us/unreal-engine/audio-in-unreal-engine) | FBX 媒体元数据 | [多声道 WAV](Assets/AudioClip.cs)、48 kHz 立体声和 [5.1 / 7.1 / 7.1.4 环绕声](#环绕声)、四总线、声像、衰减、变调、Windows 输出、分块播放、混响、物理遮挡、可选 Opus 压缩、异步流式解码、[独立混音线程](Scene/WaveDevice.cs)、设备选择和重连。支持[耳机 HRTF](#耳机空间音频)和四个顶部声道 |
| [输入](https://docs.unity3d.com/Packages/com.unity.inputsystem@1.14/manual/Actions.html) | 样例硬编码按键 | 四套本地动作映射、独立手柄轴与按键、[游戏内改键](#游戏内改键)、Game 视图键鼠、[本地分屏](#本地分屏)。手柄仍需实机回归 |
| [AI](https://dev.epicgames.com/documentation/en-us/unreal-engine/artificial-intelligence-in-unreal-engine) | 无通用导航 | PhysX 多层网格 A*、[Recast 多边形导航](#多边形导航)、局部避让、视野、听觉、巡逻、追踪、C# 行为树、可视化编排、逐节点执行状态、[共享黑板](Scene/Blackboard.cs)、路径调试、[跨区寻路和跳跃连接](#跨区寻路和跳跃连接)。支持[动态局部重烘焙](#动态局部重烘焙)和[自动寻找跳点](#自动寻找跳点) |
| [联网](https://dev.epicgames.com/documentation/en-us/unreal-engine/networking-and-multiplayer-in-unreal-engine) | 无多人会话 | TCP 主机、专服、客户端、[TLS 邀请](Scene/Multiplayer.Security.cs)、[私有房间配对与中继](Examples/Relay/README.md#私有房间)、受限输入、变换和激活同步、平滑、重连、动态预制体、角色输入预测和校正、[自托管账号及公开匹配](Examples/Relay/README.md#账号和公开匹配)、[短局专服世界回滚](#短局专服世界回滚) |
| 编辑器 | 场景层级、Inspector、撤销、预制体、运行快照、热重载 | C# Inspector 配置组件、动作映射、动画预览和音频试听、模拟统计、路径显示、发布、[多轨时间轴](Editor/Studio/README.md#多轨时间轴)、[音频与动作片段](Scene/TimelineTrack.Clips.cs)、[镜头切换](Scene/Timeline.Cameras.cs)、[分段贝塞尔曲线](Scene/TimelineTrack.Easing.cs)、[逐通道曲线编辑](Editor/Studio/README.md#逐通道曲线)、[Profiler](Editor/Studio/README.md#性能分析)、[托管调用栈火焰图](Editor/Studio/README.md#托管调用栈火焰图)。时间轴各通道共享关键帧时间点，原生栈和逐对象分配仍使用独立工具 |
| [构建发布](https://dev.epicgames.com/documentation/en-us/unreal-engine/packaging-your-project) | 需用户单独指定工程 | Windows 自包含发布、依赖裁剪、自动启动、[按名称启动包内场景](#选择发布包内的场景)、校验清单、ZIP、文件级差分更新、MSIX、可选证书签名与签名校验。未实测受信任签名安装与商店分发 |

## 导出 Windows 游戏

在 Editor 中保存项目，设置启动场景，停止播放。从 File → Build Windows player… 选择父目录，生成独立的 Windows 时间戳目录。也可以从引擎仓库运行以下命令，目标目录需尚不存在。

```powershell
dotnet run --project Tools/AssetBuilder -c Release -- --publish Examples/Physics .\bin\ImpactGame
.\bin\ImpactGame\Toy3D.exe
```

需要减少首次执行时的即时编译开销时，在 File 菜单选择 **Build Windows player (ReadyToRun)…**，或给上面的 `--publish` 命令追加 `--ready-to-run`。此选项使用组合式 ReadyToRun 预编译，输出目录中会包含 `Toy3D.r2r.dll`。首次构建可能需要还原对应 SDK 的 Crossgen2 工具包。构建耗时和包体会增加，持续运行时的帧耗时也可能变化。建议在目标机器上分别测量首次加载和稳定运行的帧时间。普通发布命令和菜单仍采用默认编译方式。

发布期间可以在 File 菜单选择 **Cancel Windows build**。关闭编辑器时也会请求取消仍在进行的构建，等待打包进程退出并清理临时目录。已经完成的发布目录会保留。

发布机需要本工程的构建工具链。分发整个输出目录，玩家需要兼容 Vulkan 的驱动。导出收集所有场景、预制体、材质和它们的依赖，排除未引用文件和已编译的 shader include。运行时通过路径动态查找且未被这些入口引用的资源不会自动打包。工具在独立目录完成构建和校验后才将结果移至目标目录。测试见 [资源用例](testcase/Assets/Program.cs)。

### 选择发布包内的场景

```powershell
.\bin\ImpactGame\Toy3D.exe --list-scenes
.\bin\ImpactGame\Toy3D.exe --scene Pennant.toy3d
```

列表中带星号的是默认启动场景。传入列表中的项目相对路径，可直接运行[旗帜样例](Examples/Physics/README.md#导入网格布料)等非默认场景。子目录也可用，例如 `Levels/Start.toy3d`。发布包只读取资源目录中登记的场景。选定场景作为本次进程的入口，重开关卡、设置和存档跟随其资产 ID。退出后项目配置不变。运行 `dotnet run --project testcase/Assets -c Release -- --launch` 可检查路径校验、存档隔离和重启。

### 校验与差分发布

Windows 游戏根目录包含 [发布清单](Tools/AssetBuilder/GameRelease.cs) `Toy3D.release.json`。以下示例假设已经导出了 GameV1 和 GameV2 两个独立版本。工具使用新目标路径，保留原安装。可先运行 verify，再用 zip 生成完整分发包，或从两个目录生成差分更新。

```powershell
dotnet run --project Tools/AssetBuilder -c Release -- --verify .\bin\GameV2
dotnet run --project Tools/AssetBuilder -c Release -- --zip .\bin\GameV2 .\bin\GameV2.zip
dotnet run --project Tools/AssetBuilder -c Release -- --patch .\bin\GameV1 .\bin\GameV2 .\bin\V1-to-V2
dotnet run --project Tools/AssetBuilder -c Release -- --apply .\bin\GameV1 .\bin\V1-to-V2 .\bin\Updated
```

校验扫描清单中的路径、文件大小和 SHA-256，并检查额外文件。截图、日志和用户数据应放在安装目录之外。补丁包含基线版本标识、目标清单和不同内容的文件，每份内容最多携带一次。相同文件和改名文件从基线复用，目标版本中已删除的文件不会复制。应用补丁在临时目录重建并检查整个目录，然后移到指定的新路径。该过程需要一个完整版本的磁盘空间。清单只检查内容是否一致，没有发布者认证，仅使用可信来源的游戏与补丁。

### Windows 安装包

安装 Windows SDK 的 x64 [MakeAppx](https://learn.microsoft.com/en-us/windows/msix/package/create-app-package-with-makeappx-tool) 和 [SignTool](https://learn.microsoft.com/en-us/windows/msix/package/sign-app-package-using-signtool)。工具从已安装 SDK 中选最新的可用版本。以下命令从已校验的玩家目录生成未签名 MSIX，供解包检查。

```powershell
dotnet run --project Tools/AssetBuilder -c Release -- --msix .\bin\GameV2 .\bin\GameV2-unsigned.msix Toy3D.SignalRun "CN=Toy3D" 2.0.0.0
```

包内 Game 目录保留完整的发布布局。[打包工具](Tools/AssetBuilder/GameRelease.Msix.cs) 在输出前逐个核对包内文件的长度和 SHA-256，包含发布清单。包使用游戏项目名、默认立方体图标和 Windows 桌面完整信任入口。最低系统版本为 Windows 10 2004，仍须满足显卡驱动要求。

直接安装要求有效且受信任的签名。使用新输出路径，将发布者替换为实际代码签名证书的 Subject，在命令末尾追加当前用户个人证书库中对应的 40 位十六进制指纹。指纹只用于选择证书。SignTool 以 SHA-256 签名并执行 `verify /pa`，失败不发布。工具没有引入私钥文件、修改信任设置或接入时间戳服务。后续升级沿用包标识和发布者，递增四段版本号。便携目录使用前面的差分命令，已安装的 MSIX 由 Windows 管理更新。

## 物理查询与约束

在脚本通过 `Node.Scene.Physics` 使用 [RaycastAll、Overlap、Sweep](Scene/Physics/Queries.cs)。射线指定方向和距离，扫掠传位移向量。可排除自身、触发器或指定层。多命中结果按距离排序，借用缓冲区在该场景下次多命中查询前有效。重叠只返回碰撞体。盒子传完整尺寸，胶囊沿 Y 轴，高度含两端球冠。

只需要最近命中时用 [Raycast](Scene/Physics/PhysicsWorld.cs)，例如 `physics.Raycast(origin, direction, range, out var hit, mask, triggers: false, ignore: own)`。只需判断遮挡时可用 `physics.RaycastAny(origin, direction, range, mask, triggers: false, ignore: listener, ignoreAlso: source)`。它排除两个端点，在首个候选失效或被触发器规则过滤时再检查其他命中。这两种调用均不覆盖已有的多命中结果。禁用或删除碰撞体后，无需等到下一次物理步就能穿过它选中后方物体。缓冲区按实际命中数量增长，`QueryBufferBytes` 统计两组数组的容量，停止物理世界后归零。用 `dotnet run --project testcase/Physics -c Release -- --queries` 核对过滤、排序和扩容。

在动态刚体节点加 [Joint](Scene/Physics/Joints.cs)，可连接另一碰撞体或固定到世界。锚点在对应刚体的局部坐标系内，以米为单位。Hinge 绕约束坐标系 X 轴转动，限制用度，马达速度用度每秒。Slider 沿 X 轴移动。Distance 使用最小与最大距离，刚度大于零时启用弹簧。Ball 保留旋转自由度，Fixed 锁定相对姿态。断裂阈值为零时无限制。删除连接对象会禁用关节。参考 [PhysX 场景查询](https://nvidia-omniverse.github.io/PhysX/physx/5.8.0/docs/SceneQueries.html) 和 [关节](https://nvidia-omniverse.github.io/PhysX/physx/5.8.0/docs/Joints.html)，桥接编译使用工程锁定的 SDK。运行 `dotnet run --project testcase/Physics -c Release`。

[网格碰撞体](Scene/Physics/MeshColliders.cs) 使用 Collider 的 Mesh，留空时使用同一节点的导入网格。Triangle Mesh 仅支持静态实体，Convex Hull 可运动。两者使用模型完整几何，要求正缩放。每个场景按资源、修订和形状共享原生几何，移除最后一个实例时释放。AddForceAt 和 AddImpulseAt 使用世界坐标和求解器计算出的质心。

[Vehicle](Scene/Physics/Vehicle.cs) 使用动态车身和四条悬挂射线。新建空节点，放在地面上方 1.2 米，添加 Vehicle，保持车身变换为单位缩放。车头为本地负 Z，W/S 前进和倒车，A/D 转向，空格刹车。四个子节点可分别加 Vehicle Wheel，指定轮位，在子节点下放置轮胎模型。可关闭 Player Input，从脚本传入 Throttle、Steering 和 Brake。轮胎侧向力和驱动力共享摩擦上限，未模拟差速器、换挡和轮胎形变。

## 局部光与特效

[LocalLight 和 ParticleEmitter](Scene/Effects.cs) 可以直接添加到节点。Coast 实时前向和延迟管线按相机距离选取视锥内最多 64 盏局部灯。点光使用距离衰减，聚光沿本地负 Z 轴发射，内外角以度为单位。简单管线和路径追踪暂不支持这些灯。

延迟管线下，Local Light 的 Shadows 默认关闭。Screen Space 沿表面到光源的线段查询最近 3.6 米内的屏幕深度，适合接触阴影。它看不到屏幕外和被遮盖的物体，厚度估算可能产生漏光或多余阴影。Ray Traced 用硬件射线查询，可遮挡来自屏幕外的光。设备或管线关闭光追时自动回退到屏幕空间。正向管线和透明表面保持直接光照。

距离相机最近的 16 盏请求阴影的灯可用 Shadow Strength 控制强度，用 Shadow Bias 调节法线偏移。前 8 盏使用光追的灯可设置 Shadow Radius，单位为米。半径大于零时每像素采样光源圆盘 7 次，其余灯或半径为零时采样 1 次。覆盖率暂存于已有的射线查询图像中。[GPU 测试](testcase/Rendering/LampCases.cs) 检查点光、锥形范围、半影、多个灯位、开关和无光追时的画面。

![两盏局部灯的软阴影](Runtime/Rendering/LocalShadows.png)

Particle Emitter 以当前节点的 Mesh Filter 和 Mesh Renderer 作为粒子模板。采用有上限的世界空间实例池，支持初始爆发、连续发射、脚本 Emit、加速度、随机种子、颜色大小渐变和可选的 PhysX 射线反弹。颜色的透明度需要透明材质。停止或停用会释放实例池。播放时可在 Inspector 试发射并查看粒子数。Signal Run 的拾取物会关闭自身的光源，并在拾取者身上触发粒子和声音。联机时由服务器指定拾取者，重连不重播旧特效。

[粒子节点图](Editor/Studio/README.md#粒子节点图) 参考 [Unreal Niagara](https://dev.epicgames.com/documentation/unreal-engine/overview-of-niagara-effects-for-unreal-engine?lang=en-US) 区分出生和持续更新。[CPU 求值器](Scene/ParticleGraph.cs) 接受最多 64 个节点，校验连接和环路后，只把接通输出的分支编译到对应阶段。停止或未运行时可用 `emitter.SetGraph(ParticleGraph.Halo())` 或 `ParticleGraph.Vortex()` 设置。单条指令的输出分量限于 ±10,000，大小和颜色倍率限于 0 到 100。CPU 粒子池在发射时按需扩容到 2 的幂，最多分配 Capacity 个槽。每个槽的基础状态占 52 字节。仅在逐帧计算需要时分配随机种子、大小和颜色列，分别增加 16、4 和 16 字节。粒子过期后空槽可复用，停止发射器会释放数组引用。`ParticleEmitter.CpuParticleBytes` 包含当前预留的基础状态和节点图数据，`GraphParticleBytes` 只计附加列。

![Halo 粒子经共享 Vulkan 管线绘制的实测画面](Runtime/Rendering/ParticleHalo.png)

### GPU 粒子模拟

在 Particle Emitter 中将 Simulation 设为 Gpu。[计算着色器](resources/coast/ParticleGraph.comp.glsl) 执行同一节点图的出生与更新指令，压缩仍可见的实例，写出间接绘制命令。Forward 和 Coast 都从设备缓冲区直接绘制。一个发射器的多个子网格共享模拟结果，各自使用材质和索引范围。CPU 场景队列每个子网格计一个实例，存活计数留在显卡上。用 Profiler 的 **Particle simulation** 查看耗时，或读 [SceneRenderer.LastParticles](Runtime/SceneRenderer.Particles.cs) 的槽数、调度次数、上传字节与设备缓冲区大小。

- 每个相机独立消费发射记录。首次发射时按已使用的槽数向上取整到 2 的幂分配，最多保留 Capacity 个槽。扩容时 GPU 拷贝已初始化的状态，旧缓冲等提交完成后回收。状态每槽 96 字节，每个子网格还需每槽 176 字节和 32 字节的间接命令区。预留超过 64 个槽时，每个子网格按每组 64 槽增加 8 字节可见性掩码，尾组向上取整。每块 2,048 槽另需 4 字节计数，最后一块免计。单个子网格使用 149 个槽、上限 65,536 时，预留 256 个槽共 69,696 字节。LastParticles.DeviceBytes 统计当前绘制所用的缓冲区间，不含扩容期间尚未回收的旧区间或底层显存块的空闲空间。已知最长寿命结束、停止或禁用后，下一次场景提交按帧回收。池满按出生顺序覆盖。新相机、切换分配算法或长时间未绘制时最多重放最近 64 条发射或更新记录。CPU 和 GPU 使用不同的随机序列。
- 实例按槽位递增的顺序写出。重叠粒子的提交顺序稳定，透明粒子仍按槽位绘制。每个子网格使用不超过 64 个槽时只提交一次计算调度。超过 64 个槽时额外提交一次间接调度，全部可见时由 GPU 把该调度的工作组数设为零。`LastParticles.Dispatches` 统计提交的调度命令数。
- 默认为 Cpu。启用碰撞层或启动时场景开启路径追踪会使用 CPU。需要脚本读取 Live、逐粒子拾取或让粒子参与光追几何体时，也应选择 Cpu。GPU 模式的 Live 为空。
- [渲染用例](testcase/Rendering/EmitterCases.cs) 读回状态核对全部 24 种指令、四种分配策略、寿命、暂停、多材质及透明绘制。RTX 4080 上 Vortex 的 65,536 个槽占 17 MB 加 32 字节，单步上传 608 字节。Debug 下 24 个 GPU 时间戳样本平均约 0.14 毫秒，仅计模拟和实例写出，不含后续绘制和测试读回。

### 表面着色器节点图

参考 [Unity Shader Graph](https://docs.unity3d.com/6000.0/Documentation/Manual/shader-graph.html)，[Editor](Editor/Studio/README.md#着色器节点图) 中可用 40 种节点组合每像素颜色、透明度、贴图坐标、材质响应、世界法线和自发光。保存后编译为普通前向、实时延迟、实时前向、阴影和透明五个变体。通过材质 Shader 绑定，管线按当前通道选择变体，图不进入 Player。[资产测试](testcase/Assets/ShaderGraphCases.cs) 验证去重、增量构建、坏图回退和打包。[渲染测试](testcase/Rendering/SurfaceCases.cs) 检查动画、延迟着色、透明、编辑器预览和热更新。当前支持一张材质贴图，光追与自定义顶点程序仍使用已有路径。

![Vulkan 前向实测，视角变色和动态条纹](Runtime/Rendering/SurfaceGraph.png)

## 运行与编辑

[Signal Run](Examples/Relay/README.md) 把独立运行、预览、物理、音频、输入、导航和多人模式连在一起。示例使用真实的运行时 UI 和引擎资产，不改动单文件三角形。Editor 使用 Avalonia，Play 通过 SceneDocument 运行编辑世界的副本。

- [输入](Scene/InputActions.cs) 在项目根目录保存可选的 `Input.json`。Project settings → Input actions 可改本地玩家编号、绑定和标量。Character Motor 和 Vehicle 的 Input Player 使用 1 到 4。脚本可通过 MovementFor、Axis 等指定玩家。键盘默认分配 WASD 和方向键，[独立 Player](Player/GameInput.cs) 按连接顺序分配 Pad、Pad2、Pad3 和 Pad4。其余手柄按顺序等待空位，拔出手柄时其他玩家保留原编号。断开键盘或鼠标只释放该类控件，手柄状态保持不变。脚本在 Update 和 FixedUpdate 内分别读取 Axis、Held、Pressed、Released。丢失焦点时清空状态，手柄死区按轴配置。
- [角色](Scene/Physics/CharacterMotor.cs) 的原点是竖直胶囊中心，米制，Y 向上。移动时排除自身和触发器。需要触发或刚体交互时另加同尺寸 Capsule Collider 和运动学 RigidBody。AI 角色关闭 Player Input，通过 Intent 移动。
- [导航](Scene/Navigation.cs) 以网格节点为中心，向下射线确定地面，用胶囊重叠排除障碍。默认地面第 0 层、障碍第 1 层、角色另用其他层。Levels 默认 1，每格最多保存 8 层。桥面和下层道路需在高度上满足 Clearance。更改环境后调用 Bake 或设置 Rebuild Seconds。Play 后切到 Scene 可看路径，选中网格可重建，选中代理可看状态。
- [动画](Scene/AnimationPlayer.cs) 实例化含动画的 FBX 时自动绑定文档内的元素编号。动画资源在开始播放或切换时持有租约，停止后归还。Play 支持指定过渡秒数，Moving Clip 可按移动状态切换。自定义 [动画文件](Examples/Relay/Assets/Hover.anim) 使用以秒为单位的变换轨道和可选 Events，独立组件的根元素编号为 0。播放中选中节点可拖动时间。Inspector 里的 Create 1D blend tree 可设置 2 到 32 个片段和递增阈值。参数由脚本、水平速度或输入轴驱动。运行时按归一化相位采样，只持有当前相邻片段，权重较高的片段触发事件。蒙皮按控制点拆分权重，矩阵在网格局部空间计算，暂未覆盖所有 FBX 变形器和属性轨道。
- [音频](Scene/Audio.cs) 支持单声道、双声道、5.1、7.1 和 7.1.4 的 PCM 8/16/24/32 位、32 位浮点 WAV。AudioListener 默认回退到主摄像机，AudioSource 支持指定总线、音量、循环、衰减距离和变调。支持最多 128 个声源。短音效按资源共享整段采样，长音轨打开 Streaming 后按需读取独立校验的采样页，每个声源最多保留两个采样页，PCM 每页最多 128 KB，Opus 解码后每页最多 120 KB，另有索引、解码器状态和临时分配。Windows 输出由 [waveOutOpen 的 CALLBACK_EVENT](https://learn.microsoft.com/en-us/windows/win32/api/mmeapi/nf-mmeapi-waveoutopen) 唤醒独立混音线程。模拟线程计算位置、增益和 PhysX 遮挡，发布各声源参数。音频线程可在游戏帧之间按最近参数继续填充 4 个 1,024 帧的缓冲区。切换或关闭输出时先结束混音线程，再释放设备和事件。已播完的声源在模拟线程下次更新时回收。Inspector 显示线程号与累计混音时长。打开文件和读取索引在调用线程执行，采样页的读取、校验和解码在后台执行。每个声源最多一个待处理任务。数据晚到时仅暂停该声源的采样进度，其他声源继续混音，Inspector 显示累计等待时长。离线 Mix 仍可等待并生成连续的样本。工程导入阶段整段解码。旧工程需重建音频资产才能开启流式播放。Occlusion Layers 指定场景遮挡层，Reverb Send 控制混响。Play 时在 Audio preview 拖动进度，Audio mixer 可调总线、选择或重连 Windows 输出。设备列表来自 [WinMM](https://learn.microsoft.com/en-us/windows/win32/api/mmeapi/nf-mmeapi-waveoutgetdevcapsw)。指定名称不可用时尝试系统默认输出。所有设备均不可用时继续无声模拟，定时重试。
- 在 Project 中选中 WAV，在 Inspector 将 Codec 从 PCM 切换为 Opus。导入工具通过 [Concentus](https://www.nuget.org/packages/Concentus/2.2.3) 转换到 48 kHz，单声道和立体声可变码率目标分别为 80 和 144 kbit/s。5.1、7.1 和 7.1.4 采用每声道目标 80 kbit/s 的独立码流。每页包含 20 ms 数据包，后续页最多预留 80 ms 历史供跳转预热，跳过编码延迟。文件使用 [Toy3D 内部分页格式](Assets/OpusPages.cs)。该选项改变工程编译产物，原始 WAV 保持不变。频繁随机跳转或并发解码时关注临时分配，可通过 `dotnet run --project testcase/Assets -c Release -- --opus` 测量。Windows 设备切换测试 `--audio-output` 使用静音流。
- [联网](Scene/Multiplayer.cs) 对场景内固定的 NetworkTransform 按 ID 配对。服务器执行游戏逻辑，客户端只发布移动、跳跃和冲刺输入。非零 Player Slot 要求唯一的角色控制器。协议第 4 版要求两端的场景标识、对象布局、预制体 ID 和版本一致。服务器每次广播只编码一次世界状态，为每个可写连接单独填写槽位、输入确认和竖直速度。服务端 `EncodedSnapshots` 统计编码次数，`Snapshots` 统计提交给各连接的总次数。用 `dotnet run --project testcase/Scene -c Release -- --snapshots` 检查 8 个客户端和 1,024 个对象的同步与慢连接恢复。每个连接的收发缓冲区有上限。默认 TCP 明文只适用于本机或可信内网。需要加密时两端都要指定 `--invite`。[启动示例](Examples/Relay/README.md#加密联机)
- [邀请会话](Scene/Multiplayer.Security.cs) 通过 [.NET SslStream](https://learn.microsoft.com/en-us/dotnet/core/extensions/sslstream-best-practices) 协商 TLS 1.2 或 1.3。每次启动创建一张 24 小时有效的临时证书和一个随机入场凭据，Windows 使用 [Schannel](https://learn.microsoft.com/en-us/dotnet/core/extensions/sslstream-troubleshooting)。客户端仅信任邀请中的证书，通过域名、有效期、用途和证书比对后才发送凭据。失败会断开，不能降级为明文。握手和凭据校验限时 5 秒，最多 8 个待入场连接，首条合法场景指令到达后才分配席位。所有来宾共用凭据，无法单独撤销，没有防流量攻击或公网接入服务。请勿直接暴露到公网。[握手和重连用例](testcase/Scene/SecureSessionCases.cs) 与 [预制体同步用例](testcase/Assets/NetworkCases.cs) 均可通过各测试项目的 `--secure` 参数单独运行。
- [私有房间](Scene/RoomRelay.cs) 参考 [Unity Relay](https://docs.unity.com/en-us/mps-sdk/networking/relay-servers) 的主机与来宾双向出站连接方式。独立中继按本局公开证书的 SHA-256 摘要配对。连接后两端沿用原有 TLS 验证、场景协议和席位规则。中继可看到地址、房间标识、通信时间和流量大小，不接收入场凭据或证书私钥。每个进程限制 128 条 TCP 连接，每个房间最多排队一条主机连接和八条来宾连接。来宾配对限时 5 秒，主机每次等候最多 60 秒，断开后随模拟自动重新登记。已经断开的玩家需重新加入。只在可信网络内使用，房间标识不承担认证功能。运行 `dotnet run --project testcase/Scene -c Release -- --rooms` 验证[房间隔离、满员、断开和重启](testcase/Scene/RoomCases.cs)。
- [双人匹配](Scene/MatchLobby.cs) 通过双向 TLS 验证双方持有证书对应的私钥。客户端固定大厅证书，[账号](Scene/MatchAccount.cs) 使用 [Windows DPAPI](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.protecteddata) 的当前用户范围保护密钥。大厅首次登录时将用户名与证书 SHA-256 指纹绑定，不验证现实身份。上限为 10,000 个本地账号、128 个连接、每方向每秒 2 MB。先按场景协议和队列名分组，再按到达顺序配对。大厅分别建立两条加密连接，可以读取转发内容。未提供跨服身份、自动恢复密钥、技能评分、反作弊或公网防护。运行 `dotnet run --project testcase/Scene -c Release -- --match` 验证[登录、匹配、对局和重启](testcase/Scene/MatchCases.cs)。
- [角色预测](Scene/Multiplayer.Prediction.cs) 默认用于客户端拥有的角色。客户端用本地胶囊查询立即移动，收到快照后恢复服务器位置和竖直速度，重放未确认的输入，最多保留 120 条。远端角色按 Smoothing Seconds 平滑。可在 Network Transform 中关闭 Predict Movement。预测只覆盖本地移动，不回滚整个 PhysX 世界。
- [动态预制体](Scene/Multiplayer.Spawning.cs) 由服务器通过 `world.Network.Spawn(prefabId, pose)` 生成，`pose` 使用 `Transform3`。每次会话最多同时存在 128 个动态根对象。它们的 NetworkTransform.SpawnId 可传给 `FindSpawn`。动态对象从打包资源创建，按根节点同步位姿和激活状态，子节点保持预制体内的层级。根对象不分配玩家槽位，保持在场景顶层。服务器调用 `Despawn(root)` 或删除根对象后，下个快照会让所有客户端移除它。晚加入的玩家会收到完整列表。[联网用例](testcase/Assets/NetworkCases.cs) 覆盖批量生成、销毁、晚加入和预制体版本不一致。

### 短局专服世界回滚

[RollbackServer](Scene/Multiplayer.Rollback.cs) 与角色预测可以一起使用。在 [Signal Run](Examples/Relay/README.md#短局回滚) 的专服命令里加 `--rollback --ticks 1800`，客户端启动选项不变。也可在 C# 的 60 Hz EngineHost 中添加 `new Multiplayer.RollbackServer(link, 1800, assets)`。传入未启动的 Host 或 HostRoom，调用方持有连接和初始场景。通过 `round.World` 读取本步模拟结果，回滚后要按 ID 重新获取对象。

- 每个席位从首个有效输入开始按命令序号定位到服务器步数。缺帧延续方向与冲刺，跳跃仅触发一次。迟到不超过 12 步时，将本次收到的所有输入合并，预测有误才重算。超过窗口后从当前步重新对齐，查看 Resyncs 计数。过早的命令合并到当前步。
- 服务器保留开局场景与输入记录。发生修正时创建新的模拟，重跑脚本生命周期、实体任务、触发器、PhysX、动画和动态预制体，完成后替换旧世界。网络连接、认证与发包节奏在模拟外，重算不会向客户端重发历史快照。重建的动态对象分配新的网络 ID。
- 每次修正成本随已运行步数增长，需要短暂容纳两个世界。限时 1 至 3,600 步，适合小型短局。当前版本没有 PhysX 求解器检查点，不保证不同 CPU 或不同引擎版本逐位一致。对局期间保持资产与脚本版本固定，关闭异步场景分区。输入仅覆盖已有移动、冲刺和跳跃协议。只使用可重复执行的逻辑，脚本通过 `Node.Scene.Network?.IsResimulating` 判断历史重跑和旧世界释放，需对存盘、发送消息等外部效果单独做延迟确认与去重。
- [场景用例](testcase/Scene/RollbackCases.cs) 对比逐步送达和每八步集中送达时的状态。[资源用例](testcase/Assets/RollbackSpawnCases.cs) 检查回滚后换用另一种预制体时的网络 ID、客户端清理和资产释放。两个测试项目均支持 `--rollback`。

### 环绕声

在 Player 按 Esc，选择扬声器布局后应用，也可在 Editor 的 Play 模式下使用 Audio mixer → Speakers 试听。默认立体声。在 [WinMM](Scene/WaveDevice.cs) 下使用 48 kHz、16 位交错 PCM，[WAVEFORMATEXTENSIBLE](https://learn.microsoft.com/en-us/windows/win32/api/mmreg/ns-mmreg-waveformatextensible) 标记声道顺序。每个设备先尝试所选布局，从所选项按 7.1.4 → 7.1 → 5.1 → 立体声的顺序尝试可用格式。指定设备不可用时尝试系统默认输出。驱动接受多声道数据时仍有可能在系统或硬件中下混。

- 将 WAVEFORMATEXTENSIBLE 格式的多声道 WAV 放入工程。Inspector 会显示 5.1 rear、5.1 side、7.1 或 7.1.4。关闭 Audio Source 的 **Spatial** 可按原布局播放音乐或环境声。支持 PCM 和 Opus，Streaming 可按需读页。详细格式见[资源说明](Assets/README.md)。
- 5.1 播放到 7.1 时按照文件掩码放到对应的后方或侧方。反向播放时，同侧后方和侧方各乘 0.707 后相加。立体声下混时，中置按 0.707 分给左右声道，5.1 的环绕按 0.707 送到同侧，7.1 的侧方与后方各乘 0.5 送到同侧。LFE 只送到多声道设备的低频通道。多轨叠加时注意给主总线留出余量。
- [空间声源](Scene/SpeakerLayout.cs) 先把 LFE 之外的各通道平均成单声道，再按听者朝向和水平方位在相邻扬声器间等功率分配。双声道音乐等非空间声源保留前左和前右。Reverb Send 可送入混响，Low Frequency Send 控制经两级 120 Hz 低通送入 LFE 的比例，默认为 0。
- `AudioMixer.Mix(samples, SpeakerLayout.Surround51)` 输出前左、前右、中置、LFE、环绕左、环绕右。`Surround71` 输出前左、前右、中置、LFE、后左、后右、侧左、侧右。`Surround714` 在其后追加顶前左、顶前右、顶后左、顶后右。MixRealtime 使用相同的布局。单参数接口始终返回立体声。活动设备格式看 ActiveLayout，首选格式看 PreferredLayout。
- 7.1.4 使用离散 PCM。参照 [7.1.4 扬声器布置](https://www.dolby.com/siteassets/about/support/guide/setup-guides/7.1.4-overhead-speaker-placement/7_1_4_overhead_speaker_setup.pdf)，顶部四个扬声器在本引擎内设为仰角 45°、方位角 ±45° 和 ±135°。从水平到 45° 等功率过渡，正上方均分，负仰角留在水平声场。7.1.4 音轨在 7.1 和 5.1 下将顶部按 0.707 分配到同侧前后声道，双声道下按 0.5 送到同侧。不生成 Dolby Atmos 码流或对象元数据。
- [导入用例](testcase/Assets/SurroundImportCases.cs) 使用逐通道脉冲和不同频率的正弦波校验布局、下混、采样率转换、异步跨页、循环与错误输入。运行 `dotnet run --project testcase/Assets -c Release -- --surround`。用 `--realtime-audio` 测量流式播放与变调期间的读页线程。
- [声道用例](testcase/Assets/SurroundCases.cs) 扫描 361 个水平角和 21,901 个三维方向，检查声像、功率、听者旋转、低频发送、混响、静音和稳态托管分配。Windows 静音设备测试另行检查四种扬声器格式、暂停、重连、时钟与线程退出。

### 耳机空间音频

在 Player 的暂停菜单选 **播放模式 → 耳机** 并应用，或在 Editor 播放时选 **Audio mixer → Speakers → Headphones (HRTF)**。脚本用 `AudioMixer.SelectOutput("", SpeakerLayout.Stereo, headphones: true)`。开启 Spatial 的声源按听者的前后、左右和上下方向应用双耳滤波。关闭 Spatial 的音乐与界面提示音沿用原有混音。建议用立体声耳机试听，避免同时开启另一层虚拟环绕。

- [响应库](Scene/Audio/Kemar.cs) 使用 Bill Gardner 和 Keith Martin 在 MIT Media Lab 测量的 [KEMAR 耳机空间响应](https://sound.media.mit.edu/resources/KEMAR.html)。启用时读取内嵌的 diffuse.zip 中 368 组双耳响应，重采样至 48 kHz，按方位和仰角插值，低于 −40° 使用最低一层。通用人头测量数据无法匹配每个人的耳形。发布包带有[作者署名](Scene/Audio/KEMAR.txt)。
- [每个声源](Scene/Audio/BinauralFilter.cs) 使用 144 点 FIR，改变方向时用 128 个采样过渡。纯系数约 414 KB，每个活动空间声源的历史和系数数组约 3.38 KB，不含对象头。音频线程不读压缩包。切回扬声器模式后释放响应库引用。
- [方向与性能测试](testcase/Assets/HeadphoneCases.cs) 可用 `dotnet run --project testcase/Assets -c Release -- --hrtf` 运行。追加一个不存在的 WAV 路径可导出八秒试听，使用 Signal Run 的提示音，从正前方开始，每半秒顺时针移动 22.5°，依次经过右侧、后方和左侧。用 `--audio-output` 验证 Windows 设备和音频线程。

### 游戏内改键

在启用 Game Menu 的项目里，单机按 Esc 或手柄 Start，进入 **Controls / 操作设置**。支持四个玩家已有的键鼠按键、手柄按键和扳机、手柄摇杆轴。鼠标位移与滚轮仍由工程配置。Esc、F1 至 F4、F8 和手柄 Start 保留。手柄只能在同一设备内更改，摇杆轴单独分组。冲突时显示当前使用者，确认互换或按 Esc 取消。多个动作共享同一键时需要选择空闲键。

[本机配置](Player/ControlProfile.cs) 只在点「应用操作」时写入启动场景存档目录下的 `Controls.json`，保留工程的 `Input.json`。点「全部还原」后再应用可回到工程默认值。新版本按原始绑定匹配，跳过已移除或不再匹配的动作。联机客户端沿用本机配置。运行 `dotnet run --project testcase/Rendering -c Debug -- --controls` 验证保存、升级和损坏回退，用 `--relay` 检查键鼠、模拟手柄、双人 HUD 和中英文菜单的 Vulkan 回读。

### 本地分屏

在主相机添加 [Split Screen](Scene/SplitScreen.cs)。跟随模式按 Input Player 排序，每个编号取第一个启用输入的角色或车辆，沿用当前镜头的朝向、投影和视角，Distance 默认 12 米。关闭 Follow Players 可指定 Camera 2 至 4。禁用、重复和已删除的相机会被跳过。少于两个有效视角或进入联网会话，自动使用单屏。Scene 继续显示编辑相机，Game 和独立 Player 可以分屏。

`--split`、`--split stacked` 或 F8 可以在 Player 覆盖布局。双人左右或上下排列，三人一个大画面配两个小画面，四人四等分。[SceneFrame](Runtime/Rendering/SceneFrame.Views.cs) 按视口变换拾取坐标，`View(i).Overlays` 可以绘制各视角独有的 UI，`Overlays` 在整窗合成后绘制一次。物理、游戏逻辑和混音只运行一份，音频监听和场景分区仍跟随原场景设置。

[子视角](Runtime/SceneRenderer.Views.cs) 共用 Vulkan 设备和图形队列，各自维护裁剪、帧历史、深度和绘制资源。视角越多，渲染和显存开销越高。Profiler 分列各视角和合成开销，汇总 GPU 时间取各次提交时间之和。收起视角时等待关联提交完成再归还资源。[分屏回读测试](testcase/Rendering/SplitCases.cs) 覆盖奇偶尺寸、缩放、布局切换、拾取、分配器切换和暂停菜单。

### 多边形导航

在 Navigation Grid 把 Mode 从 Grid 改为 Polygons。旧场景默认保留网格 A*。两种方式使用相同的 [PhysX 地表采样](Scene/NavigationGrid.Baking.cs)，可设置半径、净空、坡度、跨步高度和桥面层数。给墙体和立柱指定与地面分离的 Obstacle Layers。多边形模式额外检查角色覆盖的单元格边缘，窄道会更保守，必要时减小 Cell Size 并相应增加行列数。

[DotRecast](https://github.com/ikpil/DotRecast) 的 [Recast](https://www.nuget.org/packages/DotRecast.Recast/2026.3.1) 将采样转为高度场、区域、轮廓和凸多边形。[Detour](https://www.nuget.org/packages/DotRecast.Detour/2026.3.1) 在多边形之间寻路，并为相连的通道生成拐点。不可达或截断的路径返回失败。角色转弯时允许从边缘外最多 10 厘米处投影回网格，终点必须落在可行走区。查询复用每个网格的缓冲区，在模拟线程执行。起伏地面的实际移动和贴地由 Character Motor 处理。

Play 后切到 Scene 并选中网格，可以查看橙色边界、蓝色多边形连接边和绿色代理路径。Inspector 显示可用采样点与多边形数，Rebuild navigation 可以重建。切换模式或更改尺寸后需要重建。当前[实现](Scene/PolygonNavigation.cs)使用 32 × 32 格分块，上下各采样 100 米，垂直量化步长 5 毫米，每块最多 32,767 个多边形。

[导航测试](testcase/Physics/PolygonNavigationCases.cs) 在七面交错墙体间随机选择 512 组起终点，逐段用胶囊扫掠检查碰撞。另有固定路线预热后各查询 1,024 次，输出两种模式的点数、耗时和托管分配。计时不含烘焙，结果受地图、半径和采样间距影响。

网格 A* 将代价与前驱记录按 128 格分块，首次搜索时按需申请。后续查询复用已有块，只清空本次访问的块。工作区会保留到停止模拟、改变总格数或切换为多边形模式重新烘焙。跨区域查询按起点区域索引连接，保持原有连接顺序。移动单个端点只重新匹配该端点，导航面列表、烘焙版本或有效性变化会让全部端点重新匹配。

用 `dotnet run --project testcase/Physics -c Release -- --grid` 运行[最大网格短路径与 Dijkstra 对照](testcase/Physics/GridSearchCases.cs)。改用 `--routes` 可运行[跨区域连接与路径失效测试](testcase/Physics/RouteCases.cs)，覆盖 192 个导航面、双向和单向通行、成本变化、连接点移动及同步失败后的恢复。

### 群体避障

在 Navigation Agent 上启用 Avoidance，用 Prediction Seconds 设置提前多久考虑碰撞。[局部避让](Scene/NavigationCrowd.cs)在寻路后、角色移动前读取同一份速度快照。超过 32 个角色时，根据胶囊半径和可移动距离分层建立水平网格，查询后排除高度不相交的角色。同向同速的角色不会阻挡彼此直行，尝试转向时仍需避开相邻队友。大量角色挤在同一位置时仍可能需要逐对检查。

运行 `dotnet run --project testcase/Physics -c Release -- --crowd`。用例先测量 2,048 个代理的纵队、方阵、交叉行进、变速和高速穿行，再用[逐对计算](testcase/Physics/CrowdCases.cs)核对各代理的最终移动方向。计时包含更新意图和局部避障，不含寻路和 PhysX 碰撞。比较性能时保持 .NET 分层编译设置一致。

### 动态局部重烘焙

参考 [Unreal 的分块导航](https://dev.epicgames.com/documentation/en-us/unreal-engine/navigation-system-in-unreal-engine)。在 Navigation Grid 把 Rebuild Seconds 设为正数，例如 0.2。模拟线程在更新跨区连接和角色决策之前比较 [PhysX 碰撞体快照](Scene/Physics/NavigationGeometry.cs)。Play 时也可点 **Update changed areas**，或由游戏脚本调用 `BakeChanges()`。移动和新建的物体会在 PhysX 完成同步后反映到导航。零秒表示手动更新。

- 新增、移除、移动、旋转、缩放或改变层时，按旧位置和新位置的包围盒分别扩大角色半径，合并重复单元格，重采样这些列中的所有楼层。忽略触发器和无关层。参数或网格原点改变后回退到完整重建。
- A* 直接使用更新后的高度。多边形模式只重建高度改变的块和读取该区域边缘的相邻块。每块读取两格边界，最多 8 × 8 块。Detour 重新连接块间通道。没有采样值变化时保留已有路径缓存。Inspector 显示上次重采样的列数、改变的高度数与重建块数。
- [回归测试](testcase/Physics/NavigationBakeCases.cs) 覆盖四块交界处开关门、桥面、移动碰撞体、整片清空恢复和第 64 块。运行 `dotnet run --project testcase/Physics -c Release -- --bake`，比较 97 × 97 双层场景的 48 次变化与完整重建，输出每次耗时与调用线程托管分配。重烘焙仍在模拟线程同步执行，大范围变化会增加该帧耗时。

### 跨区寻路和跳跃连接

1. 在起点地面摆一个空物体，添加 **Navigation Link**。点击 **Create landing**，用 **Select landing** 选择另一端，移动到目标地面。也可以指定现有的 Landing 物体。Scene 视图用箭头表示方向，黄色弧线只示意跳跃。
2. From Surface 和 To Surface 留空时按两端的有效采样高度匹配导航面。区域重叠时可分别指定包含 Navigation Grid 的物体。两端可在同一张地图的孤岛上，也可以分属不同模式的地图。
3. Motion 选择 **Walk** 或 **Jump**。Walk 需要连续地面，Jump 使用角色的 Jump Height、Speed、碰撞层、重力和固定步长。取消 Bidirectional 后只允许从起点前往 Landing。Cost 是连接长度的倍率。禁用组件、停用终点或移动标记后，导航在模拟同步时更新。

手工连接参考 [Unity NavMesh Link](https://docs.unity3d.com/Packages/com.unity.ai.navigation@2.0/manual/NavMeshLink.html)。区内由 Grid A* 或 Detour 寻路，区间由 [NavigationMap](Scene/NavigationMap.cs) 用 A* 搜索，按所有手工连接中最低的成本倍率下调直线距离估计。两端间的区内距离按需缓存，重烘焙或连接变化后失效。单区查询仍可用 `grid.FindPath`。跨区用 `world.Navigation.FindPath(start, goal, points, crossings, motor, fixedStep)`。省略 motor 只检查连通性和成本。

[导航代理](Scene/NavigationAgent.Links.cs) 在规划和出发时按实际固定步逐步检查胶囊轨迹，单段最多 1,024 步。进入连接后由 Character Motor 逐步移动，着陆后重新寻路。起跳后出现的动态障碍仍可能让动作失败。[测试](testcase/Physics/NavigationLinkCases.cs) 覆盖单向、反向、成本、断路、修改连接、低顶避让、步行，以及 30、60 和 120 Hz 下两次连续跳跃和返回。

### 自动寻找跳点

在 Navigation Grid 将 **Auto Jump Distance** 设为正数，例如 3.5 米。默认 0 关闭。Grid 与 Polygons 均可用。播放时选中该物体，Scene 显示候选弧线，Inspector 显示候选数量。代理在规划时按实际跳高、移动速度、碰撞层和重力检查整段飞行轨迹，起跳前复查。

- [生成器](Scene/NavigationGrid.Jumps.cs) 在一张图内的同一行或列寻找隔着缺口或高度差的两个地面，往回各收至少一个角色半径。距离上限包含两侧回退。Jump Rise 限制向上高差，Jump Drop 限制下落高差。满足单向条件时只生成该方向。
- Jump Spacing 合并相邻通道，单图最多 64 对候选。手工连接两端都落在候选端点的间距范围内时由手工连接决定方向，即使只允许单向也不会自动补一条反向连接。斜向和跨图跳跃仍用手工标记。
- 自动连接成本为长度的 1.25 倍。查询结果 `NavigationCrossing.Generated` 为真时，`Link` 为空。自动连接只保存在当前模拟里。重新烘焙或局部采样结果发生改变时重新生成，网格模式还会标记地面连通区域，避免反复搜索断路。可在[物理用例](testcase/Physics/NavigationLinkCases.cs) 检查双层桥、落点移除、单向跳落、低顶和无托管分配的重复查询。

## AI 行为

[导航代理](Scene/Navigation.cs) 按 Sight Degrees 以本地负 Z 轴为朝向检测目标。视线被障碍阻挡后，代理在 Memory Seconds 内搜索最后感知到的位置。Audio Source 的 Noise Radius 大于零时开始播放会通知 Hearing Range 内的代理，脚本也可调用 Hear。默认感知顺序为可见目标、短时记忆、巡逻。

[行为树](Scene/Behavior.cs) 的 Selector 每步重新检查优先级，Sequence 记住正在运行的子节点，While 用条件中断任务，Wait 使用模拟时间。每个角色独立创建一棵树。脚本可以替换 NavigationAgent.Planner，在动作回调中调用 Navigate 设定当前固定步的目标。未发出移动请求时停止转向。

通过共享黑板传递小队情报时，在场景中创建一个节点，添加 **Blackboard**。将各角色 Navigation Agent 的 Blackboard Node 指向它。每块黑板最多保留 64 个区分大小写的数值或位置。键名可用汉字、字母、数字、下划线、连字符和点，最长 48 个字符。运行时数据在停用后清空，场景和预制体保留引用与行为树。

- 让侦察员在 Sequence 中先执行 Report Target，再执行 Chase。Report Target 仅在看见目标时写入坐标，可指定有效秒数，默认 3 秒，0 表示一直保留。
- 队友在 Selector 中把 Move To Report 放在 Patrol 之前，两个行动者的报告键都填 `target`。报告过期后队友恢复巡逻。While Key 可在条目失效时打断一整段任务。
- Write Number、Number At Least、Has Key、Clear Key 适合传递警戒级别等信号。键的类型在删除前固定。Play 时选中角色或黑板可查看键、值和剩余时间。每个固定步先清除过期条目，再按脚本执行顺序读写，同一步内后执行的角色能看到之前的写入。

选中带 Navigation Agent 的角色，点击 **Create behavior tree** 即可编辑[场景内的行为树](Scene/NavigationAgent.Tree.cs)。每行菜单可以增删子步骤、调整优先顺序、包装成 Sequence、将子节点提升一级。Selector 优先尝试上方分支，Sequence 依次执行，While Visible 和 While Remembered 在条件失效时打断子步骤。每棵树最多 128 个节点，根节点下最多八层。切到 Play 后查看最近一次固定步的执行结果，横线代表本步没有访问该节点。

可以用 Visible、Has Memory 和 Within Range 判断感知状态，Wait 参数为秒，Within Range 和 Flee 参数为米。Move Home 和 Move To Destination 会持续请求移动直到到达。Chase、Search、Patrol、Flee 仅请求当前步的移动，Idle 本身不发出请求。树结构跟随场景和预制体保存。运行中替换 Planner 可接管逻辑，SetTree 可换用另一棵树。读档会重置等待计时。

[局部避让](Scene/NavigationCrowd.cs) 在所有代理完成规划后统一取样期望速度，在 Prediction Seconds 内比较多个转向候选，避开预计交会的邻居。拥堵时仍可能等待。动态实体碰撞由角色控制器和 PhysX 负责。测试覆盖桥上下通行、没有楼梯时的断路、加梯后的跨层路径、两人迎面通过、行为中断和听觉。

## 角色动画

### 把 FBX 动作转到另一副骨架

导入两个 FBX，在 Project 选中源 FBX 下的动画，在 Inspector 的 **Retarget animation** 选择目标 FBX。工具按节点名忽略命名空间和大小写匹配，重名留空。依次选择 Source joint 和 Target joint 可手动调整，Skip 跳过。选择 In place 时只转旋转。需要保留行走位移时，在 Motion joint 指定一根带位移轨道的骨骼，用 Motion scale 调整距离。

**Bake animation** 在 Assets 下写入新的 `.anim`，不会覆盖已有文件。在目标模型根节点的 Animation Player 选择这个片段即可播放、过渡或混合。命令行可批量处理已同名匹配的骨架。参数依次为工程目录、源 FBX、动作名、目标 FBX、输出路径、可选位移骨骼和倍率。文件路径相对于 Assets。

```powershell
dotnet run --project Tools/AssetBuilder -c Release -- --retarget Game Scout.fbx Move Guard.fbx Animations/Step.anim Upper 0.25
```

[转换器](Tools/AssetBuilder/AnimationRetargeter.cs) 以导入的初始姿势为参照，在父骨骼坐标系间转换相对旋转。保留目标骨长、关键帧时间、插值标记和事件。映射的节点应满足相同的祖先关系，可含额外静止辅助节点。缩放曲线和表情属性留给目标模型，脚底接触需要另配 IK。输出只引用目标的元素编号，修改骨骼结构后应重新生成。[算法测试](testcase/Assets/RetargetCases.cs) 与 [GPU 蒙皮回读](testcase/Rendering/Program.cs) 分别检查姿势和顶点。

### 动画混合

在单片段 Animation Player 上点击 **Create 2D blend tree**，给每个点选择动画。可以拖动点或输入 X 和 Y，Add point 在现有三角形内增加一点。Driver 和 Driver Y 可分别选参数、手柄或键盘轴、地面速度、角色本地横向或前向速度。Play 时在 Animation preview 的图中拖动采样位置，下面显示片段名和权重，Use animation drivers 恢复自动控制。脚本可用 SetPoint 更新参数，OverridePoint 临时覆盖自动驱动。

![二维混合图中的采样位置](Editor/Studio/Blend.png)

每个混合空间支持 3 至 32 个互异且不全共线的点。点位变化时构建 Delaunay 三角网，采样时使用重心坐标，范围外投影到最近边界。只持有当前参与混合的最多三个片段，同一片段的权重合并。各片段按归一化进度同步，由主导片段触发动画事件。[用例](testcase/Assets/BlendCases.cs) 检查权重、边界、停播释放、切换失败回退和连续采样开销。

- 光栅视图在 [Skinning 计算通道](resources/coast/Skin.comp.glsl) 做线性混合蒙皮，默认开启。首次使用上传权重和网格，骨骼运动只更新变换和法线矩阵，形态变化额外更新源顶点，静止时复用已有结果。剔除使用各骨骼影响范围合并后的保守包围盒。Editor 的 Profiler 可看 Skinning CPU/GPU 耗时，悬停在下方统计行可看派发次数、顶点数和上传量，导出 JSON 保留 `skinning`。运行时可读取 `SceneRenderer.LastSkinning`。
- `SceneFrame.GpuSkinning = false` 强制 CPU 参考路径。射线场景、纯形态变形、超过单个源缓冲 128 MB、每顶点超过 256 个影响或超过 65,535 个工作组的网格走 CPU。拾取或显式读取 `MeshFilter.Deformed` 时按需生成当前姿态。运行 `dotnet run --project testcase/Rendering -c Debug -- --skin` 直接[比对 GPU 顶点](testcase/Rendering/SkinningCases.cs)，覆盖 4 种分配器、8 骨骼、128 组姿态、非均匀缩放、动画暂停和 CPU 回退。
- FBX 的 BlendShapeChannel 保留每段形态的权重。播放器按 DeformPercent 曲线在相邻形态之间插值，先叠加稀疏顶点和法线偏移，再做骨骼蒙皮。权重限制在已导入的关键形态范围。手动调用 [MorphChannel.Override](Scene/MorphChannel.cs) 或在 Play 模式的 Blend shapes 面板调整权重，Reset 或 Use clip weight 恢复曲线。导入器版本已更新，旧工程需重新导入原始 FBX 才有形态通道数据。
- [TwoBoneIK](Scene/TwoBoneIK.cs) 加在手或脚，父节点是肘或膝，祖父节点是肩或髋。指定链外的 Target 作为目标，Pole 指定弯曲方向，Weight 混合姿势，Rotation Weight 控制末端朝向。上级使用均匀缩放。每帧在动画采样后、蒙皮前求解，无法触达时保持骨长。
- 在脚部的 Two Bone IK 勾选 Ground Foot 后，PhysX 向下探测 Ground Layers 内的地面，忽略触发器和角色自身。Sole Height 是踝关节到鞋底的距离，Sole Up 为脚部局部上向量。将 Rotation Weight 设为 1 可让脚底贴合坡面。Step Up 控制向上探测高度，Plant Height 控制落脚距离，Release Margin 用于避免抬脚临界点反复吸附。Lock Radius 限定脚相对落点的水平偏移，设 0 仅贴地。移动平台使用局部落点，角色离地、支撑失效或目标超出腿长时不再施加约束。Inspector 的 Live simulation 显示支撑物和接触高度。[足底测试](testcase/Scene/FootCases.cs) 覆盖旋转平台、斜坡和胶囊角色起跳。
- [FBX 测试](testcase/Assets/ModelFixture.cs) 包含两个材质槽、一个移动骨骼和两个中间权重。运行 Rendering 的 `--imports` 检查每个顶点和实际绘制面积，附加输出目录可保存起始、中间、结束和手动控制帧。

### 动作匹配

参照 [Unreal Engine Motion Matching](https://dev.epicgames.com/documentation/en-us/unreal-engine/motion-matching-in-unreal-engine)，[动画播放器](Scene/AnimationPlayer.Motion.cs) 可从各动画片段的候选帧中选择起点。原来的一维和二维混合配置默认保持插值播放。

1. 在 Animation Player 配置混合树，勾选 **Motion Matching**。一维可用 Ground Speed，二维可用 Local Right Speed 和 Local Forward Speed。使用原地动画时，Motion Root 保持 −1，把阈值或点坐标设为对应动画的移动速度。
2. 带根位移的动画可将 Motion Root 设为对应的模型元素编号。普通单节点动画填 0。以该节点的局部 X 和 −Z 作为右和前，计算未来 0.2 秒和 0.5 秒内的平均速度。根节点水平位置留给游戏逻辑，动画仍控制垂直位置。缺少该位置轨道的片段使用手填速度。脚本可给 `FutureInput` 设置半秒后的期望速度，默认与当前输入相同。
3. 调整 **Pose Weight** 控制关节局部位置、旋转、线速度和角速度对选择的影响。自动驱动每 0.1 秒查一次，继续播放有少量优先权。Blend Seconds 控制自动切换的过渡。预览时拖动参数或采样点会立即查询，每行由左至右对应片段的起点到终点，绿色越亮表示代价越低，橙线标记播放位置。

![动作匹配候选帧评分](Editor/Studio/Motion.png)

首次播放逐片段取得租约，以每秒约 30 帧建索引，播放时只持有当前片段。每个播放器最多 256 个绑定节点、32,768 个姿态和 1,048,576 个关节样本。没有根位移轨道的片段只保存一组目标速度。搜索先按片段的近、远期速度范围排除不可能胜出的片段，再按帧检查轨迹和关节。最坏情况仍需扫描全部姿态。`MotionScores` 按需计算上次查询的逐帧原始分，首次读取每个片段分配每帧 8 字节，复用至索引释放。预览中的 KB 统计姿态、查询快照、轨迹及其范围和已分配评分数组的有效载荷，不含对象头和资源缓存。运行 `dotnet run --project testcase/Assets -c Release -- --motion` 检查[方向、轨迹、资源释放和查询分配](testcase/Assets/MotionCases.cs)。Rendering 的 `--imports` 还检查从重定向动作切入 FBX 后的实际蒙皮画面。

### 全身 IK

当脚要留在原地、双手去够不同的物体时，给骨盆或角色根骨骼添加 **Full Body IK**。参考 [UE 的多目标与关节设置](https://dev.epicgames.com/documentation/unreal-engine/control-rig-full-body-ik-in-unreal-engine)，Toy3D 使用[阻尼最小二乘法](Scene/FullBodyIK.Solver.cs)同时求解共享关节。

1. 在手、脚或头上添加 **IK Goal**，点击 **Create IK target** 得到同位姿的独立物体。将它移到目标位置，或把 Target 设为同场景骨架外的已有物体。最近的根负责该目标。Position Weight 和 Rotation Weight 分别混合位置与朝向，0 关闭对应通道。Priority 控制冲突时的相对权重。
2. 给膝、肘等关节添加 **IK Joint**。Preferred Bend 为局部轴角向量，长度以度计，给笔直的链指定开始弯曲的方向。Mobility 设 0 锁定旋转，Max Angle 限制相对本帧动画姿势的总转角。根节点默认只旋转，增大 Max Root Shift 允许有限平移。该位移用于表现，角色运动仍由控制器处理。
3. 播放后在根节点的 **Live simulation** 检查参与的目标、关节、迭代数和最大残差。达到迭代上限会保留当前结果。输入来自每帧动画和时间轴，随后依次运行全身 IK、双骨骼 IK 和蒙皮，同一条链上的足底贴地可以覆盖前一步的结果。禁用或停播会还原姿势。

[每套骨架](Scene/FullBodyIK.cs)最多支持 16 个活动目标和 128 个参与关节。每帧在时间轴更新后，目标按最近的骨架根节点分组。嵌套骨架停用时，其目标不会转交给外层骨架。求解仍按脚本顺序执行，每个关节只累加它所影响的目标。缩放绝对值须各轴相等，兼容 FBX 根节点镜像。运行 `dotnet run --project testcase/Scene -c Release -- --body` 检查多角色分组、分支骨架、多目标姿势、镜像、容量、恢复和分配开销。Rendering 的 `--skin` 还会检查从 FBX 导入、约束更新到 GPU 和 CPU 最终画面的一致性。

## 实体渲染

参考 [UE MassEntity](https://dev.epicgames.com/documentation/en-us/unreal-engine/overview-of-mass-entity-in-unreal-engine) 和 [Unity Entities](https://docs.unity3d.com/Packages/com.unity.entities@1.3/manual/concepts-archetypes.html)。在同一场景保留有层级和脚本的 GameObject，密集的同类数据可放进 [EntityStore](Core/Entities/EntityStore.cs)。在 Editor 给空物体添加 **Wave Field**，自动补足 Mesh Filter、Mesh Renderer 和 Entity Renderer。播放时在 Live simulation 中查看实体、块、缓冲容量和并发上限。

![相同原型的 12288 个动态实例](Examples/Physics/Field.png)

- [示例](Examples/Physics/Assets/Field.toy3d) 用 4 个场景节点驱动 128 × 96 个方柱。用 `dotnet run -c Release -- --scene Examples/Physics/Assets/Field.toy3d` 打开。发布包运行 `Toy3D.exe --scene Field.toy3d`。
- [EntityRenderer](Scene/EntityRenderer.cs) 把节点的网格和材质作为模板。`Spawn(pose, tint)` 返回实体句柄。脚本可以给它附加自己的运动或生命值列。更新 `EntityVisual` 调用 `Move` 保留前一帧位姿，坐标相对于模板节点。关闭模板会回收对应实体。
- [提交绘制](Runtime/Rendering/SceneFrame.Entities.cs) 在场景线程取数，沿用现有相机、视锥剔除、材质、阴影与实例合批。`SceneFrame.Pick(screen, out var entity)` 返回模板节点 ID，并给出命中实体句柄。模板可以有多个材质区，同一模板的各实例共享网格。实体没有独立的 GameObject、PhysX 刚体或脚本生命周期。

## 分区预制体

Project 中选择 .prefab，点击 Edit prefab 可单独编辑源文件。点击 Add as streaming cell，或者在物体上添加 Streaming Cell 并指定 Prefab。移动标记可以平移整个分区，子树保留预制体的本地位姿。默认由主相机的 XZ 坐标决定距离。可指定 Observer 跟踪玩家，也可以关闭 Planar 使用三维距离。进入 Load Distance 开始加载，超过该距离加 Unload Margin 后卸载。Play 时 Inspector 显示加载数量、状态、错误和重试按钮。

按距离优先调度，每个世界同时最多四个读取任务。后台读入、解压并校验，主线程每帧最多展开一个预制体。退出范围或停止播放会取消待处理的请求。重新进入时重建子树，碰撞体随下一个物理步加入或移除。单个预制体的场景描述上限为 16 MB，贴图和网格继续使用各自的资源缓存。与 [Coast 的网格流送](Runtime/Rendering/README.md) 可独立使用。

支持 Transform、Mesh Filter、Mesh Renderer、Local Light、Collider 和 Spin。动态刚体、角色和长期任务状态应放在常驻节点。运行时加载的子树和专用材质不进入存档，保存时对它们的可空引用写成空值。多人场景使用各端自己的观察位置，涉及联机角色碰撞的内容应常驻。[逻辑测试](testcase/Assets/StreamingCases.cs) 覆盖 32 个分区、传送、读取中停止、回收、存档重建与 PhysX 射线。[渲染测试](testcase/Rendering/SceneRenderingCases.cs) 在相机固定时移动观察者，检查进入、保持和卸载后的 Vulkan 画面。

## 单机场景与存档

启用场景设置 Game Menu，从项目入口启动单机 Player 后按 Esc，运行时用自研 UI 绘制中英文菜单。窗口尺寸、全屏、帧率上限、主音量、音频输出、扬声器布局和语言在应用后保存。联机与 Editor 不会弹出单机菜单。存储位置是 `%LOCALAPPDATA%\Toy3D\<启动场景资产 GUID>`，分别保存 Desktop.json 和独立的 Slot-N.save 文件。

[GameSession](Scene/GameSession.cs) 从 `Node.Scene.Session` 访问。OpenScene 接受目录中的相对场景路径，先解析，进入下个引擎更新时启动新场景，成功后释放旧模拟。启动失败保留原场景，触发 LoadFailed。脚本可调用 Save、Load、Restart。菜单提供三个槽，接口支持 1 至 9。存档保存带序列化标记的场景字段和当前资源修订，采用原子写入。角色位置、拾取物激活状态等可以恢复。原生求解器缓存、音频播放光标和未序列化脚本变量在恢复时重新初始化。新存档使用格式 2，末尾保存文件头和场景内容的 SHA-256，用于发现损坏。仍可读格式 1。场景数据上限为 16 MB。

默认拒绝不同场景修订的存档。如果更新内容时需要保留旧进度，在 Project 选择旧版场景，复制 Scene revision。也可以从已发布的 Content/Library/catalog.json 提取旧场景条目的 Revision。新版场景启用 Game Menu 后在场景设置的 Save compatibility 中添加这一修订。在要保留进度的对象上添加 [Save Transfer](Scene/SaveTransfer.cs)，选择激活状态、本地位姿或刚体速度。保留场景和对象 ID，迁移本地位姿时还要保留父级 ID。

加载时以新版场景为基础，只导入这些字段。新加的对象和组件使用新版配置。被移除的对象、未标记的状态和临时生成的物体不会跨版本复制。若没有匹配对象、层级不符或校验失败，原场景保持运行。迁移过程不会回写原存档，可另存到空槽。[测试](testcase/Assets/SaveCases.cs) 中包含按版本 1 的数据布局构建旧存档并校验升级结果的用例。

## 检查入口

```powershell
dotnet build Toy3D.slnx -c Release
dotnet run --project testcase/Profiling -c Release
dotnet run --project testcase/Assets -c Release
dotnet run --project testcase/Assets -c Release -- --realtime-audio
dotnet run --project testcase/Assets -c Release -- --surround
dotnet run --project testcase/Assets -c Release -- --audio-output
dotnet run --project testcase/Assets -c Release -- --hrtf
dotnet run --project testcase/Assets -c Release -- --blend
dotnet run --project testcase/Assets -c Release -- --retarget
dotnet run --project testcase/Assets -c Release -- --timeline
dotnet run --project testcase/Scene -c Release
dotnet run --project testcase/Scene -c Release -- --body
dotnet run --project testcase/Scene -c Release -- --curves
dotnet run --project testcase/Rendering -c Debug -- --skin
dotnet run --project testcase/Scene -c Release -- --particles
dotnet run --project testcase/Rendering -c Debug -- --emitter
dotnet run --project testcase/Physics -c Release
dotnet run --project testcase/Physics -c Release -- --navigation
dotnet run --project testcase/Physics -c Release -- --links
dotnet run --project testcase/Assets -c Release -- --map
dotnet run --project testcase/Rendering -c Debug -- --map
dotnet run --project testcase/Assets -c Release -- --surface
dotnet run --project testcase/Rendering -c Debug -- --surface
dotnet run --project testcase/Rendering -c Debug -- --imports
dotnet run --project testcase/Rendering -c Debug -- --relay
dotnet run --project testcase/Rendering -c Debug -- --split
dotnet run --project testcase/Rendering -c Debug -- --cells
dotnet run --project testcase/Rendering -c Debug -- --lamps
dotnet run --project testcase/Rendering -c Debug -- --cuts
dotnet run --project Editor -c Release -- --project Examples/Relay --smoke-test
```

资源测试涵盖格式校验、混音、动画过渡、控制点权重和租约归还。场景测试使用真实回环 TCP，检查两个客户端和断线重连。渲染测试从裁剪后的内容启动，逐帧验证角色、AI、拾取、动画和声音。Editor 测试走窗口键盘事件、Inspector 时间滑块和运行副本恢复、时间轴录制与拖动、Profiler 捕获与 JSON 导出。
