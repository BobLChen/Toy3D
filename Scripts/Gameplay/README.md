# 游戏脚本

在本目录或子目录编写 C#。SceneGraph 项目会把这些源码一起编入 Editor、资源工具、Player 和专服使用的程序集。场景只能引用编译进引擎的类型，打开外部游戏工程不会执行它附带的 C# 源文件。

1. 参照 [OrbitCamera](OrbitCamera.cs)，给公开的非抽象类添加唯一且稳定的 `[EngineType("名字")]`，提供公共无参构造函数，继承 `ScriptComponent`。需要保存并在 Inspector 编辑的字段或属性使用 `[EngineProperty]`。引用可删除的对象或组件时，使用 `GameObject?`、`Camera?` 等可空类型。
2. 编译并打开 Editor，在 Hierarchy 选择对象，在 Inspector 的 Add component 中添加脚本。新增类型或修改持久化字段结构后重新构建、重开工程。修改已有方法体可以沿用 Editor 热重载。不需要修改类型注册表或菜单代码。
3. 试用相机时选中 Main Camera，添加 Orbit Camera，把 Target 设为角色。运行后可通过 LookX、LookY 和 Zoom 控制相机。Obstacle Layers 控制相机避障层，Follow Seconds 控制跟随时间。双人时选择对应的 Input Player。

删除节点、整棵子树或单个组件时，引擎会清空其他组件里指向它们的可空引用。`GameObject?[]` 和 `List<Component?>` 保留原来的长度和下标，对应位置变成 `null`。仍被非空引用、非空集合元素或持久化只读属性引用的目标需要先解除关联，或连同引用它的节点一起删除。

脚本启用时调用 Start，固定步长调用 FixedUpdate，普通帧调用 Update，动画、IK 和蒙皮后调用 LateUpdate。禁用、删除对象或结束模拟时调用 Stop，重新启用会重新启动。运行中新增脚本会在下一次同步时启动。联网时普通脚本由主机或专服执行。需要在客户端也执行的相机等本地表现脚本可继承 `PresentationScript`，客户端没有权威物理步进。

## 在打包游戏中生成对象

给工程中的 `.prefab` 和 `.material` 使用项目相对路径或保存它们的 GUID。以下代码可放在脚本的 Start 中，示例资源来自 Starter 工程。

```csharp
var scene = Node.Scene;
var catalog = scene.Assets!.Catalog;
var cube = scene.Instantiate(catalog["Cube.prefab"].Id, Node);
var tint = scene.LoadMaterial(catalog["Coral.material"].Id);
cube.Get<MeshRenderer>()!.Material = tint;
```

每次生成产生独立对象，预制体内部共享的材质只复制一次。删除对象或移除渲染器后，无渲染器引用的预制体副本材质会自动回收。通过 LoadMaterial 显式导入的材质由调用方管理，最后一个使用者释放后可调用 `scene.DeleteMaterial(tint)`。输入资源在完成反序列化后归还缓存，零预算下立即释放。直接 Instantiate 只创建本机对象。要将动态对象同步给其他玩家，请在主机或专服使用 [Multiplayer.Spawn](../../Scene/Multiplayer.Spawning.cs)。
