# 资源工程

## 导入 FBX 和贴图

在 Editor 的 **File → Import assets…** 选择外部文件。双击 Project 中的 FBX，或在 Inspector 点 **Add to scene**，可以把层级、实例、网格和分材质的子网格加入场景。保存场景后，Player 直接按 GUID 读取编译数据。

也可以在仓库根目录运行以下命令。已有工程跳过第一行。

```powershell
dotnet run --project Tools/AssetBuilder -c Release -- --new D:\ToyProject
dotnet run --project Tools/AssetBuilder -c Release -- --import D:\ToyProject D:\Art\ship.fbx D:\Art\wood_normal.png
dotnet run --project Tools/AssetBuilder -c Release -- D:\ToyProject
dotnet run --project Editor -c Release -- --project D:\ToyProject
```

[ProjectBuilder.Import](../Tools/AssetBuilder/ProjectBuilder.Imports.cs) 默认用 `Imported/文件名` 作为逻辑路径。同路径再次导入会更新原资源，根 GUID 不变。不同目录的同名资源可以通过 `destination` 参数指定不同的工程相对路径。源文件由提供者保管，外部导入不会把 FBX、PNG 等原件复制到工程，也不会删除原件。

| 工程中的文件 | 用途 |
| --- | --- |
| `Project.toyproject` | 启动场景、缓存预算及工程设置 |
| `Assets/**/*.toyimport` | 必须保留的二进制导入索引，记录逻辑路径下的 GUID、类型、内容摘要、大小和依赖 |
| `Imported/<SHA256>.t3a` | 必须保留的导入数据。同内容共享一份，旧版本可供未释放的租约继续读取 |
| `Assets/` 内其他源资源及对应 `.meta` | 场景、预制体、脚本资源、Shader 和 glTF 等保留原有构建流程 |
| `Library/` | 可重建的目录和构建缓存。Player 启动前需要生成 `Library/catalog.json` |

将前四项纳入版本控制。移动导入项时用 Editor 或 [ProjectBuilder.Move](../Tools/AssetBuilder/ProjectBuilder.Files.cs) 一起移动索引。若直接把 FBX 或贴图放进 `Assets/`，构建器会在旁边生成 `.meta` 和 `.toyimport`，监视源内容和导入参数。成功后移走这些源文件，仍可由索引和 `Imported/` 重建。再次修改压缩格式、用途或 Mip 时需提供源文件。删除导入项前先移除场景对其子项的引用。历史数据文件保留，避免损坏其他项目引用或未释放的旧版本。

编辑器移动资源和移入 `Trash/` 时会核对资源 GUID，按组移动现有的源文件、`.meta` 和 `.toyimport`。目标位置已有同名文件或目录时会拒绝操作。移动中遇到 I/O 错误时按相反顺序尝试还原，若还原也失败会同时报告这些错误。同一进程中，指向相同工程目录的构建、导入和移动会依次执行。外部工具仍需避免同时改写这些文件。用 `dotnet run --project testcase/Assets -c Release -- --moves` 检查这些行为。

## FBX 数据

[导入器](../Tools/AssetBuilder/FbxImporter.cs) 使用固定版本的 [ufbx](../Tools/AssetBuilder/Native/ufbx/README.md)，支持 64 位小端主机。构建 Editor 或 AssetBuilder 需要 C11 编译器。Windows 默认查找 Visual Studio C++ x64 工具链或 clang，其他平台使用 cc。Player 无需此原生库。导入器使用只读文件映射，禁止解析库自行打开外部文件。将配套文件放在模型同目录或其子目录。绝对路径仅尝试在导入目录查找同名文件，越界路径、链接、缺失的必要文件和损坏的数据会报错。

