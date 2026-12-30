# NVIDIA DLSS Super Resolution

这是 Windows x64 的可选功能。默认构建只使用本地已准备好的文件。没有 SDK 时，Editor 和 Player 仍然可以运行海岬。

先阅读 [NVIDIA RTX SDK 许可](https://github.com/NVIDIA/DLSS/blob/9981c6350dc58c0ce21f024fd65e31e851c31689/LICENSE.txt)。在装有 Visual Studio C++ x64 工具链、CMake、Vulkan SDK 和兼容 NVIDIA 驱动的环境中，从仓库根目录运行以下命令。

```powershell
.\Tools\Dlss\Build.ps1
dotnet build Toy3D.slnx -c Release
dotnet run --project testcase/Rendering -c Release --no-build -- --dlss
```

[脚本](Build.ps1)从 [NVIDIA 官方 SDK 的固定版本](https://github.com/NVIDIA/DLSS/tree/9981c6350dc58c0ce21f024fd65e31e851c31689)获取头文件、静态库与发布运行库，核对 SHA-256 和 NVIDIA 的数字签名，通过 CMake 构建 [Vulkan 接口](Bridge.cpp)。文件放在 `Runtime/obj/NGX`，构建应用时复制两份 DLL。仓库不存放 SDK 文件，发布应用需单独考虑 SDK 许可和运行库部署。

在海岬的 **Film → Reconstruction** 选择 DLSS。默认 Scale 为 0.67。NGX 接收未做色调映射的 HDR 颜色、深度、低分辨率运动矢量、抖动和帧间隔。切换相机、场景或分辨率时会更新历史状态。控制台的 `[DLSS] NGX Super Resolution created and evaluated.` 表示创建与执行成功。`--dlss` 会强制检查这一点，回退到 TAAU 时该测试失败。可临时设置环境变量 `TOY3D_NGX_LOG=1` 查看 SDK 诊断，分享日志前注意隐藏本机路径。

**Frame Generation** 使用 Toy3D 的运动矢量和两帧 HDR 历史计算中间帧。这里没有集成 NVIDIA DLSS-G 或多帧生成。
