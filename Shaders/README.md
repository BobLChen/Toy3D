# Toy3D 着色器接口

## 设计取舍

| 参考 | 适合 Toy3D 的部分 | 代价和选择 |
| --- | --- | --- |
| [BobLChen/ShaderLab 的 Lex](https://github.com/BobLChen/ShaderLab/blob/master/ShaderLab/Parser/SLParserLex.l)、[Yacc](https://github.com/BobLChen/ShaderLab/blob/master/ShaderLab/Parser/SLParserYacc.y) 和 [GLSL 编译器](https://github.com/BobLChen/ShaderLab/blob/master/ShaderLab/Compiler/GLSLCompiler.cpp) | 语法动作收集属性、Pass 和程序，GLSL 交给专用编译器 | 不引入跨平台语言转换层。保留独立的标准 GLSL 文件，让编辑器和 Vulkan SDK 可以直接打开。 |
| [Unity ShaderLab](https://docs.unity3d.com/cn/6000.0/Manual/SL-Properties.html) | 属性名、显示名、范围和默认值适合向美术暴露 | 只靠属性表不能确定 GPU 端的偏移。编译时核对实际的 uniform 块。 |
| [Unreal 参数绑定](https://dev.epicgames.com/documentation/unreal-engine/API/Runtime/RenderCore/FShaderParameterBindings) 和 [RDG](https://dev.epicgames.com/documentation/en-us/unreal-engine/render-dependency-graph-in-unreal-engine) | 将编译后的参数和资源绑定关联，便于运行时直接使用 | 额外维护一份 C# 参数结构会增加同步成本。用反射生成绑定，仅为实际请求的宏值编译，避免变体组合膨胀。 |
| [Godot 着色器语言](https://docs.godotengine.org/en/4.7/tutorials/shaders/shader_reference/shading_language.html) | uniform 类型和范围提示可以直接生成 Inspector | 添加专属 GLSL 语法会破坏标准工具兼容性。把展示提示留在 `.shader` 中。 |

外部调用者有两种需求。源码工具需要知道作者声明了什么，Player 需要知道本次编译实际保留了什么。前者用 Lex/Yacc，后者用 [SPIRV-Reflect](https://github.com/KhronosGroup/SPIRV-Reflect/blob/main/examples/main_descriptors.cpp) 读取优化后的模块。宏、优化、数组和对齐都会影响二者的对应关系。

用 [SPIR-V 的 OpModuleProcessed](https://registry.khronos.org/SPIR-V/specs/unified1/SPIRV.html#OpModuleProcessed) 在模块内记录 Toy3D 编译信息。每个阶段各带一份完整接口，多占少量空间，换来独立读取和跨阶段一致性检查。打包必须在最后进行，之后剥离调试指令会删除接口。运行时按 [Vulkan 管线布局规则](https://docs.vulkan.org/spec/latest/chapters/descriptorsets.html) 合并跨阶段绑定并创建布局。

## 写一个着色器

从 [triangle.shader](../resources/triangle.shader) 开始。每个 `resources/*.shader` 定义一个具名图形 Pass，按顺序指定一个顶点和一个片元阶段。路径只允许同目录的普通 `.vert`、`.frag` 文件。两个入口都是 `main`。构建输出以声明文件的主名命名，例如 `triangle.vert.spv` 和 `triangle.frag.spv`。

```text
Shader "Toy3D/Triangle"
{
    Properties {
        tint ("Tint", Color) = (1, 1, 1, 1)
        exposure ("Exposure", Range(0, 4)) = 1
        saturation ("Saturation", Range(0, 2)) = 1
    }
    Defines { CLAMP_OUTPUT = 1 }
    Pass "Forward" { Vertex "triangle.vert" Fragment "triangle.frag" }
}
```

`Properties` 和 `Defines` 均可省略。宏名区分大小写，值为 32 位有符号整数。工具拒绝重复名称、未声明的覆盖项、越界默认值和不匹配的材质字段。属性名对应一个名为 `material` 的 uniform 块实例中的同名成员，参见 [triangle.frag](../resources/triangle.frag)。类型映射如下。

| 声明 | GLSL | 默认值 |
| --- | --- | --- |
| `Float` | `float` | 有限标量 |
| `Range(min, max)` | `float` | 闭区间内的标量 |
| `Int` | `int` | 32 位有符号整数 |
| `Color`、`Vector` | `vec4` | 四个分量，颜色采用 RGBA 顺序 |

在 Editor 的 **Project → resources** 选择文件。Inspector 读取同名 SPIR-V，展示当前构建的默认值、宏、阶段、绑定、字节偏移和顶点输入。**Source** 切到声明源码。面板只读，修改源码后需要重新构建并启动。三角形使用白色 Tint、1 倍 Exposure 和 Saturation。着色器的默认值按反射偏移上传，填充字节和未公开的字段置零。

## 构建及对外 API

使用 .NET 11 SDK 和 Vulkan SDK。将 `glslc` 放在 PATH，测试还使用 `spirv-val`。构建通过 NuGet 获取 [GPLEX 和 GPPG](https://github.com/ernstc/YaccLexTools)，从 [Shader.l](../Tools/ShaderCompiler/Shader.l) 和 [Shader.y](../Tools/ShaderCompiler/Shader.y) 生成 C#，输出留在 `obj/`。编译器和原生反射库只在构建工具中使用。

```powershell
dotnet build Toy3D.slnx -c Release
dotnet run --project testcase/Shaders -c Release
dotnet run --project Tools/ShaderCompiler -c Release -- resources/triangle.shader Runtime/obj/variants/unclamped -DCLAMP_OUTPUT=0
```

工具项目可以引用 [Toy3D.ShaderCompiler](../Tools/ShaderCompiler/Toy3D.ShaderCompiler.csproj)。直接解析 GLSL 返回源码中写出的宏、函数、变量、layout 限定符和块成员。选择宏变体后，编译器先用 `glslc -E` 选出活动分支，再解析接口。函数体内检查分隔符嵌套，表达式语义、类型检查和优化由 `glslc` 负责。

```csharp
using Toy3D.Shaders.Compiler;

var definition = ShaderParser.ParseShader(File.ReadAllText("resources/triangle.shader"));
var declarations = ShaderParser.ParseGlsl(File.ReadAllText("resources/triangle.frag"));
var shader = new ShaderCompiler().Compile("resources/triangle.shader",
    new Dictionary<string, int> { ["CLAMP_OUTPUT"] = 0 });
var active = shader.Fragment.Source.Declarations;
var bindings = shader.Interface.Bindings;
var fragmentBytes = shader.Fragment.Spirv;
```

在 Player 中读取着色器只需 [Toy3D.Shaders](Toy3D.Shaders.csproj)，创建布局使用 Runtime。单个模块可用 `SpirvShader.Load(path).Interface` 读取完整接口。创建图形管线前用 `ShaderProgram.Load` 检查两个阶段属于同一个变体。以下片段中的 Vulkan 对象由调用方提供。

```csharp
using Toy3D.Shaders;
using Toy3D.Vulkan;

var program = ShaderProgram.Load("resources/triangle.vert.spv", "resources/triangle.frag.spv");
var metadata = program.Interface;
var defaults = metadata.CreateMaterialDefaults();
using var layout = new VulkanShaderLayout(vk, physicalDevice, device, metadata);
// layout.Sets[set] 用于分配描述符集，layout.Pipeline 用于创建管线和录制命令。
```

[TriangleRenderer](../Runtime/TriangleRenderer.cs) 负责实际的顶点流、材质资源和每次绘制的数据。布局生成器会合并兼容的跨阶段绑定、保留静态描述符数组长度、为空缺的 set 创建空布局，并根据阶段和偏移生成推送常量范围。宿主仍需为每个实际资源提供缓冲区、纹理或采样器。三角形的宿主接口只接受位置、颜色、一个材质 UBO 和三个 `vec2` 的绘制常量。

## 格式和边界

- 目标为 Vulkan 1.4、SPIR-V 1.6，小端序。`Toy3D/1 ` 后跟 64 个十六进制字符的 SHA-256 和 UTF-8 JSON。JSON 中含声明、实际宏值、各阶段的输入输出、描述符、常量范围、块字段与原模块摘要。摘要用于发现文件损坏和混用，不能证明文件来源。只加载可信构建产物。
- 一个模块最多 16 MB，单条接口字符串最多 65535 字节。每个阶段的源码和预处理输出各限 1 MB。当前不解析外部 `#include`。调试指令保留供反射使用，可能包含预处理过的 GLSL。
- 当前的 GLSL 接口语法面向 Vulkan 图形阶段的常规声明。跨阶段 I/O 支持按 location 匹配的标量和向量。描述符集编号支持 0 到 31，实际还受物理设备限制。运行时长度的描述符数组需要额外的容量策略，当前拒绝。暴露的属性须保留在优化后的材质块内。
- [测试](../testcase/Shaders/Program.cs) 使用真实编译器和验证器，覆盖两种宏变体、稀疏 set、共享绑定、描述符数组、非零推送偏移、材质对齐、损坏数据和阶段不匹配。
