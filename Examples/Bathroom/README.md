# Contemporary Bathroom

![Toy3D Player 在 RTX 4080 上渲染的 1024×1024 画面](Preview.png)

## 启动

在仓库根目录执行，使用 .NET 11 SDK 和支持 Vulkan 1.4 的 `glslc`。打开 Editor 会自动构建本地 `Library`，进入主相机的 Game 视图。

```powershell
$scene = (Resolve-Path Examples/Bathroom).Path
dotnet run --project Editor -c Release -- --project $scene
```

独立预览可以直接构建资源并启动 Player。

```powershell
$scene = (Resolve-Path Examples/Bathroom).Path
dotnet run --project Tools/AssetBuilder -c Release -- $scene
dotnet run -c Release -- --project $scene
```

Visual Studio 可选择 **Toy3D.Editor (Bathroom RT)**。资源已经构建时，也可以直接启动 **Toy3D (Bathroom RT)**。主相机锁定 1:1 画幅，非方形窗口会留边。等待右下角达到 **RT · 1024 spp** 查看收敛画面。硬件和驱动需要支持 [Vulkan 光线查询配置](../../resources/vulkan-profiles.json)。如果显示 **RT unavailable**，当前环境只能查看前向预览，无法复现参考光照。

## 怎么看

- 在 **Game** 观察镜内的百叶窗与身后的墙纸、玻璃灯泡的透射、木柜涂层高光和瓷砖的反射。室内照明来自窗外的矩形发光面，五金、浴缸和地面使用不同材质。
- 切换 **Scene** 调整视角，回到 **Game** 恢复参考构图。在 Hierarchy 选中物体可以修改材质、粗糙度、折射率与贴图。法线、高度和遮罩贴图使用线性数据。
- 清空选择后在 **Scene settings** 的 **Trace View** 查看底色、法线、粗糙度、环境光遮蔽、直接光、间接光或深度。切回 **Beauty** 查看最终合成。修改视角、光源或材质会重新采样。
- 原图使用针孔相机、清澈空气和 Filmic 曲线。默认关闭景深、雾和泛光。可以调高主相机的 **Aperture Radius** 并设置 **Focus Distance** 查看景深，或在场景设置中调高 **Fog Density** 和 **Bloom**。这些改动会改变对图结果。

## 对图测试

下载[原作者发布的参考图](https://benedikt-bitterli.me/resources/images/bathroom.png)，从仓库根目录运行。测试先用真实 GPU 完成 1024 次采样，再读取外部 PNG 比较。渲染时仅使用 `Assets` 下的场景、模型和纹理。

```powershell
$reference = Join-Path $env:USERPROFILE 'Documents/Codex/Toy3D-Bathroom-reference.png'
Invoke-WebRequest https://benedikt-bitterli.me/resources/images/bathroom.png -OutFile $reference
dotnet build testcase/Rendering -c Release
dotnet testcase/Rendering/bin/Release/net11.0/Toy3D.RenderingTests.dll --bathroom $reference
dotnet run --project Editor -c Debug -- --project (Resolve-Path Examples/Bathroom).Path --smoke-test
```

测试比较完整的 1024×1024 画面。验收阈值采用 8 位 RGB 通道平均绝对误差小于 4、PSNR 大于 30 dB、亮度 SSIM 大于 0.94。SSIM 使用标准差 1.5 的 11×11 高斯窗口。Player 在 NVIDIA GeForce RTX 4080 上的实测结果为 MAE 2.833/255、PSNR 33.44 dB、SSIM 0.95573。采样序列、金属参数、纹理过滤和降噪的差异会影响局部高光和边缘。

## 来源与转换

Mareck 的 [Contemporary Bathroom](https://www.blendswap.com/blends/view/75302) 由 Benedikt Bitterli 整理成 [Tungsten 渲染场景](https://benedikt-bitterli.me/resources/)，随包附有 [CC0 许可说明](LICENSE.txt)。[原始数据包](https://benedikt-bitterli.me/resources/tungsten/bathroom.zip) 的 SHA-256 为 `EB8BF505F2EA219D55DA6AD317631E3DE9175A64A465FE4D953BFB8CAC3AC394`。

保留原相机位置、朝向、55° 视场、纹理与光源位置。将 855 个网格按材质合并并转换为 GLB，另将发光矩形转换为两个三角形。共 33 个可编辑模型、10 张纹理、592,188 个三角形。使用 [Toy3D 路径追踪器](../../Runtime/Rendering/README.md) 计算光照和多次反射。预览图来自 Player 的 Vulkan 交换链，仅用于本文展示。
