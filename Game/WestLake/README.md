# 烟雨西湖 · 断桥与白堤

这是一张用 [Arnis 3.6.0](https://github.com/louis-e/arnis/releases/tag/v3.6.0) 生成的杭州西湖北岸地图，提供 Toy3D 单人沙盒和 Java 版创造模式存档。两个版本使用同一份地形，游玩进度各自保存。这里展示的是 Toy3D 在 Vulkan 上的实机画面。

![暮色里的断桥、宫灯和游船，远处为保俶塔](WestLake-RT.png)

## 在 PC 上游览

Windows x64 独立包解压后运行 `WestLake-Scenic/WestLake.exe`，保留同目录的地图、运行库和 `resources`。需要支持 Toy3D Vulkan 1.4 配置的驱动。直接游玩无需下载 Arnis、地图或其他游戏客户端。

从源码启动时先按[根目录说明](../../README.md#从源码启动)准备构建环境。在 Visual Studio 中直接打开 [WestLake.csproj](WestLake.csproj)，或在仓库根目录运行下面的命令。

```powershell
dotnet run --project Game/WestLake -c Release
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
| 望远、切换落雪、切换烟雨、切换暮色 | 按住 C、N、R、T |
| 打开画质面板、循环查看渲染结果、切换经典版 | F2、F3、F4 |
| 切换界面、全屏、立即保存 | H、F11、F5 |
| 帮助和暂停、继续、退出 | Esc、暂停时按 Enter 或 Q |

本机进度位于 `%LOCALAPPDATA%\Toy3D\WestLake\lake.json`。每 12 秒、暂停及退出时保存位置、打卡进度、天气、工具栏和最多 20,000 处方块变化。原始地图只读。读档失败会进入只读模式，避免覆盖旧文件。两种画面模式共用这份存档。旧版的暮色、残雪和方块改动可以继续读取。

## 画质与渲染

开场按 **T** 切换暮色，接着按 **F2** 或从暂停界面进入画质设置。面板使用 Toy3D 的 [C# 游戏 UI](Hud.Settings.cs)，经 Vulkan 直接合成到游戏画面。打开时相机和游戏时钟暂停，点击每一行立即应用。按住 **空格** 隐藏面板预览，松开继续调整。点击“完成”或按 **Esc** 返回。

![画质设置的天空与雾页面，左栏可切换五组特效](WestLake-Settings.png)

用鼠标、滚轮、方向键或 Tab 切换分类。按 **1、2、3** 选择预设，也可以单独调整 [30 项开关](LakeRenderer.Quality.cs)。重选预设即可取消自定义。顶部可以切换午后、落日、月夜、晨曦和晴天、烟雨、落雪。建议分别试试月夜的桥灯、晨雾里的保俶塔和雨后的石阶。

| 预设 | 渲染设置 |
| --- | --- |
| 流畅 | 保留大气散射、贴水低雾、宫灯、环境光照、泛光和时域抗锯齿，关闭体积云、体积雾、间接光和屏幕空间反射等 |
| 均衡 | 加入 16 步体积云、12 步体积雾、级联阴影、屏幕空间间接光与反射、FFT 细浪等 |
| 精致（默认） | 28 步体积云、20 步体积雾，启用光追、镜头光晕。自动曝光和运动模糊默认关闭，可单独开启 |

正常游玩关闭面板或退出时，程序将画质偏好单独写入同目录的 `graphics.json`。读取失败时会保留原文件并临时使用精致预设。时辰、天气随游玩进度保存。关闭天气效果时，F2 面板顶部可以重新启用。

按 **F3** 循环查看 G-Buffer、几何法线、粗糙度、光追贡献、环境光遮蔽、间接光照、反射、SSR 命中区域、层次深度、GPU 绘制统计和运动矢量。在画质面板点击“恢复画面”可从诊断视图直接回到最终画面。游览时按 **F4** 可切换到[经典版画面](WestLake.png)，再次按 F4 返回。经典版使用[体素着色器](resources/westLake.shader)。

| 功能 | 在西湖里观察什么 |
| --- | --- |
| 多光源与硬件光追 | 桥灯和船灯使用点光源，断桥、亭榭和塔使用聚光灯。可见范围内最多选取 64 盏局部灯，其中最多 16 盏投影。支持 Vulkan Ray Query 时计算阴影、环境光遮蔽和一跳漫反射间接光。关闭或不支持硬件光追时使用 PCSS、GTAO 和屏幕空间效果。 |
| 延迟渲染与 PBR | G-Buffer 四个象限分别显示基础色、法线、粗糙度与金属度、运动与深度。观察塔尖金属、瓦片、石材和木材的不同反光。 |
| 天空、远山和雾 | 瑞利散射与米氏散射决定天空颜色，体积云投下随风变化的云影。高度雾集中在水面附近，体积雾沿视线采样光照和阴影，宫灯在雾中形成光晕。[三层远山](LakeHills.cs)属于地图外的艺术化背景，不参与碰撞和方块操作。 |
| 材质与天气 | 干石采用较高粗糙度，雨天石面变暗并反射附近的景物，雨滴在湖面形成涟漪，雪天上表面积雪。天气改变时复用已有网格。 |
| SSR 与水面 | 湖面叠加 FFT 和 Gerstner 波，结合反射、折射及水深吸收。SSR 命中视图用蓝色标示湖面上采到屏幕内物体的区域。移出屏幕的物体无法继续用 SSR 反射，水面会回退至天空采样。 |
| 光追降噪与 TAA | 对间接光和遮蔽信号使用两遍保边滤波，避免跨越台阶和墙角混色。反射命中时只替换原有的环境镜面光。平移时观察桥栏、树冠和塔檐。切换机位、修改方块或切换天气后重置历史帧。 |
| 镜头色彩 | 泛光（Bloom）柔化灯火和水面高光，镜头光晕在太阳可见时出现。可以独立切换色彩分级、自动曝光、暗角和运动模糊。 |
| GPU Driven、Hi-Z、PVS | 面板显示间接绘制的输入实例数、PVS 排除的实例数和 GPU 深度遮挡剔除数。关闭 GPU Driven 后，主相机使用 CPU 绘制队列，Hi-Z 遮挡剔除随之停用。 |

[分区网格](LakeMesh.cs)按 96 × 96 列分区，跨区检查相邻方块，合并同向同材质的外露面。[材质表](LakeMaterials.cs)提供可重复贴图、粗糙度、金属度和自发光。每个不透明分区在每级阴影图中只提交一次。[场景渲染](LakeRenderer.cs)按编辑位置更新受影响的分区。网格拓扑改变时，光追加速结构需要重建，连续建造时可能出现帧时间波动。

[潜在可见集](LakeVisibility.cs)按 8 × 4 × 8 的相机单元首次访问时生成，缓存最近计算的最多 128 份结果。只有连续实心地形能完全隔断相机单元与目标包围盒时才排除目标。编辑方块会更新对应列并清空缓存。主相机的剔除结果不影响阴影或光追场景。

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

游戏自带 [WestLake.vxl](WestLake.vxl)，只有重新生成地图时才需要构建[地图工具](Tools/Toy3D.WestLake.Bake.csproj)。

[生成脚本](Tools/Generate.ps1) 附带 [OpenStreetMap 数据快照](Tools/WestLake.osm.gz)，合并了[区域数据](https://api.openstreetmap.org/api/0.6/map?bbox=120.14270,30.25730,120.15010,30.26345)和[西湖完整水域关系](https://www.openstreetmap.org/relation/2308774)，去掉编辑者、名称、联系方式和地址标签。地图数据 © OpenStreetMap contributors，适用 [ODbL 1.0](https://opendatacommons.org/licenses/odbl/1-0/)。其他数据来源和许可见 [CREDITS.txt](CREDITS.txt)。

下载官方 Windows 版 Arnis 3.6.0 后，在 PowerShell 7 下指定它的位置与一个全新的输出目录。脚本会核对程序的 SHA-256。首次运行时 Arnis 仍需联网读取地势和地表覆盖数据。

```powershell
./Game/WestLake/Tools/Generate.ps1 -Arnis "$env:USERPROFILE\Downloads\arnis-windows.exe" -Output ./bin/WestLake-Generated
```

生成结果在新目录的 `Output` 中，包括可直接导入的 ZIP、解压后的 Java 世界和 `WestLake.vxl`。原始 Arnis 世界、生成日志和解压后的 OSM 文件保留在输出目录中，方便比对。脚本不会改动工程地图或游戏客户端的存档目录。上游地形数据更新后，生成结果可能变化。

[地标生成代码](Tools/Landmarks.cs) 以[断桥](https://www.openstreetmap.org/way/28538289)和[白堤](https://www.openstreetmap.org/way/28538286)的位置为基准，补齐堤身、单孔石拱、桃柳、亭榭、船只与七层塔。[转换程序](Tools/Anvil.cs) 处理 1,935 个区块，回读写好的 Java 存档，把底部 144 层归为 35 类方块并逐格核对。Toy3D 的 Y 坐标等于 Java 版 Y 加 64。两种渲染器的材质、光照和水面表现不同。

## 验证与打包

```powershell
dotnet run --project testcase/WestLake -c Release
dotnet run --project testcase/WestLake -c Debug -- --gpu
dotnet run --project testcase/WestLake -c Release -- --quality
dotnet run --project testcase/WestLake -c Release -- --quality --4k
dotnet run --project Game/WestLake -c Release -- --frames 60 --evening --panel
dotnet publish Game/WestLake -c Release -r win-x64 --self-contained true -p:Toy3DShipping=true -p:DebugType=None -p:DebugSymbols=false -o bin/WestLake-Scenic
```

[自动化用例](../../testcase/WestLake/Program.cs) 覆盖地标、纹理打包、移动、建造、存档和地图点击。[渲染用例](../../testcase/WestLake/RenderingCases.cs)覆盖分区边界、材质、PVS 更新和画质面板。加上 `--gpu` 会实际渲染并读回像素，检查光照、材质、反射、时域历史、编辑和经典版切换，并对比五个机位在不同剔除设置下的法线。

[画质回归](../../testcase/WestLake/QualityCases.cs)用固定机位检查石栏黑斑、花岗石色差、静止与转动时的帧间波动和转动后的残影。默认分辨率为 1536 × 822，另渲染四种时辰、湿桥、雨亭和雪景。`--4k` 专测 3832 × 2050 的桥面。需要保留实机图时，在 `--quality` 后加一个新的输出目录，已有同名 PNG 不会被覆盖。

用 `--frames N` 或 `--capture 新文件.rdc` 验证画面时，程序不会捕获鼠标，也不会读写玩家存档和画质文件。可同时指定 `--spot 0` 至 `--spot 3`、`--walk`、`--map`、`--snow`、`--rain`、`--morning`、`--evening`、`--night` 或 `--no-ui`。

| 命令行选项 | 作用 |
| --- | --- |
| `--panel` | 打开画质面板，与 `--map` 互斥 |
| `--page 0` 至 `--page 4` | 打开指定的画质分类 |
| `--preset 0` 至 `--preset 2` | 临时选择流畅、均衡或精致 |
| `--view 名称` | 可选 `beauty`、`deferred`、`normal`、`roughness`、`rt`、`ao`、`gi`、`ssr`、`hits`、`hiz`、`gpu`、`motion` |
| `--no-选项名` | 关闭对应开关，可以组合。例如 `--no-fog --no-mist --no-bloom`，完整选项名见[设置表](LakeRenderer.Quality.cs)。指定预设或画质开关的会话不会改写画质偏好 |
| `--classic` | 只加载经典版，跳过分区网格和光追场景的初始化，不提供 F2–F4 切换 |
