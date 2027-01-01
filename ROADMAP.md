# Toy3D 引擎开发与验收

第一里程碑是用 Editor 在同一场景中建立多个三维物体，分别设置变换、材质和纹理，保存并关闭，再用独立 Player 读回同一场景渲染。保留独立的 `Examples/Triangle`。以下阶段按依赖排列，测试与实现一起交付。

| 阶段 | 交付与验收 |
| --- | --- |
| 1. Core 与数学 | 模块依赖和生命周期、日志、时间、任务、内存、对象身份、3D 变换、相机投影、包围盒、射线与视锥 |
| 2. 反射与序列化 | 字段与属性描述、Inspector、对象图、稳定 ID、版本迁移、非法输入和失败恢复 |
| 3. 资源管理 | 工程路径、GUID、导入配置、依赖、增量编译、压缩去重、监视和热更新、同步异步加载、引用与预算、Shader 接入 |
| 4. 场景和组件 | GameObject、父子变换、组件增删、脚本生命周期、对象创建复制删除、场景存读、编辑与运行隔离、预制体复用 |
| 5. 三维渲染 | 通用图形接口和 Vulkan 后端、索引网格、子网格、相机、深度、材质与实例参数、Shader 组合、资源延迟销毁 |
| 6. 模型和纹理 | glTF、图像导入、UV、采样器、Mip、上传、贴图绑定、多个物体共享资源 |
| 7. 编辑器 | 新建打开工程与配置、资源目录和依赖、层级拖放、选择与多选、反射检查器、撤销重做、相机与拾取、Gizmo 和坐标切换、游戏视图、材质编辑、播放与还原 |
| 8. 渲染优化 | 队列排序、剔除批处理、管线缓存与异步预热、Render Graph、资源状态与复用、多帧并行、GPU 时间戳和内存分析 |
| 9. 刚体物理 | [NVIDIA PhysX](Examples/Physics/README.md)、固定步长、碰撞体、动力学与运动学、触发器、射线查询、编辑和播放隔离 |

渲染、地形、粒子和光线追踪的后续工作见[渲染功能实施与验收](Runtime/Rendering/PLAN.md)。[PC 3D 引擎功能对照](PC.md)记录了骨骼动画、音频、物理、输入、导航、联网和发布能力。大规模 ECS 属于后续计划。每个阶段的可复现检查统一收录在 [testcase](testcase/README.md)。

## 验收入口

- 阶段 1 至 2 使用 [Core](testcase/Core) 的几何、调度、反射与对象图测试。
- 阶段 3 与 6 使用 [Assets](testcase/Assets)，包含 glTF 和 GLB、图片与 Mip、工程依赖、缓存和热更新。
- 阶段 4 使用 [Scene](testcase/Scene)，包含脚本、分层、预制体和可撤销编辑。
- 阶段 5 与 8 使用 [Rendering](testcase/Rendering)，包含批处理、剔除、深度、glTF 子网格和 GPU 读回。显存与着色器分别由 [BufferMemory](testcase/BufferMemory) 和 [Shaders](testcase/Shaders) 回归。
- 阶段 7 和第一里程碑使用 [Editor 实际窗口测试](testcase/Editor/SceneSmokeTest.cs) 与独立 Player。重现步骤见 [测试说明](testcase/README.md) 与 [操作指南](Editor/Studio/README.md)。
- 阶段 9 使用 [Physics](testcase/Physics)、[Vulkan 撞击场景读回](testcase/Rendering/SceneRenderingCases.cs) 和 [Editor 播放测试](testcase/Editor/SceneSmokeTest.cs)。

## 空间约定

世界坐标右手系，Y 向上，静止相机朝 −Z，1 单位对应 1 米。CPU 使用 `System.Numerics`，行向量右乘，局部矩阵按缩放、旋转、平移组合，世界矩阵为局部矩阵乘父世界矩阵。上传矩阵的连续行作为 GLSL 列，着色器使用矩阵左乘列向量。角度 API 默认使用弧度，带 Degrees 后缀的接口和编辑器使用度数。

场景线程通过 `Transform` 属性或 `SceneWorld.Reparent` 修改层级。`GameObject.World` 在首次读取时计算并缓存，修改后按需检查祖先，只有自身或祖先变化时才重算矩阵。批量写入可以先完成所有修改再读世界矩阵。运行 `dotnet run --project testcase/Scene -c Release -- --transforms` 可对照逐级相乘结果，并分别测量静止、根节点移动和单叶节点编辑时的性能与分配量。

Vulkan 深度为 0 到 1，正高度视口。投影矩阵只翻转一次 Y，使画面上方对应世界的正 Y。屏幕归一化坐标和纹理 UV 都以左上角为原点。
