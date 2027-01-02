# Toy3D 着色器接口

## 设计取舍

| 参考 | 适合 Toy3D 的部分 | 代价和选择 |
| --- | --- | --- |
| [BobLChen/ShaderLab 的 Lex](https://github.com/BobLChen/ShaderLab/blob/master/ShaderLab/Parser/SLParserLex.l)、[Yacc](https://github.com/BobLChen/ShaderLab/blob/master/ShaderLab/Parser/SLParserYacc.y) 和 [GLSL 编译器](https://github.com/BobLChen/ShaderLab/blob/master/ShaderLab/Compiler/GLSLCompiler.cpp) | 语法动作收集属性、Pass 和程序，GLSL 交给专用编译器 | 不引入跨平台语言转换层。把标准 GLSL 写进同一份 `.shader`，共享代码用 `#include` 引入。 |
| [Unity ShaderLab](https://docs.unity3d.com/cn/6000.0/Manual/SL-Properties.html) | 属性名、显示名、范围和默认值适合向美术暴露 | 只靠属性表不能确定 GPU 端的偏移。编译时核对实际的 uniform 块。 |
| [Unreal 参数绑定](https://dev.epicgames.com/documentation/unreal-engine/API/Runtime/RenderCore/FShaderParameterBindings) 和 [RDG](https://dev.epicgames.com/documentation/en-us/unreal-engine/render-dependency-graph-in-unreal-engine) | 将编译后的参数和资源绑定关联，便于运行时直接使用 | 额外维护一份 C# 参数结构会增加同步成本。构建时反射每一种活动接口，运行时按需读取。 |
| [Godot 着色器语言](https://docs.godotengine.org/en/4.7/tutorials/shaders/shader_reference/shading_language.html) | uniform 类型和范围提示可以直接生成 Inspector | 添加专属 GLSL 语法会破坏标准工具兼容性。把展示提示留在 `.shader` 中。 |

外部调用者有两种需求。源码工具需要知道作者声明了什么，Player 需要知道本次编译实际保留了什么。前者用 Lex/Yacc，后者用 [SPIRV-Reflect](https://github.com/KhronosGroup/SPIRV-Reflect/blob/main/examples/main_descriptors.cpp) 读取优化后的模块。宏、优化、数组和对齐都会影响二者的对应关系。

用 [SPIR-V 的 OpModuleProcessed](https://registry.khronos.org/SPIR-V/specs/unified1/SPIRV.html#OpModuleProcessed) 在模块内记录 Toy3D 编译信息。默认组合的两个阶段各带一份完整接口，多占少量空间，换来独立读取和跨阶段一致性检查。打包必须在最后进行，之后剥离调试指令会删除接口。运行时按 [Vulkan 管线布局规则](https://docs.vulkan.org/spec/latest/chapters/descriptorsets.html) 合并跨阶段绑定并创建布局。

## 编写单文件着色器

[triangle.shader](../resources/triangle.shader) 包含完整的三角形示例。下面的最小示例用一个宏切换整套属性和绑定，另一个宏控制颜色。编译器会生成四个组合。

```glsl
Shader "Example/Tint"
{
    #pragma multi_compile _ USE_TINT
    #pragma shader_feature INVERT

#ifdef USE_TINT
    Properties { tint ("Tint", Color) = (1, 1, 1, 1) }
#endif
    Pass "Forward"
    {
        Vertex
        {
            layout(location = 0) in vec2 position;
            void main() { gl_Position = vec4(position, 0.0, 1.0); }
        }
        Fragment
        {
            layout(location = 0) out vec4 outputColor;
#ifdef USE_TINT
            layout(set = 0, binding = 0, std140) uniform Material { vec4 tint; } material;
#endif
            void main()
            {
                vec3 color = vec3(0.1, 0.4, 0.9);
#ifdef USE_TINT
                color *= material.tint.rgb;
#endif
#ifdef INVERT
                color = 1.0 - color;
#endif
                outputColor = vec4(color, 1.0);
            }
        }
    }
}
```

- 每条 `#pragma multi_compile` 或 `#pragma shader_feature` 声明一组互斥关键字。不同组之间取笛卡尔积。关键字区分大小写，启用时定义为 1，未启用时保持未定义。每组可用 `_` 或 `__` 表示全关。单关键字的 `#pragma shader_feature INVERT` 等价于 `#pragma shader_feature _ INVERT`。多个关键字时要显式写出空选项。普通常量仍使用 GLSL `#define`。
- Toy3D 采用 [Unity 的关键字声明规则](https://docs.unity3d.com/cn/6000.0/Manual/SL-MultipleProgramVariants-declare.html)。当前两个指令都保留全部组合，供运行时自由切换，未按材质使用情况剔除 `shader_feature` 变体。每个着色器最多 1024 个组合，超限会在编译前报错。关键字名不能跨组重用。
- 关键字指令独占一行，作用于整份着色器。编译器在处理条件分支前收集所有声明，所以可在 Pass 中声明关键字，在前面的 Properties 里使用。
- 编译器按组合预处理整个正文，再解析活动分支。可以用 `#if`、`#elif`、`#else` 包住属性、资源声明、函数、阶段或整个 Pass。每个组合最终须有一个具名 Pass，顺序为 `Vertex { ... }` 和 `Fragment { ... }`，入口均为 `main`。编译器统一添加 `#version 460`。两个阶段共享正文中的预处理宏，需要限制作用域时使用 `#undef`。
- 在需要共享代码的位置单独写一行 `#include "common/color.glsl"`。编译器相对当前文件展开同目录及子目录的 `.glsl` 和 `.inc`，随后处理条件编译。所有被引用的文件都须存在。禁止绝对路径、向上跳转、链接和循环包含。包含栈至多 32 层，展开前所有输入累计至多 1 MB。构建会跟踪这些文件的修改。
- `Properties` 可省略。声明的属性须对应活动的 `material` uniform 块中的同名字段。运行时按反射偏移写入默认值，填充字节及未公开字段置零。

| 声明 | GLSL | 默认值 |
| --- | --- | --- |
| `Float` | `float` | 有限标量 |
| `Range(min, max)` | `float` | 闭区间内的标量 |
| `Int` | `int` | 32 位有符号整数 |
| `Color`、`Vector` | `vec4` | 四个分量，颜色采用 RGBA 顺序 |

## 构建和切换

使用 .NET 11 SDK 和 Vulkan SDK。将 `glslc` 放在 PATH，测试还使用 `spirv-val`。构建通过 NuGet 获取 [GPLEX 和 GPPG](https://github.com/ernstc/YaccLexTools)，从 [Shader.l](../Tools/ShaderCompiler/Shader.l) 和 [Shader.y](../Tools/ShaderCompiler/Shader.y) 生成 C#。编译器和原生反射库仅供构建工具使用。

```powershell
dotnet build Toy3D.slnx -c Release
dotnet run --project testcase/Shaders -c Release
dotnet run --project testcase/Shaders -c Release -- --incremental
dotnet run --project testcase/Shaders -c Debug -- --gpu
dotnet run --project Tools/ShaderCompiler -c Release -- resources/triangle.shader Runtime/obj/variants
dotnet run -c Release -- -DGRAYSCALE -DUNCLAMPED
```

MSBuild 按 `.shader` 检查展开后的源码、引擎编译工具源码和 `glslc` 可执行文件的内容。构建时会校验两个默认阶段的 SPIR-V 和变体归档，缺失或损坏时只重编对应着色器。嵌套 `#include` 内容变化会触发依赖它的着色器重新编译。单独更新 Git 版本号或文件时间戳可复用已有产物。Runtime 的 `coast/*.comp.glsl` 和 `coast/*.mesh.glsl` 也逐文件检查依赖，使用与 `.shader` 相同的本地 `#include` 规则。验证信息存放在 `obj` 的 `resources` 目录下，扩展名为 `.inputs`，不随程序发布。

构建工具的 `-DKEYWORD` 选择默认组合，可重复指定不同组的关键字。Player 的同名选项从已编译的组合中选择，放在可选的 `--allocator` 后、`--profile-frames` 前。按 **V** 循环切换。Editor 在 **Project → resources → triangle.shader → Keywords** 中选择，**Reset scene** 恢复默认值。Inspector 会同步显示所选组合的属性、材质字段、阶段和实际绑定。修改源码后需重新构建。

## 对外 API

工具项目可以引用 [Toy3D.ShaderCompiler](../Tools/ShaderCompiler/Toy3D.ShaderCompiler.csproj)。`ShaderParser.ParseGlsl` 用于查看 GLSL 声明，`ShaderParser.ParseShader` 解析不依赖文件包含的着色器文本。有包含文件时使用下列基于路径的 API。

```csharp
using Toy3D.Shaders.Compiler;

var compiler = new ShaderCompiler();
var stats = compiler.CompileVariants("resources/triangle.shader", "Runtime/obj/variants");
var preview = compiler.Compile("resources/triangle.shader", ["GRAYSCALE"]);
var declarations = preview.Fragment.Source.Declarations;
var bindings = preview.Interface.Bindings;
```

程序运行时只需 [Toy3D.Shaders](Toy3D.Shaders.csproj) 和构建产物。使用无扩展名的资源路径和关键字列表选择组合。省略列表时读取构建默认组合。显式传入列表时，未选中的组优先使用空选项，必选组使用首项。未知、重复或同组冲突的关键字都会报错。

```csharp
using Toy3D.Shaders;

var stem = Path.Combine(AppContext.BaseDirectory, "resources", "triangle");
var variant = ShaderVariant.Load(stem, ["GRAYSCALE"]);
var layout = variant.Interface;
var defaults = layout.CreateMaterialDefaults();
```

同一布局反复初始化材质时，可以复用缓冲区并调用 `layout.WriteMaterialDefaults(destination)`。`destination` 是长度恰好等于 `layout.Material?.BlockSize ?? 0` 的 `Span<byte>`。写入只影响该切片，填充字节和未公开字段会清零。切换宏组合后应重新核对布局和缓冲区长度。

[TriangleRenderer](../Runtime/TriangleRenderer.cs) 可直接调用 `renderer.SelectVariant(variant)`。它支持位置、颜色、一个材质 UBO 和三个 `vec2` 的绘制常量，这些输入可以按组合省略。其他资源由使用该着色器的宿主提供。[VulkanShaderLayout](../Runtime/Vulkan/VulkanShaderLayout.cs) 按所选组合创建描述符集布局和管线布局，支持稀疏 set、静态数组及按阶段划分的推送常量。

## 存储、内存和校验

- `ShaderCompiler.StageCacheBudgetBytes` 控制一次编译中复用的 GLSL 文本和 SPIR-V 数据预算，默认 16 MB，最多保留 128 个阶段。设为 0 可禁用编译缓存。统计范围不含反射对象、当前编译项和编译器进程。打包器对已写入的代码分块回读核对，缓存逐出不会改变去重结果。
- `triangle.variants` 保存关键字组、定长索引行和去重数据。根据指令和组内关键字的声明顺序计算混合进制索引。每行的六个偏移分别指向 Pass 名、属性表、顶点与片元布局、顶点与片元代码记录。每类记录按 SHA-256 查找并逐字节核对，两个代码不同的阶段可共享布局，字段名不同的布局也可共享可执行代码。统计中的字节数仅计可执行 SPIR-V。
- `triangle.vert.spv` 和 `triangle.frag.spv` 保存默认组合的两个标准模块，包含可独立读取的接口。使用 `SpirvShader.Load` 读取单个文件，用 `ShaderProgram.Load` 核对默认配对。变体索引复用这两个模块的代码，并在读取时跳过内嵌的默认接口。其余独有代码直接存放在 `.variants` 中。发布时应将三份产物一起部署。
- 同一输出名一次只允许一个发布者。编译器先写临时文件，依次替换默认模块，最后替换归档。替换失败时尝试恢复已替换的模块，回滚失败会报告错误并保留备份。原子替换的范围是单个文件，跨三个文件的断电恢复和并发读取隔离需要上层处理。
- [ShaderVariant.Load](ShaderVariant.cs) 只读取关键字组、一行索引和所引用的元数据。创建管线时通过 `ReadVertex`、`ReadFragment` 填充调用方提供的精确大小的 `Span<uint>`。Runtime 在 Vulkan 调用返回后释放临时内存，不保留字节码或文件句柄。切换或隐藏时，在上一帧的 fence 完成后释放旧管线、布局、描述符池及材质分配。
- 目标为 Vulkan 1.4、SPIR-V 1.6，小端序。单个模块最多 16 MB，单项元数据最多 65535 字节。摘要用于发现损坏和混用，不能证明来源。只加载可信构建产物。
- [着色器测试](../testcase/README.md#运行着色器测试) 覆盖关键字组合、条件 Pass、独立去重、按需读取、损坏文件、包含路径、稀疏 set、共享绑定、描述符数组、非零推送偏移、材质对齐和阶段匹配。加上 `--gpu` 可验证三角形六种组合的浮点像素结果、管线重建和材质释放。
