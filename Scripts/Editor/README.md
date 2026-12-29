# 用 C# 写 Editor 工具

保持 Toy3D Editor 运行。在 **Tools → New C# Window…** 输入名称并点击 **Create**，Editor 会在 `Scripts/Editor` 生成一个 `.cs` 文件，编译后自动打开工具页。用 **Tools → Open Scripts Folder** 定位源码，或在 Visual Studio 的 **Toy3D.EditorTools** 项目中编辑。保存后，当前停靠位置的 UI 和按钮逻辑一起更新。

也可以直接在本目录或子目录新建 `TurnWindow.cs`，只写下面的 C#。

```csharp
using Toy3D.Editor;

[MenuItem("Scene/Turn")]
public sealed class TurnWindow : EditorWindow
{
    public override void CreateGUI()
    {
        Row(() =>
        {
            Button("Rotate +15°", () => Scene.Rotation = (Scene.Rotation + 15) % 360, primary: true);
            Button("Reset", Scene.ResetTransform);
        });
    }
}
```

把两处 `15` 改成 `30`，保存后点击新按钮，观察 Scene 和 Inspector 的角度变化。重启 Editor 后从 **Tools → Scene → Turn** 打开已有工具。工程自带的 [Transform Nudge](TransformNudge.cs) 还演示了怎样读取输入框、移动三角形。

## 窗口与控件

写法参考 [Unity EditorWindow](https://docs.unity3d.com/cn/current/ScriptReference/EditorWindow.html) 和 [CreateGUI](https://docs.unity3d.com/cn/2023.2/Manual/UIE-HowTo-CreateEditorWindow.html)。Toy3D 把 `[MenuItem]` 放在窗口类上，自动处理注册、创建和停靠。窗口应有公共无参构造函数。菜单路径相对 **Tools**，用 `/` 分级，最后一段是窗口标题。每个路径只能对应一个窗口或子菜单。

| [EditorWindow](../../Editor/Tools/EditorWindow.cs) 成员 | 用法 |
| --- | --- |
| `CreateGUI()` | 在 UI 线程创建界面。控件默认纵向排列，`Row(() => { ... })` 内横向排列 |
| `Label`、`Button` | 添加文本和按钮。按钮的第二个参数是点击回调，`primary: true` 使用主色 |
| `NumberField`、`TextField`、`Toggle` | 返回对应 Avalonia 控件。可读其属性，或传入 `changed:` 回调 |
| `Add(control)`、`Root` | 添加任意 Avalonia 控件，或直接操作根面板，无需 AXAML |
| `Scene`、`Log(message)` | 读写[工作区](../../Editor/ViewModels/Workspace.cs)的场景状态，在 Console 输出信息 |
| `OnDisable()` | 窗口关闭、被替换或构建失败后调用。在这里取消外部订阅、定时器等 |

## 保存后发生什么

- Debug、Release 和 F5 都由 Editor 自己监听本目录，递归收集 `.cs`，跳过 `bin`、`obj`、隐藏项及文件系统链接。[工具项目](Toy3D.EditorTools.csproj) 用于 IDE 补全和解决方案构建检查。Player 不加载这些工具。
- 启动时注册菜单，保留原工作区焦点。运行中新增窗口或编辑带有菜单特性的文件，会自动显示对应窗口。编辑共享辅助类也会重建已打开的工具。删除窗口类后，对应菜单和面板一起移除。
- Editor 合并 120 ms 内的文件通知，在后台把所有工具编译成一个程序集。编译或构建新界面失败时保留上一版，点击状态栏 **C# error · Show console** 查看错误，修正并保存即可重试。任一文件的编译错误都会阻止这次整组更新。
- 每次重建都会创建新实例。保持完整类名和字段标签不变，可以保留用户改过的数字、文本和开关值。一个窗口内请使用不同的字段标签。关闭窗口、重置布局或退出 Editor 会清除这些临时值。
- 工具以 Editor 的进程权限执行，只加载可信的项目代码。把场景操作放进按钮等回调，避免在 `CreateGUI()` 中修改场景或执行耗时工作。宿主代码的更新范围见 [C# 热重载](../../HotReload/README.md)。
