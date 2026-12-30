# PhysX 撞击示例

在仓库根目录启动 Player，或在 Visual Studio 中选择 **Toy3D (PhysX)**。

```powershell
dotnet run -c Release -- --physics
```

[Impact.toy3d](Assets/Impact.toy3d) 包含一个 17 kg 球体、25 个各重 1 kg 的方块和一个静态地面。初速度来自场景，左上角计数来自球与方块的接触事件。同一方块分离后再次接触会重新计数。**R** 复位并重播，**空格** 暂停或继续，**.** 暂停并前进一个固定步，**Home** 重置视角。启动时追加 `--no-ui` 可以隐藏面板。

![撞击前](Ready.png)

![第 38 个物理步的撞击画面](Impact.png)

## 布料和破碎

```powershell
dotnet run -c Release -- --scene Examples/Physics/Assets/Fabric.toy3d
```

在 Editor 的 Physics 项目中打开 [Fabric.toy3d](Assets/Fabric.toy3d)，按播放。左侧布料用两个顶角固定在架子上，右侧球体撞碎墙板。下图来自 Vulkan 渲染测试的第 50 个物理步。

![受风的幕布与碎裂的墙板](Fabric.png)

- 给空对象或 Quad 添加 [Cloth](../../Scene/Physics/Cloth.cs)。初始布面位于本地 XY 平面，尺寸跟随初始缩放。Pins 选择固定上沿、两个顶角、左沿或自由下落。Wind 是世界坐标的加速度，Gust 控制阵风，Compliance 和 Bend Compliance 越小，约束越硬。Collision Radius 为 0 可关闭场景碰撞。每个方向支持 2 到 48 个网格单元。求解器在 CPU 上用 XPBD 距离约束处理拉伸、剪切和弯曲，用 PhysX 球体扫掠避开场景物体。碰撞只影响布料。读档时从初始布面重新求解。
- **Self Distance** 默认为 0。调高后，[布料自碰撞](../../Scene/Physics/Cloth.SelfCollision.cs) 用空间网格筛选非相邻顶点和三角形，尝试分离重叠的布层。设置值单位为米，有效间距不超过初始最小网格边长的 45%。每个固定步最多做三轮接触修正。Live simulation 可查看候选和修正次数。脚本可用 `SetParticlePosition` 移动自由顶点并清零其速度。高速穿越、边与边交叉和不同布料间碰撞尚未处理。
- `dotnet run --project testcase/Physics -c Release -- --fabric` 比较关闭和开启自碰撞时的双向折叠层间距，以及 48×48 平铺网格预热后的 64 步求解耗时和调用线程托管分配。计时包含积分和约束，未计网格上传和渲染。
- **Tear Strain** 表示自动撕裂的拉伸比例，0 关闭，0.4 表示相邻布格的垂直于裂缝的边被拉长超过 40% 时可能撕开。每个固定步优先打开受拉最强的边，数量上限为 **Tears Per Step**。旧场景保持关闭。
- 选中布料并启动 Play。在 Live simulation 里点 **Cut center** 可从中间纵向剪开，点 **Reset cloth** 复原。脚本也可以调用 `cloth.Cut(x0, y0, x1, y1)`，坐标从左上角 (0, 0) 到右下角 (Columns, Rows)。只接受内部横线或竖线。返回新断开的边数，同一段重复剪切返回 0。单条内部裂边可能仍由周围的布格连在一起，继续沿边剪开才会形成可见开口。
- [拓扑重建](../../Scene/Physics/Cloth.Tearing.cs) 按剩余连接拆分顶点，复制断开瞬间的速度、UV 和固定状态，重新生成约束、邻接和法线。原三角形数量不变。重建会分配内存，稳定求解阶段复用缓冲区。复位、停止模拟或重新载入场景会清除裂口。用 `dotnet run --project testcase/Physics -c Release -- --tearing` 检查连续和交叉切割、自动撕裂、独立坠落与回收。

![两端固定的幕布从中心剪开后各自随风运动](Torn.png)

