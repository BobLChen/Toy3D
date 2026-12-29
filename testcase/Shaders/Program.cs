using System.Diagnostics;
using Silk.NET.Vulkan;
using Toy3D.Shaders;
using Toy3D.Shaders.Compiler;

const string manifest = """
    Shader "Test/Interface"
    {
        Properties {
            tint ("颜色", Color) = (1, .5, 0, 1)
            mode ("Mode", Int) = 16777217
            gain ("Gain", Range(-2, 2)) = -1.25e-1
            weights ("Weights", Vector) = (1, 2, 3, 4)
            cutoff ("Cutoff", Float) = 0.3
        }
        Defines { USE_MAPS = 1 }
        Pass "Main" { Vertex "test.vert" Fragment "test.frag" }
    }
    """;
const string common = """
    #version 450
    layout(std140, set = 2, binding = 4) uniform Params {
        vec4 tint;
        int mode;
        float gain;
        vec4 weights;
        float cutoff;
    } material;
    layout(push_constant) uniform Push { layout(offset=16) vec4 scale; } pc;

    """;
const string vertex = common + """
    layout(location=0) out vec2 uv;
    void main() {
        uv = material.weights.xy;
        gl_Position = material.tint * pc.scale;
    }
    """;
const string fragment = common + """
    layout(location=0) in vec2 uv;
    layout(location=0) out vec4 outputColor;
    #if USE_MAPS
    layout(set=2, binding=9) uniform sampler2D maps[3];
    #endif
    void main() {
        vec4 c = material.tint * pc.scale * material.gain;
    #if USE_MAPS
        c *= texture(maps[1], uv);
    #endif
        outputColor = c;
    }
    """;

var checks = 0;
var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
    "Documents", "Codex", $"Toy3D-Shaders-{Guid.NewGuid():N}");