| 资源 | 读取方式和内容 |
| --- | --- |
| `ModelScene` | [ModelSceneData](ModelData.cs) 保存节点、父子关系、局部变换、可见性、实例材质绑定、元素表和连接。运行时坐标为右手 Y 向上，单位为米 |
| `Model` | [MeshData](GraphicsSerialization.cs) 保存三角化、去重的顶点和 16 或 32 位索引。控制点对应表和材质槽号可单独读取 |
| `ModelMaterial`、`Texture` | 基础色、发光、粗糙度、金属度及按属性、UV 集、寻址方式绑定的贴图。内嵌贴图转为独立资源，属性树的 Content 节点只保存引用 |
| `Animation`、`Skin`、`Morph` | [ModelAnimation](ModelAnimation.cs) 保存动画栈的变换和属性轨道、双精度时间及关键帧标记。另存蒙皮簇的骨骼、绑定矩阵、控制点、权重以及变形目标的偏移 |
| `Camera`、`Light` | 相机投影与光源参数。实例化时应用相机与平行光 |
| `Skeleton`、`Pose`、`Constraint`、`Geometry`、`Metadata` | [ModelDocument](ModelDocument.cs) 按对象保留属性树、原始拓扑、其他 UV 集、顶点色、动画层和源曲线、NURBS、约束、选择集、自定义字段等。元素表和连接表可定位关联数据 |
| `Media` | 音频及几何缓存按文件独立存储。Maya XML 描述文件通过依赖引用 MC 或 MCX 数据，PC2 直接存储。字段 1 是媒体数据 |

[场景实例化](../Runtime/ModelInstantiation.cs) 会生成可编辑的节点、材质和网格引用。蒙皮、动画、变形、约束和扩展属性提供数据读取接口。当前静态绘制路径使用位置、法线、首套 UV 和现有材质能力，动画播放、骨骼驱动、约束求解和 DCC 专用着色网络需要各自的运行系统。

## 贴图