- 给空对象或带实心 Box 碰撞体的 Cube 添加 [Breakable](../../Scene/Physics/Breakable.cs)。首次接触时 Collision.Impulse 返回作用在本物体上的法向冲量向量和，单位为 N·s。Threshold 控制门槛，Impact Layers 过滤撞击来源。每次分出 Columns × Rows × Layers 块碎片，范围为 2 至 128。碎片均分动态物体质量或 Static Mass，每片至少 1 g。Debris Seconds 为 0 时保留碎片，调用 `Repair()` 复原。读档可恢复碎片、速度和剩余存活时间。对导入模型使用下方的[实体网格破碎](#实体网格破碎)。
- **Fracture Levels** 选择 1 到 4 级。设为 3 并按 2×2×1 分块时，物体先分成 4 块，每块可以再独立碎裂两次，最终最多 64 块。Child Threshold Scale 将上一级的冲量阈值按比例传给碎片。整个物体完全破碎后最多 256 块。子碎片继承材质、碰撞层、角速度和接触位置处的线速度。单独修复某一块只回收它的子碎片，主物体过期或修复时收回整组。[分级破碎测试](../../testcase/Physics/FractureCases.cs) 还包含 PhysX 自由落地导致的二次撞碎。
- `dotnet run --project testcase/Physics -c Release` 检查冲量、质量、碰撞、固定点、读档和回收。`dotnet run --project testcase/Rendering -c Debug -- --physics` 在 GPU 上检查开场、布料变化、墙板碎裂和原版撞击示例。

## 实体网格破碎

在 [Prism.toy3d](Assets/Prism.toy3d) 中，红球会把五种材质的[棱柱](Assets/Prism.gltf)撞成 18 块，断面呈橙色。也可以在 Editor 中选中 **Azure prism**，播放并暂停，在 Live simulation 中按 **Fracture** 或 **Repair**。发布包用 `Toy3D.exe --scene Prism.toy3d`。

| 撞击前 | 破碎后第 10 步 |
| --- | --- |
| ![蓝色棱柱和红球](Prism.png) | ![保留金色边带的碎片和橙色断面](Shattered.png) |

```powershell
dotnet run --project Tools/AssetBuilder -c Release -- Examples/Physics
dotnet run -c Release -- --scene Examples/Physics/Assets/Prism.toy3d
```

给使用完整 Imported 网格的物体添加 **Breakable**。Editor 缺省添加 Convex Hull。原物体也可使用静态 Triangle Mesh，碰撞体偏移须为零。**Mesh Pieces** 每级 2 到 64 块，**Fracture Seed** 确定切面方向和偏移。按体积从大到小切割，按体积分配质量，以各自的体积质心为轴，沿用分级破碎的总量和质量限制。生成的刚体使用单个凸包，凹口处会有碰撞近似。为分离相邻碎片，生成时围绕各自质心缩小 1.5%。

[切割器](../../Scene/Physics/MeshSlicer.cs) 插值边界顶点的 UV 与法线，保留原来的材质分区。断面采用平面 UV 和 **Interior Tint**，显示颜色受 Use Model Materials 和材质覆盖影响。脚本调用 `solid.Slice(Vector3.UnitY, 0.25f)` 在本地 Y = 0.25 处切成两块。也可直接调用 `MeshSlicer.Slice(mesh, normal, distance, tint)` 得到两个网格、各自质心和体积。存档保留各碎片的切割路径，重新加载时由同一版模型恢复。

- 源网格须为单个静态、封闭、无退化面、绕向一致的连通实体。按空间位置匹配共享边，允许材质和 UV 接缝。请避免自交网格。单个输入或中间网格最多 16,384 个三角形、49,152 个顶点、256 个材质区。单次切割支持一条最多 2,048 条边的简单闭合轮廓，包括凹多边形。带孔或多轮廓截面、蒙皮和布料不适用。单次破碎的结果合计最多 65,536 个三角形，每条路径最多 24 刀。
- **Precompute** 默认关闭，打开后在开始播放时准备当前一级，重复破碎时复用。也可在播放中主动调用 `PrepareFracture()` 和 `ReleasePrepared()`。Live simulation 显示缓存的顶点和索引字节数。自定义平面每次现场切割。PhysX 在下次物理同步时创建凸包。
- [资源与物理测试](../../testcase/Assets/SolidCases.cs) 使用 `--prism` 核对封口、体积、冲量、质量、多级破碎、回收和读档，并比较现场切割与预计算的耗时和分配。[Vulkan 测试](../../testcase/Rendering/SceneRenderingCases.cs) 使用相同参数，在原生分辨率下对照读档前后的画面。

## 导入网格布料

打开 [Pennant.toy3d](Assets/Pennant.toy3d) 并选中 **Sun pennant**。播放后按 **Cut center**，中间的共享边断开，两片旗面各自下落。**Reset cloth** 恢复初始网格。在[发布包](../../PC.md#选择发布包内的场景)中可运行 `.\Toy3D.exe --scene Pennant.toy3d`。首次从源码运行时先构建工程资源。

```powershell
dotnet run --project Tools/AssetBuilder -c Release -- Examples/Physics
dotnet run -c Release -- --scene Examples/Physics/Assets/Pennant.toy3d
```

| 风吹旗帜 | 沿共享边剪开 |
| --- | --- |
| ![五种材质拼成的太阳旗](Pennant.png) | ![沿旗帜中线剪开后的运动](PennantCut.png) |

给带静态 Imported Mesh Filter 的节点添加 [Cloth](../../Scene/Physics/Cloth.Imported.cs)。使用原有三角面、UV 和材质分区，所有分区参与求解。**Weld Seams** 根据端点位置完全相同、绕向相反的共享边合并模拟粒子，保留渲染接缝。若模型含有几何重合、应当彼此独立的布层，可以关闭它。模型需要绕向一致、无退化面的三角形，每条边最多接两个面。每个组件最多 32,768 个源顶点、8,192 个三角形、撕裂前 4,096 个模拟粒子。蒙皮或形态动画与布料需使用独立的 Mesh Filter。

- Top 和 Left 以本地坐标的上边或左边为准。**Pin Band** 按包围盒高度或宽度的比例向内扩展固定区域。Corners 取最靠近两个上角的粒子。形变时固定点随节点移动。
- 弯曲约束连接共享边两侧的对顶点。自动撕裂根据这两个顶点间的距离相对静止状态的伸长率判断。脚本调用 `cloth.CutSurface(Vector3.UnitX, cloth.RestCenter.X)`，按局部静止姿态中三角形中心与平面的关系选取已有边，不会在面内新增切线。
- [项目资源测试](../../testcase/Assets/ClothMeshCases.cs) 使用 `--cloth` 检查烘焙、焊接、交叉剪切、法线、自动撕裂与资源释放。[Vulkan 测试](../../testcase/Rendering/SceneRenderingCases.cs) 使用 `--pennant` 检查真实画面、拾取与复原。

## 在 Editor 中配置

```powershell
dotnet run --project Editor -c Release -- --project (Resolve-Path Examples/Physics).Path
```

也可以选择 **Toy3D.Editor (PhysX)**。在 Hierarchy 选择 **Striker**，修改 **Rigid Body → Mass** 或 **Linear Velocity**，按播放观察结果。停止后恢复播放前的编辑数据。保存到原场景后，重新构建 Player 会复制更新的场景。

- **Collider** 定义碰撞形状和材质。仅有碰撞体时作为静态物体。每个节点支持一个碰撞体。**Box** 的 Size 是完整边长，**Sphere** 使用 Radius，**Capsule** 沿本地 Y 轴，Height 包含两端半球。Center 是局部偏移。球按最大轴缩放半径，胶囊按 X、Z 的较大缩放确定半径，过短时退化为球。
- **Rigid Body** 使用千克、米/秒和弧度/秒。启用后由物理系统更新动态物体。勾选 **Is Kinematic** 改由脚本设置 Transform，由 PhysX 推动其他动态刚体。高速动态物体可启用 **Continuous**。禁用刚体会保留静态碰撞体。禁用碰撞体或节点会在下一固定步移除物理对象。
- **Layer** 为 0 至 31，**Collision Mask** 是有符号 32 位掩码，默认 `-1` 接受全部层。双方的掩码都要包含对方的层。**Is Trigger** 只产生穿入和离开通知。射线查询另有独立的层掩码。
- **Scene settings → Gravity** 默认为 `(0, -9.81, 0)` m/s²。动态刚体允许自身非均匀缩放，父级需使用正的均匀缩放，以便将世界空间旋转写回本地 Transform。

## 从 C# 使用

在已有的 `SceneWorld world` 中创建地面和球。Player 与 Editor 播放模式已经注册 [SceneSimulation](../../Scene/SceneSimulation.cs)。

```csharp
var ground = world.CreateMesh(Primitive.Cube);
ground.Transform.Position = new(0, -0.25f, 0);
ground.Transform.Scale = new(12, 0.5f, 12);
world.Add<Collider>(ground);

var ball = world.CreateMesh(Primitive.Sphere);
ball.Transform.Position = new(0, 3, 0);
var shape = world.Add<Collider>(ball);
shape.Shape = ColliderShape.Sphere;
shape.Restitution = 0.6f;
var body = world.Add<RigidBody>(ball);
body.Continuous = true;
body.AddImpulse(new(1, 0, 0));
shape.Entered += hit => Console.WriteLine(hit.Other.Node.Name);
```

[脚本](../../Scene/Components.cs) 可在 `Start` 中订阅同一节点碰撞体的 `Entered`、`Exited`，在 `Stop` 中取消订阅。普通接触开始时提供首个世界空间接触点和指向接收物体的法线。触发器和离开事件的点与法线为零，可通过 `IsTrigger` 区分。在脚本中用 `Node.Scene.Physics.Raycast(origin, direction, distance, out var hit, layerMask)` 查询最近命中，包含触发器。查询读取上次完成的模拟状态。

[PhysicsWorld](../../Scene/Physics/PhysicsWorld.cs) 使用引擎固定时钟，默认每秒 60 步。每步依次执行脚本 `FixedUpdate`、同步配置与变换、提交力和冲量、PhysX `simulate` 和 `fetchResults`、父节点优先写回位姿、主线程派发碰撞通知。修改动态物体的 Transform 会在下个固定步直接重定位。持续施力在每次固定更新调用 `AddForce` 或 `AddTorque`，瞬时冲量用 `AddImpulse` 或 `AddAngularImpulse`。引擎用世界空间速度表示运动，局部缩放保留在 Transform 上。

## 原生构建与运行

[构建目标](../../Scene/Physics/Native/PhysX.targets) 在构建 SceneGraph 时调用 CMake 和 Ninja。[CMake 配置](../../Scene/Physics/Native/CMakeLists.txt) 固定 [NVIDIA PhysX SDK 5.9.1](https://github.com/NVIDIA-Omniverse/PhysX/releases/tag/110.3-omni-and-physx-5.9.1) 的提交和 SHA-256。首次构建需要访问 GitHub，之后 Debug 和 Release 共用 `Scene/obj/physx` 下的原生 Release 构建。Windows x64 需要 Visual Studio 的 MSVC、Windows SDK、CMake 3.24 或更新版本和 Ninja。另有 Linux 原生构建入口，本次实机验证使用 Windows x64。

[原生接口](../../Scene/Physics/Native/Bridge.cpp) 将 SDK 静态链接进 `Toy3D.PhysX.dll`，通过 [C# 绑定](../../Scene/Physics/PhysX.cs) 按需加载。发布时带上该动态库和 `ThirdParty` 下的授权文件。没有活动碰撞体时无需创建原生场景。各播放实例共享进程级 SDK，独立管理物理场景和对象，最后一个实例退出时释放 SDK。使用 CPU 刚体。另见[网格碰撞、关节、车辆和多命中查询](../../PC.md#物理查询与约束)。

场景配图由 [GPU 读回测试](../../testcase/Rendering/SceneRenderingCases.cs) 在 RTX 4080 上生成。复现命令见[物理测试说明](../../testcase/README.md)。
