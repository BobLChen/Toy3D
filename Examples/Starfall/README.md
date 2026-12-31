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
| 局域网对战 | L 或点左下方「局域网对战」 |
| 切换背景音乐 | B 或点音符 |
| 全部声音开关 | M 或点扬声器 |
| 帮助、全屏 | F1、F11 |

开局随机放置 2、2、4、4、8。每颗星石每步最多合并一次，合成的数字计入得分。只有棋盘发生变化的滑动才落子。初始阶段下一颗为 2、4、8 的概率分别为 75%、20%、5%。

同一步合并两组可得一点星能，每多一组再得一点，上限三点。换位消耗全部星能，可交换数值不同的两格，包括空格。换位不产生新星石。棋盘卡住时仍可用满格星能自救。

## 双人局域网对战

1. 两台电脑使用同一版游戏，在同一个可信局域网内按 **L**。也可用 `Starfall.exe --lan-panel` 打开对战页。
2. 房主选择对方能访问的本机 IPv4 地址，点「创建房间」。有多张网卡时点「切换网卡」轮换地址。同一台电脑双开可以选 `127.0.0.1`。
3. 另一人点「加入房间」，输入房主显示的地址和六位房间码，按 Tab 切换输入框，回车连接。只输入数字和英文句点。
4. 房主看到「对手已就位」后按回车。双方倒计时 3 秒，同时从同一开局开始，**3 分钟内得分更高的一方获胜**。同分为平局。

宽窗口左侧实时显示对手棋盘。双方可用星能换位，不能撤销或重开。合出 2048 自动继续。无路可走时锁定该方得分，双方都锁分则提前结算。帮助和认输确认不会暂停比赛。按 Esc 或点「认输」并确认即可认输，异常断线不判胜负。返回单人模式时恢复原棋局，比赛分数不写入个人最高分。

[联机实现](Duel.cs) 在所选地址监听 TCP 47836。双方按相同种子重演滑动和换位，独立计算比分。房间码只用于配对，连接未加密。仅在可信网络使用。连接失败时确认地址、网卡、版本和专用网络防火墙设置。游戏不会修改防火墙或路由器。

![局域网对战实机画面，左侧为对方棋盘，右侧为本机棋盘](Duel.png)

## 无尽模式

合出 2048 后选择 **进入无尽**。下一个目标是 4096，之后每达成一次目标就再翻倍。游戏没有预设的最高星石等级。

- 最高星石达到 4096 时，通常掉落 4、8、16。达到 8192 时，通常掉落 8、16、32。后续按同样规律翻倍，三档概率保持不变。
- 已经预告的星石会照常落下。如果低于新档位的小星石无法全部配对，系统会优先补齐缺少的数字。棋盘上的旧星石保持原值。
- 六位以内显示完整数字，从 1,048,576 开始用精确的幂表示，例如 2²⁰ 和 2²¹。得分达到十亿后用科学记数法显示，实际得分仍按整数精确累加。

想直接试大数字，可以运行 `Starfall.exe --endless-demo`。试玩局左上角有两颗 2²⁰，向左滑一次就能合出 2²¹。试玩独立于个人存档，退出后不保存。

![无尽模式试玩实机图，向左滑动一步后合出 2²¹](Endless.png)

## 存档

进度、最高分、声音设置和撤销记录保存在 `%LOCALAPPDATA%\Toy3D\Starfall\game.json`。撤销会恢复下一颗星石和随机状态，保留最高分。如果存档损坏，游戏会提示并保留原文件，本次进度仅保存在内存中。

[存档实现](Game.Save.cs) 可读取第一版存档和撤销记录。下次保存时自动升级到第二版，旧程序无法读取升级后的文件。所有快照共享一份大整数表。为防止异常文件耗尽内存，读写均限制为 16 MB，超出后保留已有存档并提示。

## 实现和验证

[游戏规则](Game.cs)、[输入与动画状态](Session.cs) 和 [窗口](Program.cs) 使用 C# 实现。背景为本作生成的[天文台插画](Observatory.png)。[标题与计分](GameView.cs)、[棋盘和合并特效](GameView.Board.cs)、[按钮和弹窗](GameView.Controls.cs) 由 Toy3D.UI 生成绘制数据，交给 Toy3D.Runtime 的 Vulkan 渲染器显示。[闪电](GameView.Lightning.cs) 在合并落点沿边缘分叉，快速操作时前一轮闪电仍会自然消退。

[音频](Soundtrack.cs) 使用 Toy3D 的 AudioMixer、AudioSource 和音频流。[Starglow](Audio/Starglow.t3a) 是以天文台夜景为主题的原创器乐曲，按乐句交叉淡化后用 Opus 分页循环播放。[Arc](Audio/Arc.t3a) 是剪去起始空白的电弧音效，在碰撞时与[合成铃音](Chimes.cs) 叠加。失去焦点时音乐暂停。

```powershell
dotnet run --project testcase/Starfall -c Release -- --gpu --device
dotnet run --project testcase/Starfall -c Release -- --room-test
dotnet run --project Examples/Starfall -c Release -- --endless-demo
dotnet run --project Examples/Starfall -c Release -- --compact --moves ULRD --frames 90
dotnet publish Examples/Starfall/Starfall.csproj -c Release -r win-x64 --self-contained true -p:Toy3DShipping=true -p:DebugType=None -p:DebugSymbols=false -o bin/Starfall-PC
```

[规则和输入测试](../../testcase/Starfall/Program.cs) 覆盖合并顺序、星能救场、胜负、连续输入、损坏存档和声音数据。[无尽模式测试](../../testcase/Starfall/EndlessCases.cs) 检查跨越 2048、掉落档位、百万次幂合并、32 步撤销和旧存档升级。[音频测试](../../testcase/Starfall/SoundCases.cs) 检查循环接缝、音效时机、混音和静音，`--device` 可额外检查 Windows 静音输出。[对战测试](../../testcase/Starfall/DuelCases.cs) 用本机 TCP 端点和模拟时钟验证整场比赛。单独运行 `--room-test` 会用两个进程在回环地址的默认端口验证创建、输入房间码、开始、操作同步和认输。追加 `--gpu` 后，[渲染测试](../../testcase/Starfall/GpuCases.cs) 读回 128 个代表等级、闪电、对战和弹窗画面。

`--compact` 以窄窗口启动，`--help-panel` 直接显示帮助。可用 `--moves` 传入由 U、D、L、R 组成的方向序列。指定 `--frames` 会静音并在给定帧数后退出。安装 RenderDoc 后可用 `--capture` 指定新的 `.rdc` 文件路径。这三种回放或抓帧参数均使用固定开局，并跳过个人存档读写。