[TextureImporter](../Tools/AssetBuilder/TextureImporter.cs) 接受 PNG、JPEG、WebP、BMP、TGA 和 Radiance RGBE HDR，使用 [BCnEncoder.Net](https://www.nuget.org/packages/BCnEncoder.Net/2.3.0) 编码。自动模式依据 FBX 材质属性、独立图片文件名和透明度选择格式。可以通过 `ImportSettings.Usage` 和 `Format` 明确覆盖。常见组合如下。

| 用途 | 默认格式 |
| --- | --- |
| 不透明颜色、带透明度的颜色 | BC1、BC7 |
| 法线、双通道数据 | BC5，法线在采样时恢复 Z |
| 遮罩、高度、粗糙度、金属度、AO、不透明度 | BC4 |
| ORM 等多通道线性数据 | BC7 |
| 非负 HDR | BC6H UFLOAT |

颜色默认使用 sRGB。Mip 在原像素缓冲区内逐级生成，法线重新归一化。每级独立寻址，末级小于 4×4 时按完整块编码。需要兼容其他数据时可指定 BC2、BC3 或 RGBA8。设备未启用 BC 时用 [BlockCompression](BlockCompression.cs) 解码上传。BC 为有损压缩，不能用导入产物恢复源图。

## 存储与按需读取

[AssetFile](AssetFile.cs) 使用小端 T3DA 格式。文件头包含主版本、次版本、资源类型、字段数。每个字段记录稳定的编号、必需标记、解码与存储长度、CRC32。每 128 KB 独立压缩，压缩不节省空间时写原块。新增可选字段使用新编号，旧读者跳过未知可选字段，遇到未知必需字段或不同主版本时拒绝读取。原有 T3DT、T3DM 和 Brotli 资源仍有兼容读者。单个源文件、单个产物和其解码字段总量各限 256 MB，贴图最长边 16,384，目录索引限 16 MB。

[WAV 导入器](AudioClip.cs) 接收单声道、立体声和带扬声器掩码的 5.1、7.1 或 7.1.4。多声道文件须使用 [WAVEFORMATEXTENSIBLE](https://learn.microsoft.com/en-us/windows/win32/api/mmreg/ns-mmreg-waveformatextensible)。支持 0x3F（后环绕）、0x60F（侧环绕）、0x63F（7.1）和 0x2D63F（7.1.4）。声道按掩码从低位到高位排列，未知布局或声道数量不一致会拒绝导入。

[音频分页](AudioStream.cs) 的旧版 PCM 和 Opus 次版本仍为 0、1。多声道使用次版本 2、3，在原有音频头后追加 32 位扬声器掩码。PCM 每页按完整帧截断到不超过 128 KB，六声道每页最多 5,461 帧，十二声道每页最多 2,730 帧。[Opus](OpusPages.cs) 每页最多 30,720 个解码样本，多声道按顺序写入各声道的独立单声道包组，每组开头有自己的解码跳过帧数。读取后恢复交错顺序。每个播放实例最多缓存两个采样页，解码器状态和临时缓冲区另计。详见[环绕声播放与路由](../PC.md#环绕声)。

`AudioStream.ReadFrames(frame, realtime, loop)` 借用从指定帧到页尾的交错采样，须在下一次访问同一个流之前消费完。实时请求遇到未就绪的页时返回空片段，离线请求可以等待。播放游标位于整数帧、每次前进一帧、无需混响或耳机滤波时，单声道和双声道音源可以直接按片段混入立体声输出。需要相邻采样做插值时用 `PrepareWindow` 查询安全范围。用 `--mixer` 和 `--realtime-audio` 运行 `testcase/Assets` 中的混音与跨页测试。

[IAssetStore](AssetStore.cs) 接收资源记录并返回可定位的有界流。可以用文件、内存或未来 VFS 的文件切片实现。读取从流当前位置开始，仅扫描字段头，请求的字段完成解码后校验 CRC。大块直达目标缓冲区，临时块使用池化数组。

```csharp
using var assets = new AssetManager(project, budgetBytes: 8 * 1024 * 1024);
var model = assets.Catalog["Imported/ship.fbx"];
var scene = assets.ReadFields(model.Id, model.Kind, f => ModelSceneData.Load(f, includeConnections: false));
var part = scene.Nodes.First(n => n.Mesh != Guid.Empty);
using var mesh = assets.AcquireMesh(part.Mesh);
var id = assets.Catalog["Imported/wood_normal.png"].Id;
var info = assets.DescribeTexture(id);
using var mip = assets.AcquireTexture(id, firstMip: info.Levels - 1, levels: 1);
```

[AssetManager](AssetManager.cs) 的同步与异步租约在同一修订和读取范围内共享数据。用完释放租约，缓存按最久未使用顺序淘汰空闲资源。零预算会在最后一个租约释放时回收。预算按载荷计，仍有使用者的资源可以超过预算。GPU 资源由渲染后端按提交完成进度回收。

[资源缓存](ResourceCache.cs)按类型和键合并正在进行的解码。取消 `AcquireAsync` 只结束当前调用者的等待。已经开始的同步解码可继续完成，最后一个等待者也取消时，未交付的结果会直接释放。项目资源按 ID、修订号、数据摘要、类型、长度、存储方式和请求的变体区分。仅重命名时复用已加载的数据。旧修订失效时，已经取得的租约仍然有效，最后一次释放才会扣除旧修订占用的字节。解码和资源的 `Dispose` 均在缓存锁外执行。同一缓存内，加载器请求尚未完成的资源时会记录依赖。若新请求造成循环等待，缓存会抛出 `InvalidOperationException`。检测覆盖同步嵌套、传递执行上下文的后台任务，以及各自启动后互相请求的加载器。

场景分区与网格流送把未完成的读取计入各自的并发上限。加载中离开范围，旧结果不会激活远处对象。在读取结束前折返时，同一修订可以复用该任务。运行 `dotnet run --project testcase/Assets -c Release -- --cache` 检查并发、取消、失败恢复和批量淘汰开销。

[ProjectWatcher](../Tools/AssetBuilder/ProjectWatcher.cs) 在后台合并变动并重建，调用方把发布回调调度到主线程，再调用 `AssetManager.Reload()`。新请求拿到新版本，旧租约在释放前继续有效。普通资源沿用 Brotli，Shader 通过原有编译器生成可随机访问的变体。

## glTF

静态 glTF 2.0 的 `.gltf` 和 `.glb` 支持工程内相对路径、内嵌 base64 和 GLB 二进制块。导入器展开默认场景的节点变换，按三角形图元生成子网格。保留位置、法线、第一套 UV、基础色、基础色贴图和采样器，缺少法线时按面面积计算顶点法线。外部纹理按 GUID 共享，内嵌图像在同一模型中复用。支持无索引和 8、16、32 位索引。只使用基础色通道，暂不处理动画、透明混合和完整 PBR。蒙皮、变形目标、稀疏访问器与必需扩展会被拒绝。
