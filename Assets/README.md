# 资源工程

[ProjectPaths](ProjectPaths.cs) 管理工程根目录的 `Project.toyproject`、`Assets/` 和 `Library/`。配置和源文件旁边的 `.meta` 应与源文件一同纳入版本控制。移动源文件时一同移动对应的 `.meta`，场景中的 GUID 保持不变。导入配置包括色彩空间与 Mip 开关。

运行 `dotnet run --project Tools/AssetBuilder -c Release -- 工程目录` 生成 `Library/catalog.json` 和按内容寻址的产物。构建器根据源内容、配置、导入器版本和依赖版本决定是否重建。普通资源用 Brotli 压缩，同内容共用产物。Shader 通过原有编译器和包含解析器生成可随机访问的变体文件。构建成功后才替换索引，历史产物保留以供仍在使用的旧版本读取。

[AssetManager](AssetManager.cs) 通过 GUID 查询，`Acquire` 和 `AcquireAsync` 返回需要释放的租约。自定义解码器针对同一 GUID、版本和返回类型应保持一致。多个使用者共享解码结果，按只读方式使用。用完后释放租约，缓存按最久未使用顺序淘汰空闲资源。持有中的资源可以超过预算。预算按解码器报告的载荷计，Shader 使用两个模块的总字节数估计权重，选择时只读元数据。GPU 资源由渲染后端根据提交完成进度回收。

[ProjectWatcher](../Tools/AssetBuilder/ProjectWatcher.cs) 在后台合并变动并重建，调用方把发布回调调度到主线程，再调用 `AssetManager.Reload()`。新请求会拿到新版本，旧租约在释放前继续有效。

## 三维资源

PNG 和 JPEG 在构建时解码成 RGBA8。`.meta` 的 `Srgb` 控制颜色转换，`GenerateMips` 控制是否在导入时生成到 1×1 的完整 Mip 链。线性贴图关闭 Srgb。Player 只需要 [GraphicsData](GraphicsData.cs) 中的二进制读取逻辑。

静态 glTF 2.0 的 `.gltf` 和 `.glb` 支持工程内相对路径、内嵌 base64 和 GLB 二进制块。导入器展开默认场景的节点变换，按三角形图元生成子网格。保留位置、法线、第一套 UV、基础色、基础色贴图和采样器，缺少法线时按面面积计算顶点法线。外部纹理按 GUID 共享，内嵌图像在同一模型中复用。支持无索引和 8、16、32 位索引。只使用基础色通道，暂不处理动画、透明混合和完整 PBR。蒙皮、变形目标、稀疏访问器与必需扩展会被拒绝。
