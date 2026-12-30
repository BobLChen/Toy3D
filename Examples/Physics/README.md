# PhysX 撞击示例

在仓库根目录启动 Player，或在 Visual Studio 中选择 **Toy3D (PhysX)**。

```powershell
dotnet run -c Release -- --physics
```

[Impact.toy3d](Assets/Impact.toy3d) 包含一个 17 kg 球体、25 个各重 1 kg 的方块和一个静态地面。初速度来自场景，左上角计数来自球与方块的接触事件。同一方块分离后再次接触会重新计数。**R** 复位并重播，**空格** 暂停或继续，**.** 暂停并前进一个固定步，**Home** 重置视角。启动时追加 `--no-ui` 可以隐藏面板。

![撞击前](Ready.png)

![第 38 个物理步的撞击画面](Impact.png)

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

两张配图由 [GPU 读回测试](../../testcase/Rendering/SceneRenderingCases.cs) 在 RTX 4080 上生成。复现命令见[物理测试说明](../../testcase/README.md)。
