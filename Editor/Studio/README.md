# 三维场景工作流

从仓库根目录执行 `dotnet run --project Editor -c Release -- --demo`，或在 Visual Studio 选择 **Toy3D.Editor (3D)**。原三角形工作区的 **File → Open 3D sample** 也能打开示例。项目使用同一套 Avalonia 停靠面板、C# 工具、字体和 Vulkan 合成通道。

## 从空目录到独立运行

1. **File → New project…** 选择空目录。Editor 建立 `Project.toyproject`、`Assets`、`Imported` 和 `Library`，打开 `Scenes/Main.toy3d`。启动场景包含相机、平行光、立方体、球体和地面。也可用 **New 3D scene** 新建只有相机与光源的场景。
2. 在 Hierarchy 点 **+** 添加物体，选择物体后在 Inspector 设置变换和组件。Position 单位为米，Rotation 用度数显示，存档使用四元数。多选时带星号的属性表示各对象当前值不同。修改向量中的一个数保留其他各轴的值。
3. 选择网格，在 Material 部分指定颜色、曝光、纹理、UV 平铺和 Shader 组合。色彩分量按线性 RGBA 输入。同一场景内可共享材质，编辑共享材质会更新所有引用它的对象。使用 Mesh Renderer 的 Map override 和 Tint Override 单独覆盖一个实例。Map override 中 Inherit 继承材质，None 使用白色纹理。
4. 从 Project 双击模型或预制体将其实例化。双击材质或贴图应用到当前选择。也可以把资源条目拖入 Scene。材质预设在应用时创建独立的场景内材质。**File → Save selection as prefab…** 保存当前物体和子层级，实例化时分配新 ID，内部共享关系会保留。
5. **Ctrl+S** 保存到当前工程的 `Assets` 内。新场景需要在 Project 选中它，点击 **Set as startup**。点击场景空白处或 **File → Project settings** 可以设置启动场景、工程名、缓存预算、默认背景、主相机和分配器。分配器为当前会话的选项。
6. 在 Game 检查主相机画面，关闭 Editor。独立 Player 用 `dotnet run -c Release -- --project "工程目录"` 读取最后成功构建的启动场景。部署时保留 `Project.toyproject` 与 `Library`。直接传 `--scene` 读取源文件时还需要对应的场景文件。

## 实时协作

