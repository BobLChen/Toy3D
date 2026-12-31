# 星屿 · Starfall

把星石合到 **2048**，点亮整座小岛。棋盘上方会预告下一颗星石。尽量让一次滑动完成多组合并，攒下星能，在棋盘快满时交换两格。

![星屿实机画面，94 步后最高星石为 128](Starfall.png)

## 启动与操作

Windows x64 需要 Vulkan 1.4 驱动和中文字体。解压发布包后打开 `Starfall.exe`。从源码启动需要 .NET 11 SDK 和 PATH 中的 `glslc`，在仓库根目录执行下列命令。

```powershell
dotnet run --project Examples/Starfall -c Release
```

| 操作 | 按键或鼠标 |
| --- | --- |
| 滑动星石 | 方向键、WASD 或在棋盘上按住左键拖动 |
| 星能换位 | 集满三点后按空格或点金色按钮，再依次点击两格。右键或 Esc 取消 |
| 撤销 | Z 或退格键，最多撤销 32 步 |
| 新一局 | R 打开确认框，回车确认，Esc 取消 |
| 帮助、声音、全屏 | F1、M、F11 |

开局随机放置 2、2、4、4、8。每颗星石每步最多合并一次，合成的数字计入得分。只有棋盘发生变化的滑动才落子。下一颗为 2、4、8 的概率分别为 75%、20%、5%。

同一步合并两组可得一点星能，每多一组再得一点，上限三点。换位消耗全部星能，可交换数值不同的两格，包括空格。换位不产生新星石。棋盘卡住时仍可用满格星能自救。达到 2048 后可以继续挑战。

进度、最高分、声音设置和撤销记录保存在 `%LOCALAPPDATA%\Toy3D\Starfall\game.json`。撤销会恢复下一颗星石和随机状态，保留最高分。如果存档损坏，游戏会提示并保留原文件，本次进度仅保存在内存中。

## 实现和验证

[规则与存档](Game.cs)、[输入与动画状态](Session.cs) 和 [窗口](Program.cs) 使用 C# 实现。背景为本作生成的[天文台插画](Observatory.png)。[标题与计分](GameView.cs)、[棋盘和合并特效](GameView.Board.cs)、[按钮和弹窗](GameView.Controls.cs) 由 Toy3D.UI 生成绘制数据，交给 Toy3D.Runtime 的 Vulkan 渲染器显示。[音效](Chimes.cs) 在内存中合成，使用 Windows 音频接口播放。

```powershell
dotnet run --project testcase/Starfall -c Release -- --gpu
dotnet run --project Examples/Starfall -c Release -- --compact --moves ULRD --frames 90
dotnet publish Examples/Starfall/Starfall.csproj -c Release -r win-x64 --self-contained true -p:Toy3DShipping=true -p:DebugType=None -p:DebugSymbols=false -o bin/Starfall-PC
```

[规则和输入测试](../../testcase/Starfall/Program.cs) 覆盖合并顺序、星能救场、胜负、连续输入、损坏存档和声音数据。追加 `--gpu` 后，[渲染测试](../../testcase/Starfall/GpuCases.cs) 读回 30 个数字等级、移动、合并和弹窗的画面。

`--compact` 以窄窗口启动，`--help-panel` 直接显示帮助。可用 `--moves` 传入由 U、D、L、R 组成的方向序列。指定 `--frames` 会静音并在给定帧数后退出。安装 RenderDoc 后可用 `--capture` 指定新的 `.rdc` 文件路径。这三种回放或抓帧参数均使用固定开局，并跳过个人存档读写。