Directory.CreateDirectory(root);
Console.WriteLine($"Test inputs: {root}");
var source = Path.Combine(root, "test.shader");
var vert = Path.Combine(root, "test.vert");
var frag = Path.Combine(root, "test.frag");
var vs = vert + ".spv";
var fs = frag + ".spv";
try
{
    var definition = ShaderParser.ParseShader("/* GLSL */ " + manifest);
    Check(definition.Properties is [{ Label: "颜色" }, _, { Minimum: -2, Maximum: 2 }, _, _], "property types and labels");
    Check(definition.Defines["USE_MAPS"] == 1 && definition.Pass == "Main", "pass and defines");
    var glsl = ShaderParser.ParseGlsl("#define COUNT 3\n// fixture\n" + fragment);
    Check(glsl.Defines["COUNT"] == "3", "GLSL define");
    Check(glsl.Declarations.Single(d => d.Name == "maps") is { Type: "sampler2D", Array: "[3]" } sampler &&
        sampler.Layout["binding"] == "9" && sampler.Layout["set"] == "2", "GLSL descriptor declaration");
    Check(glsl.Declarations.Single(d => d.Name == "pc").Layout.ContainsKey("push_constant") &&
        glsl.Declarations.Single(d => d.Name == "material").Members.Length == 5, "GLSL blocks");
    Check(glsl.Declarations.Any(d => d is { Name: "main", Storage: "function" }), "GLSL function");
    var block = ShaderParser.ParseGlsl("precision highp float; layout(binding=(BASE+1)) uniform Block { vec2 a, b[N+2]; } u;");
    Check(block.Declarations is [{ Members: [{ Name: "a" }, { Name: "b", Array: "[N+2]" }] }] &&
        block.Declarations[0].Layout["binding"] == "(BASE+1)", "precision, expressions and grouped fields");
    Reject(() => ShaderParser.ParseShader(manifest.Replace("Range(-2, 2)", "Range(1, 2)")), "out of range");
    Reject(() => ShaderParser.ParseShader(manifest.Replace("gain (", "mode (")), "duplicate property");
    Reject(() => ShaderParser.ParseShader(manifest.Replace("USE_MAPS = 1", "USE_MAPS = 1 USE_MAPS = 0")), "duplicate macro");
    Reject(() => ShaderParser.ParseShader(manifest.Replace("Color", "BadType")), "invalid type");
    Reject(() => ShaderParser.ParseShader(manifest.Replace("(1, .5, 0, 1)", "(1, 1, 1)")), "component count");
    Reject(() => ShaderParser.ParseShader(manifest.Replace("16777217", "2147483648")), "integer overflow");
    Reject(() => ShaderParser.ParseShader(manifest.Replace("0.3", "1e500")), "non-finite float");
    Reject(() => ShaderParser.ParseShader(manifest[..^1]), "unterminated manifest");
    Reject(() => ShaderParser.ParseGlsl("layout(location=0) in vec3 p"), "missing statement terminator");
    Reject(() => ShaderParser.ParseGlsl("void main() { /*"), "unterminated comment");

    File.WriteAllText(vert, vertex);
    File.WriteAllText(frag, fragment);
    var compiler = new ShaderCompiler();
    File.WriteAllText(source, manifest.Replace("test.vert", "../test.vert"));
    Reject(() => compiler.Compile(source), "path traversal");
    File.WriteAllText(source, manifest);
    Reject(() => compiler.Compile(source, new Dictionary<string, int> { ["UNKNOWN"] = 2 }), "undeclared macro");
    File.WriteAllText(vert, vertex + "\n# /* skip */ include \"outside.glsl\"");
    Reject(() => compiler.Compile(source), "external include");
    File.WriteAllText(vert, vertex);
    var enabled = compiler.Compile(source);
    var disabled = compiler.Compile(source, new Dictionary<string, int> { ["USE_MAPS"] = 0 });
    Check(enabled.Fragment.Source.Declarations.Any(d => d.Name == "maps") &&
        !disabled.Fragment.Source.Declarations.Any(d => d.Name == "maps"), "active GLSL branches");
    Check(disabled.Interface.Definition.Defines["USE_MAPS"] == 0 && disabled.Interface.Bindings.Length == 1,
        "macro removes descriptor");
    File.Delete(source);
    File.Delete(vert);
    File.Delete(frag);
    File.WriteAllBytes(vs, enabled.Vertex.Spirv);
    File.WriteAllBytes(fs, enabled.Fragment.Spirv);
    Validate(vs);
    Validate(fs);

    var layout = ShaderProgram.Load(vs, fs).Interface;
    const ShaderStageFlags both = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;
    Check(layout.SetCount == 3 && layout.Bindings is
        [{ Set: 2, Binding: 4, Stages: both }, { Set: 2, Binding: 9, Type: DescriptorType.CombinedImageSampler, Count: 3 }],
        "sparse sets, shared stages and descriptor array");
    Check(layout.PushConstants is [{ Offset: 16, Size: 16, Stages: both }], "merged nonzero push constant range");
    var data = layout.CreateMaterialDefaults();
    Check(data.Length == 64 && BitConverter.ToSingle(data, 4) == 0.5f && BitConverter.ToInt32(data, 16) == 16777217 &&
        BitConverter.ToSingle(data, 20) == -0.125f && BitConverter.ToSingle(data, 44) == 4 &&
        BitConverter.ToSingle(data, 48) == 0.3f && data[24..32].All(b => b == 0), "padded std140 defaults");
    Check(SpirvShader.Load(fs).Interface.Definition.Properties[0].Label == "颜色", "standalone SPIR-V property metadata");
    var conflict = layout.Fragment with { Bindings = [layout.Fragment.Bindings[0] with { Count = 3 }] };
    Reject(() => new ShaderInterface(definition, layout.Vertex, conflict), "descriptor conflict");
    var mismatch = layout.Fragment with { Inputs = [new("missing", 2, Format.R32Sfloat)] };
    Reject(() => new ShaderInterface(definition, layout.Vertex, mismatch), "interstage location mismatch");
    Reject(() => new ShaderInterface(definition with { Properties = [new("missing", "Gain", PropertyKind.Float, [1])] },
        layout.Vertex, layout.Fragment), "unbound property");
    Reject(() => ShaderProgram.Load(fs, vs), "swapped stages");
    File.WriteAllBytes(fs, disabled.Fragment.Spirv);
    Reject(() => ShaderProgram.Load(vs, fs), "mixed variants");

    var bytes = enabled.Vertex.Spirv;
    Reject(() => SpirvShader.Read(bytes.AsSpan(0, bytes.Length - 1)), "truncated word");
    var damaged = bytes.ToArray();
    damaged[0] ^= 1;
    Reject(() => SpirvShader.Read(damaged), "bad magic");
    damaged = bytes.ToArray();
    damaged[22] = damaged[23] = 0;
    Reject(() => SpirvShader.Read(damaged), "zero-length instruction");
    damaged = bytes.ToArray();
    damaged[damaged.AsSpan().IndexOf("Toy3D/1 "u8)] ^= 1;
    Reject(() => SpirvShader.Read(damaged), "missing record");
    damaged = bytes.ToArray();
    damaged[damaged.AsSpan().IndexOf("Test/Interface"u8)] ^= 1;
    Reject(() => SpirvShader.Read(damaged), "damaged metadata");
    damaged = bytes.ToArray();
    damaged[^4] ^= 1;
    Reject(() => SpirvShader.Read(damaged), "damaged shader code");

    var resources = Path.Combine(AppContext.BaseDirectory, "resources");
    var triangle = ShaderProgram.Load(Path.Combine(resources, "triangle.vert.spv"), Path.Combine(resources, "triangle.frag.spv"));
    Check(triangle.Interface.Vertex.Inputs is [{ Format: Format.R32G32Sfloat }, { Format: Format.R32G32B32Sfloat }] &&
        triangle.Interface.Material is { BlockSize: 32 } && triangle.Interface.PushConstants is [{ Size: 24 }],
        "MSBuild triangle and host ABI");
    Console.WriteLine($"PASS · {checks} shader checks");
}
finally
{
    foreach (var file in new[] { source, vert, frag, vs, fs }) File.Delete(file);
    Directory.Delete(root);
}

void Check(bool success, string name)
{
    if (!success) throw new InvalidDataException("Failed: " + name);
    checks++;
}

void Reject(Action invalid, string name)
{
    try { invalid(); }
    catch (InvalidDataException) { checks++; return; }
    throw new InvalidOperationException("Accepted: " + name);
}

void Validate(string path)
{
    using var tool = Process.Start(new ProcessStartInfo("spirv-val")
    {
        UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "--target-env", "vulkan1.4", path },
    })!;
    tool.WaitForExit();
    Check(tool.ExitCode == 0, Path.GetFileName(path));
}
