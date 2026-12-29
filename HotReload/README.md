# C# 热重载与调试

## 保存后立即预览

在仓库根目录运行 `dotnet run --project Editor -c Debug`。独立 Player 用 `dotnet run -c Debug`。也可以在 Visual Studio 2026 打开 [Toy3D.slnx](../Toy3D.slnx)，选择 Debug 和默认启动配置，按 F5 或 Ctrl+F5。

| 修改位置 | 可以尝试的改动 | 保存后的结果 |
| --- | --- | --- |
| [Scripts/Inspector/QuickActions.cs](../Scripts/Inspector/QuickActions.cs) 的 `Build` | 把 `"+15°"` 和 `rotate(15)` 一起改成 30 度 | Editor 在原位置重新创建 **Inspector → Quick Actions**，新按钮可直接点击 |
| [Scripts/Scene/Motion.cs](../Scripts/Scene/Motion.cs) 的 `Evaluate` | 将条件表达式最后的 `: 0` 改成 `: 50` | 停止预览时，Scene 与 Player 中的三角形都偏转 50 度。Inspector 中原先设置的角度不变 |
| 同一个方法里的 `seconds * 45` | 把 45 改成 90 | Editor 正在播放时转速立即改变，暂停与单步继续可用 |

可以在对应模块内增删、重命名 C# 文件，保留入口的完整类型名、静态方法名和签名。UI 用普通 Avalonia 控件编写。宿主通过回调提供旋转和重置操作，控件也可绑定当前 Workspace。场景入口接收当前变换、秒数和预览状态，独立 Player 的 `preview` 为 `false`，`seconds` 为窗口运行时间。

## Visual Studio 断点

1. 采用默认 Debug 配置时，可以在启动后用 **调试 → 附加到进程** 选择 `Toy3D.Editor.exe` 或 `Toy3D.exe`，选择托管 .NET 代码。可以先保存并完成重载，再附加。
2. 在 `Motion.Evaluate` 的返回语句按 F9，播放预览或改变旋转值。在 `QuickActions.Build` 的点击回调内设置断点时，点击对应按钮。只看源码不会执行回调。
3. 每个新版本都有匹配当前绝对源码路径和校验和的 Portable PDB。Visual Studio 有时会把旧断点留在上一版模块。保存后若断点不再命中，等 Console 确认更新成功，再用 F9 取消并重新设置该行断点。无需重新附加，也不需要关闭源码匹配检查。

## 修改宿主和使用原生 Hot Reload

需要修改 Editor、Player 或 Runtime 的 C# 方法体时，选择以下一种入口。

- 在 Visual Studio 中选择 **Toy3D.Editor (VS Hot Reload)** 或 **Toy3D (VS Hot Reload)**，使用 Debug 按 F5。在 Hot Reload 设置中启用 **Apply on file save**。这个选项由 IDE 保存，也可手动点击火焰图标应用改动。
- 终端运行 `dotnet watch --project Editor` 或 `dotnet watch --project Toy3D.csproj`。

原生模式由 SDK 或 Visual Studio 生成增量 IL、元数据和调试信息。[SceneScript](../Scripts/SceneScript.cs) 注册 CoreCLR 的 `MetadataUpdateHandler`，在下一帧或 UI 线程刷新。Editor 收到 Inspector 或 Editor 代码变更时会重新构建 Quick Actions。已经执行完的初始化逻辑不会自动重放。原生模式受[支持的代码变更](https://learn.microsoft.com/en-us/visualstudio/debugger/supported-code-changes-csharp)限制，[dotnet watch](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-watch) 遇到不支持的变更可能要求重启。此模式停用内置文件监听，避免同一次保存应用两遍。

## 默认 Debug 模式的范围

- [LiveModule](LiveModule.cs) 分别监听两个脚本目录，合并 120 ms 内的连续写入。启动时先加载一版。之后 [ModuleCompiler](ModuleCompiler.cs) 对比文件内容，复用未改动的 Roslyn 语法树与引用，只重新发射有变化的小程序集及符号。编译在后台进行，无需每次调用 MSBuild。Console 中的耗时包含模块编译，不包含等待保存稳定和绘制。
- 每次成功加载时，在 UI 线程或 Player 帧边界替换入口，保留宿主的工作区、播放时间和 Vulkan 资源。编译、入口绑定或首次构造 UI 失败时，保留上一版并报告错误，修复后保存即可。若运行中的场景函数抛异常或返回非有限数值，该版函数会停用，改用原始变换。
- 模块内的静态字段和新建控件的本地状态会随版本更换。需要跨版本保留的数据应由宿主持有。避免让旧版本的事件订阅、线程或计时器存活，否则[可回收的 AssemblyLoadContext](https://learn.microsoft.com/en-us/dotnet/standard/assembly/unloadability) 会被引用而无法回收。
- 只在可信工程上使用。脚本拥有进程权限。更改 NuGet 依赖、工程配置、AXAML、源生成器或原生库后需重新构建。Release 直接使用编译好的脚本，Editor 和 Player 不携带 Roslyn 或启动源码监听。

## 验证

```powershell
dotnet run --project testcase/HotReload -c Release
dotnet run --project Editor -c Debug -- --smoke-test
```

第一条使用临时 C# 文件验证保存、错误恢复、旧版本回收和关闭。第二条需要 Vulkan 设备，会操作真实 Inspector 按钮，并在重置停靠布局后再次检查它们。

相关文档包括 [Visual Studio 保存时应用更改](https://learn.microsoft.com/en-us/visualstudio/debugger/edit-and-continue)、[附加调试和符号](https://learn.microsoft.com/en-us/visualstudio/debugger/attach-to-running-processes-with-the-visual-studio-debugger) 以及 [MetadataUpdateHandler](https://learn.microsoft.com/en-us/dotnet/api/system.reflection.metadata.metadataupdatehandlerattribute)。
