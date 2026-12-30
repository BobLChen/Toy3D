# 三维场景工作流

从仓库根目录执行 `dotnet run --project Editor -c Release -- --demo`，或在 Visual Studio 选择 **Toy3D.Editor (3D)**。原三角形工作区的 **File → Open 3D sample** 也能打开示例。项目使用同一套 Avalonia 停靠面板、C# 工具、字体和 Vulkan 合成通道。

## 从空目录到独立运行

1. **File → New project…** 选择空目录。Editor 建立 `Project.toyproject`、`Assets`、`Imported` 和 `Library`，打开 `Scenes/Main.toy3d`。启动场景包含相机、平行光、立方体、球体和地面。也可用 **New 3D scene** 新建只有相机与光源的场景。
2. 在 Hierarchy 点 **+** 添加物体，选择物体后在 Inspector 设置变换和组件。Position 单位为米，Rotation 用度数显示，存档使用四元数。多选时带星号的属性表示各对象当前值不同。修改向量中的一个数保留其他各轴的值。
3. 选择网格，在 Material 部分指定颜色、曝光、纹理、UV 平铺和 Shader 组合。色彩分量按线性 RGBA 输入。同一场景内可共享材质，编辑共享材质会更新所有引用它的对象。使用 Mesh Renderer 的 Map override 和 Tint Override 单独覆盖一个实例。Map override 中 Inherit 继承材质，None 使用白色纹理。
4. 从 Project 双击模型或预制体将其实例化。双击材质或贴图应用到当前选择。也可以把资源条目拖入 Scene。材质预设在应用时创建独立的场景内材质。**File → Save selection as prefab…** 保存当前物体和子层级，实例化时分配新 ID，内部共享关系会保留。
5. **Ctrl+S** 保存到当前工程的 `Assets` 内。新场景需要在 Project 选中它，点击 **Set as startup**。点击场景空白处或 **File → Project settings** 可以设置启动场景、工程名、缓存预算、默认背景、主相机和分配器。分配器为当前会话的选项。
6. 在 Game 检查主相机画面，关闭 Editor。独立 Player 用 `dotnet run -c Release -- --project "工程目录"` 读取最后成功构建的启动场景。部署时保留 `Project.toyproject` 与 `Library`。直接传 `--scene` 读取源文件时还需要对应的场景文件。

## 性能分析

在 3D 工作区选择 **View → Profiler** 或底部 Console 旁的 Profiler 标签。播放时记录最近 240 个渲染帧，切走后停止采集。点击图线或 **Freeze** 锁定帧，左右箭头逐帧查看，**Resume** 恢复采集。**Clear** 清空历史。**Export** 将当前窗口的帧和各渲染阶段导出为 JSON。

![Signal Run 的实测帧和渲染阶段](Profiler.png)

紫线是当前线程在模拟、场景提取和渲染提交上的总耗时，包含等待可用渲染资源的时间，P95 取当前窗口的 CPU 样本。绿线是 Vulkan 图形队列计时，按提交编号匹配。未收回的时间戳或无时间戳支持时显示横线。表格按 GPU 耗时降序，无 GPU 数据时使用 CPU。CPU 和 GPU 可重叠执行。

alloc 和每个阶段的 KB 统计当前线程的新托管分配。悬停在汇总行可看资源缓存、图形缓冲及图像容量、三角形数、物理体和声源数。容量以 1024 换算，范围不含进程其他部分及驱动内部开销。冻结只影响采集，游戏仍可运行。

## 刚体与碰撞

在 Inspector 点 **Add component → Collider** 创建静态碰撞体。选 **Rigid Body** 可添加刚体，并在缺少碰撞体时自动补上。球体默认使用球形，平面使用上表面与网格对齐的薄盒。用 **Is Kinematic** 让脚本通过 Transform 控制运动，勾选 **Is Trigger** 可检测穿过而不阻挡。清空选择后在 **Scene settings → Gravity** 设置重力。播放、暂停和单步都在场景副本中执行，停止后恢复编辑状态。可直接打开 [PhysX 示例](../../Examples/Physics/README.md)。

## 操作

| 操作 | 鼠标或按键 |
| --- | --- |
| 选择、追加或取消选择、全选 | 单击、Ctrl 或 Shift 单击、Ctrl+A |
| 复制、删除、撤销、重做 | Ctrl+D、Delete、Ctrl+Z、Ctrl+Y |
| 改变层级 | 拖动 Hierarchy 行到新父级，拖到场景名称下恢复为根物体 |
| 旋转相机、平移、缩放 | 右键或 Alt+左键拖动、中键拖动、滚轮 |
| 聚焦、重置相机、网格 | F 或双击物体、Ctrl+0、Ctrl+G |
| 选择、移动、旋转、缩放工具 | Q、W、E、R，沿彩色轴拖动。点击 World 或 Local 切换坐标系 |
| 播放、暂停、单步 | F5、F6、F7。播放使用场景副本，停止还原编辑状态和选择 |

**Tools → Scene → Transform Nudge** 可以按给定步长平移所选对象或绕本地 Y 轴旋转，操作支持撤销。原三角形工作区沿用平面移动和旋转。

层级和世界变换要求能够无剪切地分解成平移、旋转和缩放。多选操作只处理最外层选中的节点，以免子节点移动两次。单次拖动合并成一次撤销，历史栈每侧最多 64 项或 64 MB。撤销覆盖场景操作，文件导入、移动、工程配置和保存不进入场景撤销栈。

## 资源

用 Project 面板的 **+** 导入 FBX、贴图、GLB、glTF 或 Shader。外部 FBX 和贴图导入后只保留索引和编译数据。双击 FBX 添加层级与实例，选择拆出的材质可应用到当前物体。Inspector 显示贴图格式、用途和 Mip 数。要更改外部导入的压缩结果，用修改后的源文件重新导入。子项的移动和移除由父导入统一管理。

外部 glTF 的关联文件需要在模型旁或其子目录中，也可以直接把含有相对路径的完整目录树放进工程的 Assets。Shader 包含文件需保留相对目录。选择资源可查看编译大小、GUID、依赖和引用方，也能修改相对路径及导入设置。移动依赖相对路径的 glTF 或 Shader 文件时，应一起调整源码中的链接。删除入口会把允许移除的源文件、对应的 meta 和导入索引 一同放在工程的 Trash 目录。

资源监视器在后台合并变动。构建失败保留上一次发布的目录。修改已打开场景的源文件后手动重新打开，避免覆盖未保存的编辑。自定义网格 Shader 需要满足 [网格接口](../../Runtime/Rendering/README.md)。模型导入范围见 [资源说明](../../Assets/README.md)。
