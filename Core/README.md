# Toy3D.Core

[Toy3D.Core](Toy3D.Core.csproj) 只依赖 .NET 11。Core、对象、反射和序列化共用一个程序集，测试可以在没有 Vulkan SDK、GPU 和 Avalonia 的机器上单独运行。

## 启动与更新

[EngineHost](EngineHost.cs) 由创建它的线程驱动。[Player](../Player/Program.cs) 用它管理场景脚本和每帧更新。

```csharp
using Toy3D.Core;

using var engine = new EngineHost(log: e => Console.WriteLine($"[{e.Category}] {e.Message}"));
engine.Add(new Game(), typeof(Input));
engine.Add(new Input());
engine.Start();
engine.Tick(1.0 / 60);
engine.Paused = true;
engine.Step();

sealed class Input : IEngineModule { }
sealed class Game : IEngineModule
{
    public void Start(EngineHost engine) => _ = engine.Get<Input>();
    public void FixedUpdate(in FrameTime time) { }
    public void Update(in FrameTime time) { }
    public void Stop() { }
}
```

- 每个具体模块类型注册一次。启动前解析全部依赖，缺失或成环时没有模块被启动。启动、更新和固定更新按依赖顺序执行，停止按相反顺序执行。进入过 `Start` 的模块都需要能处理部分初始化后的 `Stop`。
- `Tick` 接收以秒为单位的真实帧间隔。固定更新默认每秒 60 次，单帧最多补 8 次，丢弃额外的整步并保留小数余量。传给 `FixedUpdate` 的时间按固定步累计，传给 `Update` 的时间按实际帧间隔乘 `TimeScale` 累计。暂停时 `Step` 前进一个固定步并更新一次。
- 后台任务可使用 `engine.Stopping` 取消，通过 `engine.Post` 把结果交回引擎线程。每次 Tick 先处理已排队的回调，暂停时也会处理。回调中再次提交的工作留到下一帧。启动或更新异常会停止引擎并清理资源，多个清理错误汇总在 `AggregateException` 中。停止后请新建宿主。

## 创建对象、编辑属性和存档

```csharp
using Toy3D.Core.Objects;
using Toy3D.Core.Reflection;
using Toy3D.Core.Serialization;

var types = new TypeRegistry();
var schema = types.Register<Part>();
var serializer = new ObjectSerializer(types);
using var objects = new ObjectStore();
var a = objects.Create<Part>("主体");
var b = objects.Create<Part>("附件");
schema["Weight"].SetValue(a, 2.5f);
a.Child = b;
b.Child = a;

byte[] json = serializer.Serialize(objects);
using var loaded = serializer.Deserialize(json);
var copy = loaded.Find<Part>(a.Id)!;
Console.WriteLine(copy.Child!.Child == copy);

[EngineType("sample.part")]
sealed class Part : EngineObject
{
    [EngineProperty(Label = "重量", Group = "物理", Minimum = 0, Maximum = 100)]
    public float Weight { get; set; } = 1;

    [EngineProperty] public Part? Child { get; set; }
}
```

[ObjectStore](Objects/ObjectStore.cs) 在单线程内管理独立对象集合。跨存档引用使用 GUID，运行期可用 `ObjectHandle<T>` 弱引用某个实例。单个对象销毁或整个集合释放后，旧句柄立即失效。同一 GUID 重新加载不会使旧句柄重新生效。外部直接保存的 C# 强引用仍可能存在，访问前可检查 `IsAlive`。销毁对象前应先清除其他持久属性中指向它的引用。

[TypeRegistry](Reflection/TypeRegistry.cs) 只接收显式注册且有公开无参构造函数的类型。注册表随宿主或文档管理。引擎类型名和成员的 `Name` 是稳定存档标识，重命名 C# 成员时可保留原标识。跨程序集更新后需要为新类型建立新的注册表。

| 属性标记 | 行为 |
| --- | --- |
| `[EngineProperty]` | 显式加入反射和存档，支持实例字段、属性、私有成员和继承成员 |
| `Label / Group / Order` | 定义 Inspector 标题、分组和顺序，可通过 `InspectorProperties` 生成控件 |
| `Minimum / Maximum / Step` | 数值范围和编辑步长，十进制控件使用 `DecimalRange` |
| `ReadOnly / Hidden` | 分别禁止通过反射编辑、从 Inspector 隐藏，保留存档能力 |
| `Transient / Required` | 分别表示仅运行时有效、读档时必须提供，两者互斥 |

反射赋值、存档和读档执行类型、非空性、数值范围和引用归属校验。直接赋值遵循成员自身的 C# setter。支持布尔、整数、浮点、decimal、字符串、GUID、命名枚举值、Vector2/3/4、Quaternion、引擎对象引用、可空值，以及这些类型的一维数组和 `List<T>`。