参考 [Unreal 多人编辑](https://dev.epicgames.com/documentation/en-us/unreal-engine/multi-user-editing-overview-for-unreal-engine)。Toy3D 的 [Live 会话](../../Tools/AssetBuilder/LiveScene.cs) 面向在 Windows 上编辑同一场景或预制体的团队。先让所有人取得相同的资产、代码和场景起点。使用可信的共享目录，需要支持独占创建和同目录原子替换。仅向协作者授予读写权限，避免使用多端异步同步盘。

1. 打开已保存的文档，点 **Live → Start shared session…**，在工程资源目录之外新建 `.toylive` 文件。会话包含当前编辑，包括尚未写入源文件的变动。
2. 同事在自己的 Editor 打开同一文档，点 **Live → Join shared session…** 选择该文件。允许同一初始版本或刚保存的会话最新版本。标题栏显示 Live 和版本号。点 **Frame last shared selection** 可定位上次提交选中的对象。
3. 每 400 ms 在后台检查一次。完成编辑操作后合入各自的修改。拖动、编辑输入框、打开对话框以及 Play 期间暂缓接收。退出 Play 后接收期间的更改。Undo 和 Redo 会把自己的操作合到现有状态上。如果同事改了同一字段，撤销会被阻止。
4. 出现 **Conflict** 时打开 **Live → Review conflicts…** 逐项裁决。点 **Apply to session** 后仍会检查更新的版本。取消会保留两边的修改。**Offline** 表示目录或文档不可用，恢复访问后自动重试，新会话或回退的旧版本需要重新加入。
5. 等到 **Live pending** 变为新版本号再点 **Leave session**。离开保留本地编辑，其他人能继续协作。某位成员用 Ctrl+S 将确认后的结果写入自己的场景，走下方的磁盘合并流程。共享会话不会自动保存到工程、同步外部资产或提交版本控制。

会话每次写入一个完整文档，最多 16 MB。空闲时只检查固定长度的文件头。只记录最近一笔修改的选择，未传输实时光标、音视频或脚本源码。请只打开可信的会话文件。使用 [并发测试](../../testcase/Assets/LiveCases.cs) 和 [双进程 Editor 测试](../../testcase/Editor/LiveSmoke.cs) 核对写入竞争、冲突、撤销和断线恢复。

## 多人分区编辑和合并

参考 [Unreal 的独立对象文件](https://dev.epicgames.com/documentation/en-us/unreal-engine/one-file-per-actor-in-unreal-engine)和 [Unity 的场景与预制体合并](https://docs.unity3d.com/6000.0/Documentation/Manual/SmartMerge.html)。在 Toy3D 里可以把一条街道、一栋建筑等[流送分区](../../PC.md#分区预制体)分别保存为独立预制体。把 `.prefab` 和旁边的 `.meta` 一起交给版本控制，主场景引用它的资产 ID。分区可独立合并，同一文档的未保存修改也可通过[实时协作](#实时协作)交换。

1. 在 Project 单击预制体，点 **Edit prefab**。也可以从 **File → Open scene…** 选择 `.prefab`。保存时保留原有对象 ID。预制体只允许一个根对象。双击资源依然创建独立实例，已实例化的副本不跟随源文件变化。
2. 保存当前文档时，Editor 比较打开或上次保存的版本、内存里的编辑、磁盘上的最新内容。不同对象或同一组件的不同字段可自动合并。向量按整体处理。同一组件内的列表作为一组，避免把两次编辑的时间和关键帧数据错配。
3. 下图中，物体名取本地值，位置取磁盘值，缩放还待选择。分别点选需要的值，再按 **Merge and save**。**Use all** 让本列覆盖所有冲突项。按 **Cancel** 保留内存里的修改，磁盘文件不变。若审阅期间磁盘又发生变化，重新保存会读取最新内容。

![场景字段冲突选择](Merge.png)

[合并器](../../Tools/AssetBuilder/SceneMerge.cs)把一边删除、另一边编辑的物体与组件一起处理。引用失效、父子循环、重复组件、双方同时编辑且对象顺序发生变化等情况会阻止写入，可用 **Save as** 保留另一份文件。合入磁盘上的变更后，撤销记录以新磁盘版本为起点，Ctrl+Z 仅撤销这次合入的本地改动，较早的撤销记录会清空。保存到其他文件仍由系统保存对话框确认覆盖。并发写入保护针对使用同一保存流程的 Editor，其他程序应避免在最终写入瞬间替换文件。

也可以用命令行合并同一场景的三个版本。依次传入共同基线、本地版本、传入版本和新文件路径。输出为 `.toy3d` 或 `.prefab`，输入可以使用版本控制工具导出的临时文件名。

```powershell
dotnet run --project Tools/AssetBuilder -c Release -- --merge base.toy3d mine.toy3d theirs.toy3d result.toy3d
```

退出码 0 表示已写入新文件，1 表示输入或输出错误，2 表示需要人工选择。冲突时列出对象 ID 和字段名，不生成带冲突标记的资产。检查见[合并测试](../../testcase/Assets/MergeCases.cs)。

## 材质贴图节点图

点 Project 搜索框右侧的方格按钮 **New material map**。窗口从一张双色条纹贴图开始。新文件保存在当前项目的 Assets 目录下，文件名使用 `.texgraph`，也可以指定子目录。

![节点、连线和贴图预览](MaterialMap.png)

1. 点 **Add node** 添加节点。Color 接受 `#RRGGBB`，Image 可选取图文件同级目录和子目录里的位图。没有指定图片时使用白色。Stripes、Checker、Gradient、Rings 和 Noise 生成图案。
2. 从右侧 RGBA 端口拖到另一个节点的输入端口，也可在属性栏选择输入。右键点击输入端口断开连接。Blend 使用遮罩的红色通道，在输入 A 和 B 之间混合，无遮罩时使用 Amount。Invert、Multiply 和 Add 可以继续处理结果。
3. 拖动空白区平移，滚轮缩放，按 F 居中。Ctrl+Z 撤销，Ctrl+Y 重做。选择一个节点，点 **Set output** 切换输出。预览在后台更新，显示用途和色彩空间。贴图名称中的 `metal`、`roughness`、`mask`、`normal` 等会影响用途和压缩格式。
4. 按 Ctrl+S 或点 **Save map**，再选中网格，双击 Project 中的贴图即可应用。点 Inspector 的 **Edit material map** 重新打开节点图。导入外部节点图时，Editor 会将图和输出引用的源图片复制进工程。

[构建器](../../Tools/AssetBuilder/TextureGraph.cs) 支持 1 到 64 个节点，输出边长 32 到 1024 的二次幂。将颜色转换到线性空间后混色，再按用途压缩、生成 mip 链。只有通向输出的节点需要求值。发布时使用编译后的纹理，游戏无需重新求值，也无需保留节点源文件。逐像素、随时间或视角变化的效果可用下面的着色器图。

## 着色器节点图

在 Project 搜索框旁点代码图标 **New shader graph**。默认 Iridescent 材质把观察角度映射到两种颜色之间，粗糙度随时间变化。**Presets → Moving bands** 生成移动的条纹。可以从 **Empty** 开始创建自己的图。

![Shader Graph 画布与 Vulkan 材质预览](ShaderGraph.png)

1. 在 **Add node** 选输入、通道、函数、运算或表面输出。从节点右边拖线到输入，或在右侧属性选择来源。右键输入断开。拖空白处平移，滚轮缩放，F 居中，Delete 删除，Ctrl+Z 撤销，Ctrl+Y 重做。每个输出可放一个，整张图最多 64 个节点。
2. **Constant** 使用线性 RGBA。**UV** 包含材质平铺。**SampleTexture** 采样网格材质的贴图，未连接 UV 时使用网格 UV。**Fresnel** 使用视线和法线夹角余弦的补值。**Time** 单位为秒，普通场景跟随模拟时间，实时场景跟随 Coast 时钟。三维向量均为世界空间，标量端口读取 X。
3. **BaseColor** 与贴图和材质颜色相乘，**Alpha** 调整不透明度，**MapUV** 改变最终贴图采样坐标。**Roughness**、**Metallic**、**Normal** 和 **Emission** 覆盖材质的粗糙度、金属度、世界法线和自发光倍率。未连接输出保留材质默认值。不透明物体的透明度低于 0.5 时裁剪，同步影响阴影。半透明混合需要实时场景和 Transparent 材质。
4. 右侧使用引擎的 Vulkan 前向管线，默认白贴图。可切换球体和 UV 平面，拖动 **Time** 检查动画。只改时间、预览形状或节点位置会重用编译结果。预览光照与实际场景的天空、阴影和后处理会有差异。
5. 将文件存为项目 Assets 下的 `.shadergraph`。点 **Save shader** 或 Ctrl+S 编译全部五条路径。选择网格后双击资源应用，在材质或资源 Inspector 点 **Edit shader graph** 重新打开。外部图也可以通过 Import assets 导入。

[构建器](../../Tools/AssetBuilder/ShaderGraph.cs) 验证端口和所有分支的环路，只为连到输出的分支生成 GLSL。打包时使用原有 Shader 变体索引、SPIR-V 和反射数据去重。运行时不需要图文件和编译器。当前范围是单贴图网格表面，暂不生成顶点位移、路径追踪或后处理着色器。

## 粒子节点图

给物体添加 **Particle Emitter**，在 Inspector 点击 **Particle graph**。新图以 Halo 环形发射为例。点击 Presets 可加载 Vortex 涡旋，Empty 可移除所有节点。窗口内的改动在点击 **Apply graph** 或按 Ctrl+S 时一起应用，返回场景后可以一次撤销。保存场景或预制体可保留节点与位置。

![粒子节点连线、参数和轨迹预览](ParticleGraph.png)

- 从右侧输出点拖到另一个节点的输入点，右键点输入可断开。侧边栏可以选取输入或修改 Constant 的四个分量。拖动空白处平移，滚轮缩放，F 居中，Delete 删除选中节点，Ctrl+Z 和 Ctrl+Y 撤销与重做。
- **Spawn** 输出在出生时生效。SpawnOffset 叠加局部偏移，Impulse 增加局部发射速度。Ring 生成 XZ 单位圆方向，Direction 给出球面方向，Random 是粒子存活期间固定的随机数。
- **Update** 在每步积分前计算。Force 增加世界空间加速度，Drag 使用指数阻尼，Spin 给自转增加角速度。Position 相对当前发射点，Velocity 和 Speed 取当前速度。Age 使用秒，Phase 为已过寿命比例。
- **Display** 的 Tint 和 Size 分别乘以基础的颜色和大小。Mix 在 A、B 间插值，用 Phase 连 Weight 可以做渐变。每条连线承载四个数值，标量复制到四个分量，只需一个数值的输入读取 X。未接的运算输入取零，未接的输出不生效。每个输出只可出现一次。
- 右侧 **Motion preview** 在独立模拟中投影至多 512 个点。Pause 暂停，Restart 重启。要观察场景材质、实际网格和 PhysX 碰撞，应用后进入 Play。**Live simulation** 显示模拟后端和生成、更新的指令数。
- 在 **Simulation** 选择 **Gpu** 可在显卡上运行节点图，运行时 Inspector 显示已使用过的槽数和容量上限。CPU 模式显示存活数、预留的粒子池大小和节点图附加列大小。可在 **Profiler → Graph** 检查 **Particle simulation** 耗时。预览点仍由 CPU 生成。需要读取粒子、碰撞或路径追踪时选择 **Cpu**。详见[两种模拟路径的差异](../../PC.md#gpu-粒子模拟)。

## 多轨时间轴

从 **View → Timeline** 打开面板，点击 **Create timeline**。新物体上的 Timeline 组件可设置时长、播放速度、自动播放和循环。下拉菜单可选择场景里的其他时间轴，旁边的设置按钮可重新选中控制物体。

1. 在 Hierarchy 选择一个或多个目标。在时间 0 点击 **Key selection** 记录起始姿态。
2. 在标尺点击下一时刻，或在时间框中输入秒数并按 Enter。调整物体、镜头或灯光后再次记录。相同时间的记录会覆盖原关键帧。
3. 拖动菱形可按 30 fps 网格调整时间。点轨道名称选中目标。前后箭头可跳到相邻关键帧，减号删除选中物体在当前时刻的关键帧。场景撤销和重做也适用于时间轴。
4. 点击播放，进入独立的游戏副本。在播放中点击标尺或输入时间会暂停并预览该帧。停止后恢复编辑姿态。保存场景时，时间轴跟场景一起写入并随 Player 发布。

![Signal Run 的镜头切换、关键帧、动作和声音轨道](Timeline.png)

每个目标的 Timeline Track 最多容纳 4096 个关键帧，可选线性、平滑或保持。按需关闭位姿、相机视角或灯光通道。位姿为本地坐标，旋转用四元数球面插值，缩放不能跨零。灯光通道控制颜色和强度，优先使用局部光。每个目标同时绑定一个控制物体。建议避免在同一通道同时使用动态刚体和时间轴。

选中一个物体，在时间轴上定位后点 **+ Clip**，从工程中选择音频或动作。紫色条代表动画，绿色条代表声音。左右拖动条可以调整开始时间，在 Inspector 的 Timeline Track 中修改 Start、Length 和 Source in，单位均为秒。每个物体最多容纳 256 个片段，音频和动作可以同时播放，同一类型的片段在同一物体上不能重叠。面板较窄时可以拖宽停靠区。

插入片段会补上缺少的 Animation Player 或 Audio Source。时间轴接管对应组件的自动播放。动画按时间轴的时钟采样，结束后恢复受控通道的初始姿势。音频按片段起点、裁剪长度和播放速度混音，语速和音高同步变化。长音频可在 Audio Source 上开启 Streaming。导出仅引用的内容时会包含片段资源，运行时进入片段才加载，离开后释放租约。当前按帧启动声音，未提供采样级起播同步。相同物体的 Transform 关键帧优先于根节点动画，建议用父物体做整体移动。

[运行时](../../Scene/Timeline.cs) 在常规 Update 后、IK 和蒙皮前采样。脚本可用 Play、Pause、Seek 和 Finished，运行中增删轨道后调用 Rebind。重载存档会恢复播放状态和进度。选中至少有两个关键帧的物体，在 Inspector 的 **Segment easing** 选择一段。Shape 可套用预设，也可拖动绿色起点手柄和橙色终点手柄，或输入 0 到 1 的坐标。横轴 X 是经过的时间比例，纵轴 Y 是从左关键帧到右关键帧的插值比例。在 **All channels** 下编辑整段的默认曲线，选择 Track 可恢复轨道插值。音频、动作和切镜时间不受影响。

### 逐通道曲线

在 **Channel** 选择单独的位移轴、缩放轴、视角、光强、红绿蓝或旋转。可选项取决于物体的组件和已启用的轨道。上图显示该属性在全部关键帧间的变化，紫色区间为当前段。点击区间可以跳转，纵向拖动圆点可调整关键帧的值，也可直接输入 **From** 和 **To**。相邻区间共享端点。旋转只调进度，使用同一个四元数球面插值来保持朝向连续。

![位移 X 的关键帧与缓动曲线](Easing.png)

下图控制选中通道在该段内的进度。例如给镜头的 Position X 选择 Ease in，同时给 Field Of View 选择 Ease out，就可以先快速变焦，再加速横移。选择 **Use segment** 移除单个通道的自定义曲线。自定义曲线跟随左关键帧移动。通道共享时间点，可分别编辑数值和缓动。脚本接口见 [ValueAt、SetValue、SetEasing 和 Progress](../../Scene/TimelineTrack.Channels.cs)，运行 `dotnet run --project testcase/Scene -c Release -- --curves` 检查重排、读写兼容和采样开销。

选中相机后，点击时间轴上的相机图标，在播放头位置切换镜头。同一时刻再次添加会替换该镜头。橙色条表示每个镜头的时段，拖动可以改起点，点选镜头后将播放头放到起点，点减号删除。首个切点之前和时间轴结束后恢复场景主相机。禁用镜头时也回退到主相机。每个时间轴最多可添加 1,024 个切点，建议同一时刻只用一个时间轴切换相机。

场景主相机设置保持不变。游戏、未指定独立监听器的音频和未指定观察者的流送分区使用 SceneWorld.ActiveCamera。切换相机时重置时间抗锯齿等依赖上一帧的效果。脚本可使用 SetCut、MoveCut、RemoveCut 和 CutAt。

![镜头切到侦察机器人后的 Vulkan 回读](CloseUp.png)

## 性能分析

在 3D 工作区选择 **View → Profiler** 或底部 Console 旁的 Profiler 标签。播放时记录最近 240 个渲染帧，切走后停止采集。点击图线或 **Freeze** 锁定帧，左右箭头逐帧查看，**Resume** 恢复采集。**Clear** 清空历史。**Export** 记录点击时窗口内的帧和各渲染阶段。选定 JSON 路径后，后台任务将快照写入临时文件，写入成功后再替换目标文件。后续采集和清空历史都不会改变快照。

![Signal Run 的实测帧和渲染阶段](Profiler.png)

**Stats** 切换到所选帧的内存、场景、物理和混音统计。有粒子池或 GPU 粒子调度时会显示 **Particles**。**Chart** 返回时间曲线，两种视图共用冻结位置。导出的每帧 JSON 保留原有字段，并增加以下数据。

- `audio` 来自 `AudioMixer.Statistics`。同一份 PCM 采样被多个声源共用时只计一次，可能也出现在资源缓存中。流式页面、混响延迟线和每个声源的双耳滤波缓冲分别统计。`StarvedVoiceFrames` 从混音器启动起累计，两个声源各缺 256 帧就增加 512。设备输出帧数见 `DeviceFrames`。
- `physics` 来自 [PhysicsWorld.LastStep](../../Scene/Physics/PhysicsWorld.cs)，显示最近完成的 PhysX 固定步。无可用样本时为 `null`。多个渲染帧可能显示同一物理步，一帧也可能执行多步。跨帧比较时请核对 `Step`，不能把每帧显示的值直接相加。
- **PhysX** 卡片的前两行分别显示活动与休眠动态刚体数、接触对数与本步进出通知数。触发器和移除时补发的退出通知均计入，每对每次通知计一次。后面三行依次显示同步与求解、回写与分发、单步总耗时，单位为毫秒。分发包含关节检查和用户回调。
- `cpuParticles` 统计当前场景的 CPU 存活数和预留字节，`ReservedBytes` 已包含 `GraphBytes`，分屏只统计一次。`gpuParticles` 汇总所有相机提交的工作。**GPU slots** 是各相机提交的槽位数，过期槽可复用。**Calls/steps** 分别表示调度命令数和推进的模拟步数，间接调度也计一次。**Upload/GPU** 分别表示本帧上传量和本帧使用的设备缓冲区间大小。详见 [GPU 粒子模拟](../../PC.md#gpu-粒子模拟)。
- `network` 来自 `Multiplayer.Statistics`。未绑定多人会话时为 `null`，面板隐藏该组。收发量统计会话启动以来实际传输的应用数据，包括消息头和部分读写。缓冲容量只计托管收发数组。两项均不含系统套接字和 TLS 额外开销。客户端可通过 `DeferredSnapshots` 查看因本地预制体暂时不可读而跳过的快照数。

![同一帧的内存、粒子、场景、物理和音频统计](FrameStats.png)

独立 Player 使用 `--profile-frames 120` 可在结束时查看 `[Mixer]` 和 `[Particles]`。场景有物理步采样时还会打印 `[PhysX]`。多人 Player 和专用服务器结束时还会打印 `[Traffic]`。

紫线是当前线程在模拟、场景提取和渲染提交上的总耗时，包含等待可用渲染资源的时间，P95 取当前窗口的 CPU 样本。绿线是 Vulkan 图形队列计时，按提交编号匹配。未收回的时间戳或无时间戳支持时显示横线。表格按 GPU 耗时降序，无 GPU 数据时使用 CPU。CPU 和 GPU 可重叠执行。

alloc 和每个阶段的 KB 统计当前线程的新托管分配。悬停在汇总行可看资源缓存、图形缓冲及图像容量、三角形数、物理体和声源数。容量以 1024 换算，范围不含进程其他部分及驱动内部开销。

汇总行的提示还会显示同一 Vulkan 上下文中 VMA 分配的数量与字节数，以及底层显存块数量和预留容量。导出的每帧 JSON 在 `allocator` 中保留这四个原始数值。多视图共享分配器，统计值只计一次。图形资源容量、VMA 分配和显存块容量有重叠，不能相加。冻结只影响采集，游戏仍可运行。

### 托管调用栈火焰图

在 **Profiler** 点击 **Stacks**，继续操作三秒。点击 Cancel 或切出 Profiler 可取消。采集结束后默认选中有采样的编辑器主线程。可以选择其他线程或 All threads。采样窗口独立于已冻结的帧历史。分析使用当前进程的 [.NET EventPipe](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/eventpipe)，需要启用 .NET 诊断，不要求内核 ETW 权限。

![真实运行中的 Signal Run 托管调用栈](ManagedStacks.png)

- **Managed samples** 按运行托管代码时的采样次数统计。**External samples** 表示位于托管代码之外的采样，可能是系统调用、驱动或等待。方法的宽度按采样数计算，不能直接读作精确的 CPU 毫秒。
- **Allocation bytes** 按 GC 分配采样给出的估算字节数统计。每次采样覆盖一批分配，调用栈对应触发这次采样的位置。要确认某次调用精确分配多少，请用[同步作用域统计](../../Profiling/README.md)。需要逐对象分配或原生栈时参考 [Windows 录制器](../../Tools/Profile/README.md)。
- 上层调用下层。点击方块放大调用路径，右键或 Up 回到上层，Reset 回到所选线程。输入名称高亮方法并筛选右栏。Inclusive 包含子调用，Self 只含以该方法结束的采样。右侧按 Self 排序，同一函数由不同路径调用时分别列出。
- **Export** 导出所有线程的聚合 JSON，包括函数名、父节点、线程编号、三组计数与缺失统计。[采集器](../../Tools/StackSampler/ManagedSampler.cs) 使用 16 MB 的 EventPipe 缓冲区，最多保留 65,536 个调用节点和每条栈靠近叶端的 160 帧。窗口底部列出丢失事件、无栈采样、截断和达到容量后舍弃的采样。不会写入原始追踪文件。采集器仅供编辑工具和测试使用，采样工作本身会影响性能。

### 渲染图检查

在 **Profiler** 选中已完成的帧，点 **Graph**。左侧按执行顺序列出各通道的 CPU 录制时间和 GPU 时间。右上角可以切换分屏合成和各相机。关闭窗口会恢复打开前的采集状态。

![Signal Run 第 150 帧的实际通道与资源访问](RenderGraph.png)

选择左侧通道、点击矩阵某列或按左右方向键逐步查看。紫色表示写入，蓝色表示读取或交接，橙色表示加载已有颜色再写回。行内细线连接同一资源的多次使用。不同资源标有相同的 S 编号，表示它们分时复用同一临时槽。点下方 **Depends on** 里的名称可以回到上游通道。Unchanged 表示仍使用原状态，连续采样会保留在表中。

参考 [Unity Render Graph Viewer](https://docs.unity3d.com/6000.0/Documentation/Manual/urp/render-graph-viewer-reference.html) 的通道和资源视图。这里记录编译后的图、队列计时和当前线程分配，不复制图像。单次 Draw 的纹理、管线状态和回放可通过下方的 RenderDoc 入口查看。

### RenderDoc 抓帧与回放

安装 Windows x64 [RenderDoc](https://renderdoc.org/) 及其 Vulkan 层。Visual Studio 选择 **Toy3D.Editor (RenderDoc)**，或在仓库根目录运行以下命令。普通启动保持原有渲染路径。

```powershell
dotnet run --project Editor -c Release -- --project (Resolve-Path Examples/Relay).Path --renderdoc
```

在 **View → Profiler** 点 **RenderDoc** 并选一个新的 `.rdc` 文件。它捕获下一次实际提交的 Scene 或 Game 视口，包含未保存编辑、暂停姿态和分屏。Freeze 只冻结计时历史，无法恢复过去某一帧的显存。视口通过外部图像交给 Avalonia，抓帧不包含编辑器面板。点 **Replay** 在默认安装位置的 qrenderdoc 中打开上一次捕获。自定义安装位置可以从 RenderDoc 手动打开文件，路径见 Console。

独立 Player 在所有场景参数之后传 `--renderdoc 帧号 新文件.rdc`，帧号从 1 开始，范围 1 到 216000，写完即退出。保留游戏内 UI，传 `--no-ui` 可以关掉。以下命令使用已构建的 Release 程序和已导入的 Signal Run。

```powershell
.\bin\Release\net11.0\Toy3D.exe --project Examples/Relay --split --renderdoc 12 .\bin\Split.rdc
```

[抓帧逻辑](../../Runtime/Vulkan/RenderDocCapture.cs) 只通过[应用内 API](https://github.com/baldurk/renderdoc/blob/v1.x/renderdoc/api/app/renderdoc_app.h) 访问 Vulkan 已经加载的层。支持调试标签时，Event Browser 中的渲染通道与 Graph 同名。展开 **View 1** 或 **View 2** 选择绘制，再看 Pipeline State 和 Texture Viewer。抓帧有显存、时间和磁盘开销，可能改变可用的驱动扩展。不要用抓帧模式测基准。文件包含着色器、资源内容和渲染数据，只处理可信来源的捕获。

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
