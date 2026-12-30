# PC 3D 引擎功能对照

按开工时的 main 分支 `9833f95` 盘点。对照 [Unity 6 手册](https://docs.unity3d.com/6000.0/Documentation/Manual/UnityManual.html)、[Unreal Engine](https://dev.epicgames.com/documentation/en-us/unreal-engine/understanding-the-basics-of-unreal-engine) 和 [Godot 功能列表](https://docs.godotengine.org/en/stable/about/list_of_features.html)。同一类功能按项目里能实际操作的范围记录。当前验证目标是 Windows x64、Vulkan 1.4，其他桌面系统另行验证。

| 模块与参照 | 起点 | 已补能力与边界 |
| --- | --- | --- |
| 引擎核心、资源 | C# 模块、固定步长、反射序列化、GUID、增量导入、资源租约 | 跨场景状态、存档迁移、分区协作和大规模实体调度仍需验证 |
| 图形、UI | [Vulkan 渲染](Runtime/Rendering/PLAN.md)、Shader 变体、GPU 缓冲区分配、运行时 UI、Avalonia 编辑器 | 需区分特定场景效果和通用创作工具。材质图、通用粒子编辑和渲染调试器仍有差距 |
| [PhysX 物理](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Physics.html) | 单碰撞体、刚体、接触、触发、最近射线 | 多命中、重叠、扫掠和五种关节见下文。[UE 物理](https://dev.epicgames.com/documentation/en-us/unreal-engine/physics-in-unreal-engine)中的布料、破碎、车辆等仍需实现 |
| 动画 | FBX 曲线、蒙皮、变形资产读取 | 需要播放、混合、蒙皮、事件与编辑器预览 |
| [音频](https://dev.epicgames.com/documentation/en-us/unreal-engine/audio-in-unreal-engine) | FBX 媒体元数据 | 需要播放、混音、空间化、总线与设备管理 |
| [输入](https://docs.unity3d.com/Packages/com.unity.inputsystem@1.14/manual/Actions.html) | 样例硬编码按键 | 需要引擎动作、重映射、手柄、游戏视图输入 |
| [AI](https://dev.epicgames.com/documentation/en-us/unreal-engine/artificial-intelligence-in-unreal-engine) | 无通用导航 | 需要导航、感知、决策和调试 |
| [联网](https://dev.epicgames.com/documentation/en-us/unreal-engine/networking-and-multiplayer-in-unreal-engine) | 无多人会话 | 需要主机、客户端、复制、插值、权限、断线与重连 |
| 编辑器 | 场景层级、Inspector、撤销、预制体、运行快照、热重载 | 新组件沿用 C# Inspector，仍需专用资产编辑器和性能视图 |
| [构建发布](https://dev.epicgames.com/documentation/en-us/unreal-engine/packaging-your-project) | 需用户单独指定工程 | Windows 自包含发布、依赖裁剪和自动启动。暂无安装程序、签名和差分补丁 |

## 导出 Windows 游戏

在 Editor 中保存项目，设置启动场景，停止播放。从 File → Build Windows player… 选择父目录，生成独立的 Windows 时间戳目录。也可以从引擎仓库运行以下命令，目标目录需尚不存在。

```powershell
dotnet run --project Tools/AssetBuilder -c Release -- --publish Examples/Physics .\bin\ImpactGame
.\bin\ImpactGame\Toy3D.exe
```

发布机需要本工程的构建工具链。分发整个输出目录，玩家需要兼容 Vulkan 的驱动。导出收集所有场景、预制体、材质和它们的依赖，排除未引用文件和已编译的 shader include。运行时通过路径动态查找且未被这些入口引用的资源不会自动打包。工具在独立目录完成构建和校验后才将结果移至目标目录。测试见 [资源用例](testcase/Assets/Program.cs)。

## 物理查询与约束

在脚本通过 `Node.Scene.Physics` 使用 [RaycastAll、Overlap、Sweep](Scene/Physics/Queries.cs)。射线指定方向和距离，扫掠传位移向量。可排除自身、触发器或指定层。多命中结果按距离排序，借用缓冲区在该场景下次多命中查询前有效。重叠只返回碰撞体。盒子传完整尺寸，胶囊沿 Y 轴，高度含两端球冠。

在动态刚体节点加 [Joint](Scene/Physics/Joints.cs)，可连接另一碰撞体或固定到世界。锚点在对应刚体的局部坐标系内，以米为单位。Hinge 绕约束坐标系 X 轴转动，限制用度，马达速度用度每秒。Slider 沿 X 轴移动。Distance 使用最小与最大距离，刚度大于零时启用弹簧。Ball 保留旋转自由度，Fixed 锁定相对姿态。断裂阈值为零时无限制。删除连接对象会禁用关节。参考 [PhysX 场景查询](https://nvidia-omniverse.github.io/PhysX/physx/5.8.0/docs/SceneQueries.html) 和 [关节](https://nvidia-omniverse.github.io/PhysX/physx/5.8.0/docs/Joints.html)，桥接编译使用工程锁定的 SDK。运行 `dotnet run --project testcase/Physics -c Release`。