## 批量实体与并行任务

[EntityStore](Entities/EntityStore.cs) 将拥有同一组组件的实体放入相同原型（archetype），用连续数组保存每种组件。组件仅限 `unmanaged` 类型。每块按约 32 KB 分配，最多 1,024 行。句柄记录所属存储、槽位和代次。增删组件或移动行不会改变句柄，销毁后槽位重用会更新代次。

```csharp
using System.Numerics;
using Toy3D.Core.Entities;

using var entities = new EntityStore();
var moving = entities.Query.With<Position>().With<Velocity>();
var id = entities.Create(moving);
entities.Set(id, new Velocity(Vector3.UnitX));
entities.Run(moving.Without<Frozen>(), new Move(1f / 60));
Console.WriteLine(entities.Get<Position>(id).Value);

readonly record struct Position(Vector3 Value);
readonly record struct Velocity(Vector3 Value);
readonly record struct Frozen;

readonly record struct Move(float Seconds) : IEntityJob
{
    public void Execute(EntityChunk chunk)
    {
        var p = chunk.Values<Position>();
        var v = chunk.Values<Velocity>();
        for (int i = 0; i < p.Length; i++) p[i] = new(p[i].Value + v[i].Value * Seconds);
    }
}
```

- 由创建存储的线程负责查询构造、结构编辑和调度。`Set` 可添加或更新，`Remove<T>` 移除一个组件，`Destroy` 销毁实体。检查旧句柄用 `Alive`。单个存储最多 64 种组件、4,096 种组合、1,048,576 个槽，组件和句柄分块缓冲最多 512 MB。`TrimExcess()` 释放空块和空组合，保留已有查询及存活实体的句柄。`BufferBytes` 只统计块内数组的有效容量，排除对象头、槽位表和调度元数据。
- [Run](Entities/EntityJobs.cs) 返回处理的行数。每个存储最多缓存 16 组查询匹配结果，创建新组合后按需更新，清理时释放。第三个参数指定并发上限，1 表示只用当前线程，0 自动选择，范围 0 到 64。任务结构按块复制，拥有当前块独占的列。只访问在 `With<T>()` 声明过的列。并行任务请避免写入捕获的共享对象。所有工作完成后才返回，下一次 Run 可以读取上一次的结果。
- 任务内用 `chunk.Destroy(i)` 标记行，成功结束后倒序移除并用末行填空。若抛出异常，调度器等所有工作结束再向调用者抛出，取消本轮待删除标记，已写入的列值仍保留。
- 在脚本中使用场景自己的 `Node.Scene.Entities`。停止模拟后释放，普通场景序列化、存档和联机同步不包含临时列。[WaveField](../Scripts/Gameplay/WaveField.cs) 展示了如何重建实例并更新材质色和位姿。测量见[实体测试](../testcase/Core/EntityCases.cs)。

## 文件与兼容性

[ObjectSerializer](Serialization/ObjectSerializer.cs) 的 `Save(path, store)` 先序列化，再在目标目录写临时文件并替换目标。`Load(path)` 返回独立集合，调用方验证业务规则后再替换旧集合。参考 [TriangleDocument](../Runtime/TriangleDocument.cs) 对 Shader 关键字的校验。

- UTF-8 JSON 顶层保存 `format`、`version`、`objects`。每个对象保存 `id`、`type`、`version`、`name`、`data`。引用仅保存 GUID。类型名只查注册表。构造函数和 setter 应避免外部副作用，在 `OnCreated` 中访问其他已恢复的对象。
- 加载时先建立所有身份，再填充字段并解析引用，最后按存档顺序调用 `OnCreated`。创建失败时清理已进入回调的对象，正常释放也按创建的逆序执行。生命周期回调期间禁止增删对象。
- 当前文档格式为第 1 版。对象类型单独标版本。可选字段缺失时保留构造默认值。若把 `Part` 升为第 2 版并将旧字段 `Mass` 改为 `Weight`，可注册 `serializer.AddMigration<Part>(1, data => { data["Weight"] = data["Mass"]?.DeepClone(); data.Remove("Mass"); })`。升级按版本逐步执行，缺少迁移、未来版本、重复键、未知字段和悬空引用都会报错。
- 默认限制为 16 MB、65,536 个对象、累计 1,048,576 个集合元素和 32 层 JSON。当前三角形文档只允许 1 个对象、64 KB 和 1,024 个集合元素。

## 测试

在仓库根目录运行 `dotnet run --project testcase/Core -c Release`。也可按[测试说明](../testcase/README.md#运行引擎基础模块测试)指定测试组。
