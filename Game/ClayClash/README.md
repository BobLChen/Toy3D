# 软团擂台 · Clay Clash

红团和蓝团在一座浮在水上的圆形擂台上角斗。你可以和朋友同机对战，也可以单人挑战 NPC。先赢两局就拿下比赛。

![首页上的红团和蓝团](Menu.png)

## 快速开局

在 Windows x64 上解压完整发布包，双击 `ClayClash.exe`。自包含版带有 .NET 运行时，需要支持 Vulkan 1.4 的显卡和驱动。

- **1** 单人挑战。你控制红团。开局前用 **Tab** 切换轻松、标准、高手三档难度。
- **2** 同机双人。两人可以共用键盘，或搭配手柄。
- **空格** 观看两名 NPC 对战。红团用标准难度，蓝团用当前难度。
- **F1** 查看玩法，**Esc** 暂停。暂停时按 **Enter** 继续、**R** 重新比赛、**Q** 回首页。**F11** 切换全屏，**B** 开关音乐，**M** 静音。

| 玩家 | 移动 | 弹拳 | 抓摔 | 格挡 | 闪避 |
| --- | --- | --- | --- | --- | --- |
| 1P 红团 | W A S D | J | K | L | I |
| 2P 蓝团 | 方向键 | 1 | 2 | 3 | 5 |
| 手柄 | 左摇杆 | X | Y | B | A |

蓝团可以使用主键盘数字区或小键盘。同机双人只连接一只手柄时，手柄控制蓝团。两只手柄按设备顺序分配。手柄在首页用 A 选单人、X 选双人、Y 切难度，比赛中按 Start 暂停。

## 怎样把对手弹出去

![蓄力出拳、击飞、抓摔与落地回弹的实机片段](Duel.gif)

每局 60 秒，任一方掉下擂台或体力耗尽即输掉这局。最后 15 秒擂台逐渐缩小，时间到时体力高的一方获胜。平局双方都不计分，再开一局。

- **出拳**。轻点打快拳，按住约 0.64 秒蓄满力再松开。对手体力越少，同一拳就能把它打得越远。
- **格挡和反击**。对方出拳即将命中时按下格挡，能把对方弹开。黄条表示防御值，连续硬接重拳会破防。趁对方一直举着拳套，贴身抓摔能穿过格挡。
- **闪避**。白条回满就能沿移动方向突进，没有方向输入时朝对手突进。被逼到边上时，朝擂台中心闪避能救自己一命。

## 源码与测试

[开发环境说明](../../README.md#从源码启动)包含 .NET 11 SDK、Vulkan SDK 和原生依赖。可在 [Toy3D.slnx](../../Toy3D.slnx) 的 Game 下选择 [ClayClash](ClayClash.csproj) 为启动项目，或在仓库根目录执行以下命令。

```powershell
dotnet run --project Game/ClayClash -c Release
dotnet run --project testcase/ClayClash -c Release
dotnet run --project testcase/ClayClash -c Debug -- --gpu
dotnet publish Game/ClayClash -c Release -r win-x64 --self-contained true -p:Toy3DShipping=true -p:DebugType=None -p:DebugSymbols=false -o bin/ClayClash-PC
```

游戏命令后可加 `-- --solo`、`-- --duo` 或 `-- --demo` 直接进入相应模式。图形回归可用 `--demo --skip 1225 --frames 30`，按固定的 60 Hz 帧率推进，跳过前 1225 帧后绘制 30 帧并退出。此模式关闭设备输入和音频输出。安装 RenderDoc 后，可追加 `--capture 文件路径.rdc` 捕获最后一帧。

- [擂台](Arena.cs)以 120 Hz 处理命中、击退、抓摔和回合判定。[NPC](Brain.cs)使用与玩家相同的动作，难度影响反应间隔、格挡选择和走位。
- [软团](Fighter.cs)用不同的阻尼弹簧控制身体伸缩、倾斜和耳朵的惯性。[角色着色器](resources/clay.glsl)在压扁时增大宽度，叠加冲击波。[场景](StageView.cs)和[界面](Hud.cs)使用 Toy3D 的 Vulkan 渲染器和 UI。
- [音频](ArenaAudio.cs)通过 Toy3D 播放循环配乐和打击音效。游戏内的原创音乐和音效由 OpenAI 音频工具生成并转为 Toy3D 音频资源。
- [对战测试](../../testcase/ClayClash/Program.cs)覆盖双人输入、弹性、判定、三档 NPC 比赛和混音。[图形测试](../../testcase/ClayClash/Pictures.cs)从 GPU 读回菜单、对战与结算画面。在 `--gpu` 后追加 `--screens 已创建的空目录路径` 可将测试画面保存为 PNG。
