# Windward Headland · 海岬灯塔

![RTX 4080 上的 1600×900 Player 实机画面，日落、光追阴影与 FFT 海面](Preview.png)

这是 Toy3D 的程序化室外场景。海岬、灯塔、松林、浪花和天气都由运行时生成。上图截自 Vulkan 交换链，下图来自同一相机的 GPU 离屏读回。渲染器不读取预览图。

| 阵雨 | 冬雪 | 夜航 |
| --- | --- | --- |
| [![阵雨](Squall.png)](Squall.png) | [![冬雪](Winter.png)](Winter.png) | [![夜航](Night.png)](Night.png) |

## 打开场景

在仓库根目录使用 .NET 11 SDK、支持 Vulkan 1.4 的驱动和 PATH 中的 `glslc`。Visual Studio 可选 **Toy3D.Editor (Headland)**。Editor 会构建资源并进入主相机的 Game 视图。点击 Play，观察风吹草叶、海浪、烟雾和火星。

```powershell
$scene = (Resolve-Path Examples/Headland).Path
dotnet run --project Editor -c Release -- --project $scene
```

独立 Player 可选 **Toy3D (Headland)**。首次运行前先在 Editor 打开一次，或者执行以下命令。

```powershell
$scene = (Resolve-Path Examples/Headland).Path
dotnet run --project Tools/AssetBuilder -c Release -- $scene
dotnet run -c Release -- --project $scene
```

### 在 Player 里比较

| 按键 | 用法 |
| --- | --- |
| W A S D、Q E、方向键 | 前后左右、下降上升、转动视角。按左 Shift 加速，Home 回到主机位。在海上按 Q 可以下潜 |
| F5、F6 | 切换晴、雨、雪，每次调时 3 小时。夜间可以观察旋转灯束 |
| F7、F8、G | 轮换 PCF、PCSS、VSM、光追阴影，轮换 Off、SSAO、HBAO、GTAO、RTAO，切换光追间接光 |
| F9 | 轮换美术画面、底色、法线、粗糙度、深度、运动矢量、Hi-Z、阴影级联、遮蔽、间接光、反射、虚拟纹理页 |
| F10、F11 | 选择 Native、TAA、TAAU 或 DLSS，开关 Toy3D 运动补偿插帧 |
| F12 | 暂停或恢复海浪与粒子等世界动画。仍可移动相机 |
| F1 至 F4 | 切换原有四种缓冲区分配策略。切换时会重建相关资源 |

### 在 Editor 里调参

选中 **Windward Headland**，在 **Rendering** 中切换功能并点击对应的 **Debug** 查看诊断图。各视图颜色和回退行为见[渲染功能检查](../../Runtime/Rendering/README.md#渲染功能检查)。

| 层级节点 | Inspector 参数 |
| --- | --- |
| Overlook | 调景深的光圈半径和对焦距离。在 Game 看主相机效果，Scene 可独立导航 |
| Windward Headland | 切换调试视图、种子、PVS、Hi-Z 遮挡、Mesh Shader、VRS、草地与树木 |
| Sun & Weather | 调时刻、方位、雾、云量、天气和强度。Day Length Seconds 设为 120 后进入 Play，两分钟走完昼夜 |
| Lighting | 设置阴影、遮蔽算法，开关 IBL、SSR、SSGI 和光追 GI |
| Atlantic | 独立开关 FFT、Gerstner 波，控制水位、波幅和泡沫 |
| Wind & Spray | 控制风、浪花、火星拖尾、烟囱流体、热扰动和建筑溶解 |
| Film | 控制抗锯齿、分辨率比例、插帧、曝光、泛光、镜头光晕、色差、暗角、运动模糊、胶片颗粒、锐化、抖动、描边与颜色 LUT |

默认启用近场光追阴影、GTAO、TAA 和海洋两种波形。缺少光线查询时，阴影和 RTAO 请求分别回退到 PCSS 和 GTAO，光追 GI 跳过。Mesh Shader 不可用时由普通顶点着色器生成同样的草叶，缺少 VRS 时远树使用原始着色率。Windows x64 可按 [DLSS 安装说明](../../Tools/Dlss/README.md)准备可选组件。插帧是 Toy3D 的实现，独立于 NVIDIA 超分辨率。

## 验证

```powershell
dotnet run --project testcase/Rendering -c Release -- --headland
$gallery = Join-Path $env:USERPROFILE ("Documents/Codex/Toy3D-Gallery-" + [guid]::NewGuid())
dotnet run --project testcase/Rendering -c Release -- --gallery $gallery
dotnet run --project Editor -c Debug -- --project (Resolve-Path Examples/Headland).Path --smoke-test
```

[测试代码](../../testcase/Rendering/CoastCases.cs)在固定机位做 GPU 回读，检查分页、剔除、调试视图、算法切换、硬件查询、相机移动、时域放大、插帧、海面上下和新增场景物体。`--gallery` 以 960×540 各画 32 帧，启用 RTAO 和光追间接光，按场景的固定起始时间导出三张 PNG。为避免覆盖，使用新的输出目录。

[技术实现与限制](../../Runtime/Rendering/README.md#海岬渲染路径) · [室内光追参考场景与对图测试](../Bathroom/README.md)
