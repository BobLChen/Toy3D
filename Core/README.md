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

## 文件与兼容性

[ObjectSerializer](Serialization/ObjectSerializer.cs) 的 `Save(path, store)` 先序列化，再在目标目录写临时文件并替换目标。`Load(path)` 返回独立集合，调用方验证业务规则后再替换旧集合。参考 [TriangleDocument](../Runtime/TriangleDocument.cs) 对 Shader 关键字的校验。

- UTF-8 JSON 顶层保存 `format`、`version`、`objects`。每个对象保存 `id`、`type`、`version`、`name`、`data`。引用仅保存 GUID。类型名只查注册表。构造函数和 setter 应避免外部副作用，在 `OnCreated` 中访问其他已恢复的对象。
- 加载时先建立所有身份，再填充字段并解析引用，最后按存档顺序调用 `OnCreated`。创建失败时清理已进入回调的对象，正常释放也按创建的逆序执行。生命周期回调期间禁止增删对象。
- 当前文档格式为第 1 版。对象类型单独标版本。可选字段缺失时保留构造默认值。若把 `Part` 升为第 2 版并将旧字段 `Mass` 改为 `Weight`，可注册 `serializer.AddMigration<Part>(1, data => { data["Weight"] = data["Mass"]?.DeepClone(); data.Remove("Mass"); })`。升级按版本逐步执行，缺少迁移、未来版本、重复键、未知字段和悬空引用都会报错。
- 默认限制为 16 MB、65,536 个对象、累计 1,048,576 个集合元素和 32 层 JSON。当前三角形文档只允许 1 个对象、64 KB 和 1,024 个集合元素。

## 测试

在仓库根目录运行 `dotnet run --project testcase/Core -c Release`。也可按[测试说明](../testcase/README.md#运行引擎基础模块测试)指定测试组。
