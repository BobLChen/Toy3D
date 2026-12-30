# Signal Run

收集角落的四枚悬浮信号。红色机器人巡逻，视线内发现玩家后会跟随。单人可完成全部目标，也可以双人同屏，共享收集进度。

| 角色 | 移动 | 加速 | 跳跃 |
| --- | --- | --- | --- |
| 黄色 | WASD | 左 Shift | 空格 |
| 青色 | 方向键 | 右 Shift | 右 Ctrl |

独立 Player 也支持两个手柄，各用左摇杆、左肩键和 A。联网时青色机器人由客户端的第一套操作控制，主机的第二套本地输入停用。

![Signal Run 在 RTX 4080 上的游戏画面](SignalRun.png)

## 本地分屏

在独立 Player 按 **F8** 循环切换左右分屏、上下分屏和共享镜头。两人各有一台跟随相机，共用收集进度和暂停菜单。可直接运行 `dotnet run -c Release -- --project Examples/Relay --split` 或在发布目录运行 `.\Toy3D.exe --split stacked`。在 Editor 里给主相机添加 [Split Screen](../../PC.md#本地分屏)，进入 Game 视图即可预览。联机会话使用单屏。

![两人向相反方向移动时的 Vulkan 回读](Split.png)

## 启动

在仓库根目录首次运行以下两条命令。也可先用 Editor 打开工程完成资源导入，然后选择 Visual Studio 的 Signal Run 启动配置。

```powershell
dotnet run --project Tools/AssetBuilder -c Release -- Examples/Relay
dotnet run -c Release -- --project Examples/Relay
```

编辑时运行 `dotnet run --project Editor -c Release -- --project Examples/Relay`，按 Play 后在 Game 视图操作。选中 Pulse 可预览关键帧，选中 Scout 可试听拾取音效、发射粒子，选中 Patrol 可查看导航状态。Project settings 里可重绑定按键。Player 的目标进度由 Toy3D.UI 绘制。

## 速度驱动的动画

在 Hierarchy 展开 Scout，选中任一 Manipulator。Animation Player 中的 Ground Speed 读取父级角色的水平速度。两个阈值 0 和 6.8 m/s 分别对应静止和全速摆臂，左右摆动相位相反。用 Add clip 添加中间片段，输入新的阈值后自动排序，可撤销。播放时在 Inspector 拖动 Parameter 可覆盖驱动值，观察混合权重，点击 Use animation driver 恢复速度控制。

## 单机暂停菜单

按 Esc 暂停，选择存档槽后保存或读取进度。覆盖现有存档需要二次点击。切换中文后点「应用设置」保存语言、分辨率、全屏、帧率、主音量、音频输出设备和播放模式。默认立体声，可选 5.1、7.1 或[耳机空间音频](../../PC.md#耳机空间音频)。本关的拾取提示音关闭了 Spatial，保持居中。驱动无法打开所选格式时会降低声道数。可用 Tab、方向键和回车操作。重新开始会从工程的启动场景加载。

点 **操作设置**，选择玩家和设备，点动作右侧的按键后输入新键。被占用时，先检查界面提示的玩家与动作，再点「互换按键」。点「应用操作」才会保存并刷新 HUD。也可以用手柄 Start 暂停，方向键上下移动焦点，左右调整滑块，A 确认，B 返回。正在改键时用 Start 取消。

![本机键鼠操作设置](Controls.png)

当前场景允许从 `a17f870` 对应的旧发布包迁移。保留三个机器人的位置和朝向、四个信号的拾取状态，机械臂使用新动画。旧文件在读取时保持原样。可运行 `dotnet run --project testcase/Assets -c Release -- --upgrade-from <旧版游戏目录>` 用旧包资源在临时目录测试迁移。

![游戏内中文设置面板](Settings.png)

## 导出与联机

```powershell
dotnet run --project Tools/AssetBuilder -c Release -- --publish Examples/Relay .\bin\SignalRun
.\bin\SignalRun\Toy3D.exe --host 127.0.0.1:5060
```

在另一个终端运行 `.\bin\SignalRun\Toy3D.exe --join 127.0.0.1:5060`。也可用 `--server 127.0.0.1:5060` 启动无窗口的专用服务器，Ctrl+C 结束。服务器可加 `--ticks 600` 限定步数。可信局域网可指定主机实际内网地址。省略 `--invite` 会使用明文 TCP，只适用于本机和可信内网。

### 加密联机

使用当前源码导出的游戏。在第一个终端启动专服，也可将 `--server` 换为 `--host` 同时作为黄色机器人游玩。

```powershell
.\bin\SignalRun\Toy3D.exe --server 127.0.0.1:5060 --invite "$env:LOCALAPPDATA\round1.toyinvite"
```

看到 TLS invitation 后，在同一账号的第二个终端加入。

```powershell
.\bin\SignalRun\Toy3D.exe --join 127.0.0.1:5060 --invite "$env:LOCALAPPDATA\round1.toyinvite"
```

两台电脑联机时，双方都把回环地址改为主机的内网地址，用可信的私密渠道将新生成的文件送到客户端，指定本机收到的路径。文件包含本局公开证书和所有来宾共用的入场凭据。不要提交、公开或放入游戏目录。主机只创建新文件，下一局需换文件名。主机停止后请删除双方的副本。勿将端口直接开放到公网。

### 私有房间

若主机无法接受入站连接，使用独立中继。分三个终端在当前版本的游戏发布目录运行。第一步启动中继，按 Ctrl+C 停止，也可加 `--seconds 60` 限时运行。

```powershell
.\Toy3D.exe --relay 127.0.0.1:5070
```

第二步由玩家主机开房，也可用 `--server-room` 启动无窗口专服。

```powershell
.\Toy3D.exe --host-room 127.0.0.1:5070 --invite "$env:LOCALAPPDATA\room1.toyinvite"
```

第三步用本局新生成的邀请加入。

```powershell
.\Toy3D.exe --join-room "$env:LOCALAPPDATA\room1.toyinvite"
```

跨电脑时，将前两步的地址换成双方都能访问的中继内网 IP 和端口。来宾从房间邀请读取中继地址，只接受可信主机发来的文件。房间邀请与直连邀请不可混用，保管和删除要求相同。仅在可信网络运行中继。私有房间无需个人账号。

### 账号和公开匹配

自托管的双人大厅。拿到大厅文件的玩家可以自行注册和排队，无需每局互发房间邀请。先在发布目录的终端启动大厅，Ctrl+C 停止。每次启动用新的大厅文件，保持账号目录不变即可保留注册信息。

```powershell
.\Toy3D.exe --lobby 127.0.0.1:5071 "$env:LOCALAPPDATA\evening.toylobby" "$env:LOCALAPPDATA\SignalRun-accounts"
```

在另一个终端创建本机身份，再排队。以后只需执行第二条。

```powershell
.\Toy3D.exe --create-account Amber "$env:LOCALAPPDATA\Amber.toyaccount"
.\Toy3D.exe --queue "$env:LOCALAPPDATA\evening.toylobby" --account "$env:LOCALAPPDATA\Amber.toyaccount" --playlist Evening
```

在第三个终端将上述两条命令中的 Amber 都换成 Robin，保持大厅和队列相同。先到的人控制黄色机器人并运行模拟，后到的人控制青色机器人。双方使用各自的 WASD、左 Shift 和空格。等待限时 60 秒，可按 Ctrl+C 取消。一方离开时对局结束。

![玩家名与本机席位](Match.png)

- 跨电脑时，用大厅主机的内网 IP 启动，通过可信渠道分发该次启动生成的 `.toylobby`。这个文件仅包含地址、版本和公开证书。大厅最多运行 24 小时，两个玩家都只需向大厅建立出站连接。大厅可以读取对局数据，主持玩家控制模拟，只在可信网络部署。
- `.toyaccount` 含私钥，绑定当前 Windows 用户。不要分享、提交或放入发布目录。名称允许 3 到 24 位英文字母、数字和下划线。首次登录注册，名称忽略大小写，同名只能登录一次。证书有效期三年。密钥遗失或到期需要管理员核实身份，停服并将对应的 `Player-名字.toyprofile` 移出账号目录后才可重新注册。重新开放的名字由下一次成功登录者取得。
- `--playlist` 可省略，默认 `default`。队列名区分大小写。场景协议、联网对象和预制体版本须匹配。不同玩法或不兼容的游戏脚本应使用不同队列。

### 短局回滚

在发布目录启动 30 秒专服。专服启动即计时，另一个终端沿用普通客户端加入。延迟的移动输入可改变之前的拾取和碰撞结果。回合结束会输出校正次数、重算步数和重新对齐次数。

```powershell
.\Toy3D.exe --server 127.0.0.1:5072 --invite "$env:LOCALAPPDATA\short1.toyinvite" --rollback --ticks 1800
.\Toy3D.exe --join 127.0.0.1:5072 --invite "$env:LOCALAPPDATA\short1.toyinvite"
```

同样适用于 `--server-room`。只在短局、资源常驻且脚本可重放时启用。参见[回滚窗口和脚本要求](../../PC.md#短局专服世界回滚)。

场景、材质、动画和合成提示音均随本例提供。参见[组件说明、测试与边界](../../PC.md)。
