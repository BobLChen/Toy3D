# C# 热重载与断点调试

## 默认覆盖当前程序的项目引用链

在仓库根目录执行 `dotnet run --project Editor -c Debug` 或 `dotnet run -c Debug`。应用启动后修改 C# 并保存。Editor 和 Player 可以同时运行，修改共享的 Runtime 会影响两边。

| 开发方式 | 适用场景 |
| --- | --- |
| Visual Studio 2026 默认配置，Debug + F5 | 一边修改一边断点调试。要在运行时每次保存就应用，在 IDE 的 Hot Reload 设置中启用一次 **Apply on file save** |
| 普通 Debug 启动 | [DevelopmentSession](DevelopmentSession.cs) 自动启动 SDK 的 `dotnet watch`，关闭窗口时一并退出。内层构建放在各自的 `obj/watch`，避免 Windows 文件锁 |
| `dotnet watch --project Editor` 或 `dotnet watch --project Toy3D.csproj` | 直接使用 SDK 监听。关闭窗口后 SDK 继续等待改动，按 Ctrl+C 退出 |
| Release | 宿主静态编译。Editor 仍会编译和监听自定义工具，Player 不携带运行时编译器 |

**自定义工具有独立的保存流程。** 无论使用哪种启动配置，[Scripts/Editor](../Scripts/Editor/README.md) 中的 C# 都由 Editor 自动编译，无需启用 IDE 的 Hot Reload 选项。新增窗口只需一个带有 `[MenuItem]` 的 `EditorWindow` 类。下面的项目引用规则适用于宿主代码。

[dotnet watch](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-watch) 以 MSBuild 的 `Compile` 项和递归的 `ProjectReference` 为依据。Visual Studio 使用解决方案中对应的项目。以后新增代码只需遵循正常的编译规则。

- 在 Editor、Runtime、Player、Memory、Profiling、VulkanMemory、HotReload 或已有脚本项目内新增子目录和 `.cs`，无需登记文件、类型或回调。Player 源码位于 `Player/**/*.cs`。修改共享代码会更新引用它的运行实例。
- 新库按正常依赖关系添加 `ProjectReference`，重新构建启动后自动纳入范围。独立的 Examples、testcase、Tools 项目不会加载进 Editor 或 Player。放在编译项以外的文件、`bin` 和 `obj` 也不属于业务源码。
- 冒烟测试和定帧采集参数 `--smoke-test`、`--profile-frames` 跳过自动启动器，按原命令结束。

## 如何确认生效

| 修改位置 | 可以尝试的改动 | 预期结果 |
| --- | --- | --- |
| [TransformNudge.cs](../Scripts/Editor/TransformNudge.cs) | 把 `"Rotate right"` 改成 `"Clockwise"` | **Transform Nudge** 自动显示，按钮文字更新 |
| [InspectorView.cs](../Editor/Views/InspectorView.cs) | 把 `Label("Mesh", "note")` 改为 `Label("Live mesh", "note")` | Inspector 标题下的文字更新，保留场景变换 |
| [MainWindow.cs](../Editor/MainWindow.cs) | 修改 `LayoutActions()` 里的 `"Main Scene"` | 顶部工具栏更新，停靠区保留 |
| [Workspace.cs](../Editor/ViewModels/Workspace.cs) | 修改 `ZoomLabel` 的返回文本 | Scene 右下角的缩放标签更新 |
| [QuickActions.cs](../Scripts/Inspector/QuickActions.cs) | 把 `"+15°"` 与 `rotate(15)` 一起改成 30 度 | Inspector 重新创建 **Quick Actions**，新按钮可直接点击 |
| [Motion.cs](../Scripts/Scene/Motion.cs) | 把最后的 `: 0` 改成 `: 50` | 停止预览时，Scene 和 Player 里的三角形偏转 50 度 |
| [TriangleRenderer.cs](../Runtime/TriangleRenderer.cs) | 修改 `RecordCommands` 中的旋转或缩放计算 | 两个窗口的绘制结果随之改变 |

