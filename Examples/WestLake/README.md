# 烟雨西湖 · 断桥与白堤

这是一张用 [Arnis 3.6.0](https://github.com/louis-e/arnis/releases/tag/v3.6.0) 生成的杭州西湖北岸地图，提供 Toy3D 单人沙盒和 Java 版创造模式存档。两个版本使用同一份地形，游玩进度各自保存。这里展示的是 Toy3D 在 Vulkan 上的实机画面。

![从湖面望向断桥，远处为保俶塔](WestLake.png)

## 在 PC 上游览

Windows x64 独立包解压后运行 `WestLake-PC/WestLake.exe`，保留同目录的地图、运行库和 `resources`。需要支持 Toy3D Vulkan 1.4 配置的驱动。直接游玩无需下载 Arnis、地图或其他游戏客户端。

从源码启动时先按[根目录说明](../../README.md)准备构建环境。在 Visual Studio 里选择 **WestLake** 为启动项目，或在仓库根目录运行下面的命令。

```powershell
dotnet run --project Examples/WestLake -c Release
```

开场在断桥东南侧上空。按 **B** 落到白堤，按住 **W** 可以沿石阶走过断桥。按 **M** 选择观景点，从该处靠近地标即可打卡。试试同时开启 **N** 和 **T**，再按 **H** 隐藏界面欣赏暮色里的断桥残雪。

| 操作 | 按键 |
| --- | --- |
| 移动、转向、加速 | WASD、移动鼠标、Shift |
| 切换飞行、上升或跳跃、下降 | Tab、空格、左 Ctrl |
| 到桥边步行、回到开场视角 | B、Home |
| 打开游览图、前往观景点 | M，点击标记或按 1–4 |
| 移除、放置、拾取当前材质 | 鼠标左键、右键、中键 |
| 选择材料、撤销本次游玩中的修改 | 1–9 或滚轮、Ctrl+Z |
| 望远、切换雪景、切换暮色 | 按住 C、N、T |
| 切换界面、全屏、立即保存 | H、F11、F5 |
| 帮助和暂停、继续、退出 | Esc、暂停时按 Enter 或 Q |

本机进度位于 `%LOCALAPPDATA%\Toy3D\WestLake\lake.json`。每 12 秒、暂停及退出时保存位置、打卡进度、天气、工具栏和最多 20,000 处方块变化。原始地图只读。读档失败会进入只读模式，避免覆盖旧文件。独立版专注于探索与建造，水面、倒影和飘雪由 [WestLake 着色器](../../resources/westLake.shader) 绘制。

## Java 版地图

把 `WestLake-Java-1.21.4.zip` 内的 `WestLake-Duanqiao` 文件夹解压到目标 Java 1.21.4 实例的 `saves` 中。确保目录为 `saves/WestLake-Duanqiao/level.dat`。如果同名目录已存在，给新文件夹改名，避免覆盖已有世界。进入单人游戏选择 **杭州西湖 · 断桥与白堤**。此包只含地图和来源说明。

| 地点 | Java 版坐标 X Y Z |
| --- | --- |
| 白堤靠断桥的出生点 | 394 −47 310 |
| 断桥桥面 | 416 −43 283 |
| 近水长亭 | 435 −47 214 |
| 保俶塔观景平台 | 57 11 12 |

## 从地图数据重新生成

范围为东经 120.14270–120.15010、北纬 30.25730–30.26345，约 711 × 684 米。包含断桥、西湖北岸与白堤东段。每格约 1 米，地势取自 Mapterhorn 提供的 GLO-30，植被参考 ESA WorldCover 2021。地图只适合游览，建筑、植被、地标比例和远山经过艺术化处理。

[生成工具](../../Tools/WestLake/Generate.ps1) 附带 [OpenStreetMap 数据快照](../../Tools/WestLake/WestLake.osm.gz)，合并了[区域数据](https://api.openstreetmap.org/api/0.6/map?bbox=120.14270,30.25730,120.15010,30.26345)和[西湖完整水域关系](https://www.openstreetmap.org/relation/2308774)，去掉编辑者、名称、联系方式和地址标签。地图数据 © OpenStreetMap contributors，适用 [ODbL 1.0](https://opendatacommons.org/licenses/odbl/1-0/)。其他数据来源和许可见 [CREDITS.txt](CREDITS.txt)。

下载官方 Windows 版 Arnis 3.6.0 后，在 PowerShell 7 下指定它的位置与一个全新的输出目录。脚本会核对程序的 SHA-256。首次运行时 Arnis 仍需联网读取地势和地表覆盖数据。

```powershell
./Tools/WestLake/Generate.ps1 -Arnis "$env:USERPROFILE\Downloads\arnis-windows.exe" -Output ./bin/WestLake-Generated
```

生成结果在新目录的 `Output` 中，包括可直接导入的 ZIP、解压后的 Java 世界和 `WestLake.vxl`。原始 Arnis 世界、生成日志和解压后的 OSM 文件保留在输出目录中，方便比对。脚本不会改动工程地图或游戏客户端的存档目录。上游地形数据更新后，生成结果可能变化。

[地标生成代码](../../Tools/WestLake/Landmarks.cs) 以[断桥](https://www.openstreetmap.org/way/28538289)和[白堤](https://www.openstreetmap.org/way/28538286)的位置为基准，补齐堤身、单孔石拱、桃柳、亭榭、船只与七层塔。[转换程序](../../Tools/WestLake/Anvil.cs) 处理 1,935 个区块，回读写好的 Java 存档，把底部 144 层归为 35 类方块并逐格核对。Toy3D 的 Y 坐标等于 Java 版 Y 加 64。两种渲染器的材质、光照和水面表现不同。

## 验证与打包

```powershell
dotnet run --project testcase/WestLake -c Release
dotnet run --project Examples/WestLake -c Debug -- --frames 60
dotnet publish Examples/WestLake -c Release -r win-x64 --self-contained true -p:Toy3DShipping=true -p:DebugType=None -p:DebugSymbols=false -o bin/WestLake-PC
```

[自动化用例](../../testcase/WestLake/Program.cs) 覆盖地标、纹理打包、移动、建造、存档和地图点击。用 `--frames N` 或 `--capture 新文件.rdc` 验证画面时，程序不会捕获鼠标或读写玩家存档。可同时指定 `--spot 0` 至 `--spot 3`、`--walk`、`--map`、`--snow`、`--evening` 或 `--no-ui`。