SDK 或 Visual Studio 生成增量 IL、元数据和调试信息。[SceneScript](../Scripts/SceneScript.cs) 通过 [MetadataUpdateHandler](https://learn.microsoft.com/en-us/dotnet/api/system.reflection.metadata.metadataupdatehandlerattribute) 接收通知。Player 在帧边界应用刷新。Editor 回到 UI 线程刷新属性绑定、重建 Quick Actions、请求 Scene 出图并让窗口中的控件重新测量和绘制，不按程序集名称过滤。

内置界面由 C# 构建。[ViewRefresh](../Editor/Development/ViewRefresh.cs) 在收到 Debug 热更新后，按改动的类型调用相应 [WorkspaceView](../Editor/Views/WorkspaceView.cs) 的 `CreateGUI()`。更新 [EditorUI](../Editor/Views/EditorUI.cs) 中的公共方法会刷新工具栏、状态栏和已显示的内置面板。场景数据和停靠布局归工作区管理，重新构建的控件可能恢复默认的焦点或折叠状态。Release 下的内置界面随工程编译，独立工具仍可在保存时更新。

**源码覆盖与修改类型有区别。** 常规方法体修改在下次调用时执行，新类型需要有代码调用它。已经执行过的构造器、初始化和 GPU 资源创建不会自动重放。更改继承关系、部分签名、包含 `stackalloc` 的方法等可能需要重启。参考微软的[支持的 C# 编辑](https://learn.microsoft.com/en-us/visualstudio/debugger/supported-code-changes-csharp)。工程配置、NuGet、原生库和着色器不在 C# 增量更新保证范围内。

## 调试与兼容模式

1. 日常调试用 Visual Studio 打开 [Toy3D.slnx](../Toy3D.slnx)，将 `Toy3D.Editor` 或 `Toy3D` 设为启动项目，选择同名默认配置，按 F5。在 `Motion.Evaluate` 返回语句上按 F9。Editor 里播放预览或改变旋转值即可触发，Player 每帧都会调用。
2. 在断点暂停时编辑、保存并继续，下一次调用会使用更新后的代码。也可以在运行中使用[保存时应用更改](https://learn.microsoft.com/en-us/visualstudio/debugger/edit-and-continue)或点击火焰按钮。
3. `dotnet watch` 已经给进程应用原生补丁后，Visual Studio 可能[拒绝再附加调试器](https://github.com/dotnet/AspNetCore.Docs/issues/23864)。需要全项目断点调试时请从 F5 开始。

保留 **Toy3D.Editor (Scripts)** 和 **Toy3D (Scripts)** 启动配置，适合需要先重载脚本再附加到进程的场景。命令行示例为 `dotnet run --project Editor -c Debug --launch-profile "Toy3D.Editor (Scripts)"`。此配置下 Editor 监听 `Scripts/Inspector`、`Scripts/Scene` 和 `Scripts/Editor`，Player 只加载场景脚本。

这个模式用 [Roslyn](ModuleCompiler.cs) 复用未改动的语法树，合并 120 ms 内的保存事件，在后台重新发射受影响模块和 Portable PDB。[LiveModule](LiveModule.cs) 通过[可回收的 AssemblyLoadContext](https://learn.microsoft.com/en-us/dotnet/standard/assembly/unloadability) 替换入口。编译、入口绑定或首次构造 UI 失败时保留上一版。需要跨版本保留的数据放在宿主中，避免旧代码持有外部事件订阅或计时器。用 Visual Studio 附加到 `Toy3D.Editor.exe` 或 `Toy3D.exe` 后，如果旧断点不再命中，在新源码行用 F9 重新设置。

脚本与宿主拥有相同的进程权限。只在可信工程中运行 Editor 或启用 Player 的开发模式。

## 自动检查

```powershell
dotnet run --project testcase/HotReload -c Release
dotnet run --project Editor -c Debug -- --smoke-test
dotnet run --project Editor -c Debug -- --smoke-test --tools
```

第一条从两个启动项目递归读取实际编译项，逐项对照 SDK 的监听清单，再检查脚本模式的连续保存、错误恢复和旧版本回收。第二条在 Vulkan 窗口里操作 Inspector，并在重置布局后再次检查。第三条验证自定义窗口的新建、保存、错误恢复、停靠和删除。
