using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Silk.NET.Vulkan;
using Toy3D.Shaders;
using Toy3D.Shaders.Compiler;

const string manifest = """
    Shader "Test/Interface"
    {
        Defines { USE_MAPS = 1 }
        Properties {
            tint ("颜色", Color) = (1, .5, 0, 1)
            mode ("Mode", Int) = 16777217
            gain ("Gain", Range(-2, 2)) = -1.25e-1
            weights ("Weights", Vector) = (1, 2, 3, 4)
            cutoff ("Cutoff", Float) = 0.3
        }
        Pass "Main" {
            Vertex {
                #include "shared.glsl"
                layout(location=0) out vec2 uv;
                void main() {
                    uv = material.weights.xy;
                    gl_Position = material.tint * pc.scale;
                }
            }
            Fragment {
                #include "shared.glsl"
                #include "shade.inc"
            }
        }
    }
    """;
const string common = """
    layout(std140, set = 2, binding = 4) uniform Params {
        vec4 tint;
        int mode;
        float gain;
        vec4 weights;
        float cutoff;
    } material;
    layout(push_constant) uniform Push { layout(offset=16) vec4 scale; } pc;

    """;
const string fragment = """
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
var stem = Path.Combine(root, "test");
var shared = Path.Combine(root, "shared.glsl");
var shade = Path.Combine(root, "shade.inc");
var vs = stem + ".vert.spv";
var fs = stem + ".frag.spv";
var archive = stem + ".variants";
var scratch = Path.Combine(root, "stage.spv");
try
{
    var inline = manifest.Replace("#include \"shared.glsl\"", common).Replace("#include \"shade.inc\"", "void main() {}");
    var definition = ShaderParser.ParseShader("/* GLSL */ " + inline);
    Check(definition.Properties is [{ Label: "颜色" }, _, { Minimum: -2, Maximum: 2 }, _, _], "property types and labels");
    Check(definition.Defines["USE_MAPS"] == 1 && definition.Pass == "Main", "pass and defines");
    var glsl = ShaderParser.ParseGlsl("#define COUNT 3\n// fixture\n" + common + fragment);
    Check(glsl.Defines["COUNT"] == "3", "GLSL define");
    Check(glsl.Declarations.Single(d => d.Name == "maps") is { Type: "sampler2D", Array: "[3]" } sampler &&
        sampler.Layout["binding"] == "9" && sampler.Layout["set"] == "2", "GLSL descriptor declaration");
    Check(glsl.Declarations.Single(d => d.Name == "pc").Layout.ContainsKey("push_constant") &&
        glsl.Declarations.Single(d => d.Name == "material").Members.Length == 5, "GLSL blocks");
    Check(glsl.Declarations.Any(d => d is { Name: "main", Storage: "function" }), "GLSL function");
    var block = ShaderParser.ParseGlsl("precision highp float; layout(binding=(BASE+1)) uniform Block { vec2 a, b[N+2]; } u;");
    Check(block.Declarations is [{ Members: [{ Name: "a" }, { Name: "b", Array: "[N+2]" }] }] &&
        block.Declarations[0].Layout["binding"] == "(BASE+1)", "precision, expressions and grouped fields");
    Reject(() => ShaderParser.ParseShader(inline.Replace("Range(-2, 2)", "Range(1, 2)")), "out of range");
    Reject(() => ShaderParser.ParseShader(inline.Replace("gain (", "mode (")), "duplicate property");
    Reject(() => ShaderParser.ParseShader(inline.Replace("USE_MAPS = 1", "USE_MAPS = 1 USE_MAPS = 0")), "duplicate macro");
    Reject(() => ShaderParser.ParseShader(inline.Replace("Color", "BadType")), "invalid type");
    Reject(() => ShaderParser.ParseShader(inline.Replace("(1, .5, 0, 1)", "(1, 1, 1)")), "component count");
    Reject(() => ShaderParser.ParseShader(inline.Replace("16777217", "2147483648")), "integer overflow");
    Reject(() => ShaderParser.ParseShader(inline.Replace("0.3", "1e500")), "non-finite float");
    Reject(() => ShaderParser.ParseShader(inline[..^1]), "unterminated manifest");
    Reject(() => ShaderParser.ParseGlsl("layout(location=0) in vec3 p"), "missing statement terminator");
    Reject(() => ShaderParser.ParseGlsl("void main() { /*"), "unterminated comment");

    foreach (string invalid in new[] { "[]", "[1]", "[1, 1]", "[0, 0.5]", "[-1, 2147483648]" })
        Reject(() => ShaderParser.ParseShader(inline.Replace("USE_MAPS = 1", $"USE_MAPS = {invalid}")), "invalid options");
    var tooMany = string.Join(" ", Enumerable.Range(0, 11).Select(i => $"M{i} = [0, 1]"));
    Reject(() => ShaderParser.ParseShader(inline.Replace("USE_MAPS = 1", tooMany)), "excessive combinations");

    File.WriteAllText(shared, common);
    File.WriteAllText(shade, fragment);
    var compiler = new ShaderCompiler();
    File.WriteAllText(source, manifest.Replace("shared.glsl", "../outside.glsl"));
    Reject(() => compiler.Compile(source), "path traversal");
    File.WriteAllText(source, manifest.Replace("shared.glsl", "C:/outside.glsl"));
    Reject(() => compiler.Compile(source), "absolute include");
    File.WriteAllText(source, manifest);
    Reject(() => compiler.Compile(source, new Dictionary<string, int> { ["UNKNOWN"] = 2 }), "undeclared macro");
    File.WriteAllText(shared, "# /* skip */ include \"shared.glsl\"");
    Reject(() => compiler.Compile(source), "recursive include");
    File.WriteAllText(shared, common);
    var enabled = compiler.Compile(source);
    var disabled = compiler.Compile(source, new Dictionary<string, int> { ["USE_MAPS"] = 0 });
    Check(enabled.Fragment.Source.Declarations.Any(d => d.Name == "maps") &&
        !disabled.Fragment.Source.Declarations.Any(d => d.Name == "maps"), "active GLSL branches");
    Check(disabled.Interface.Definition.Defines["USE_MAPS"] == 0 && disabled.Interface.Bindings.Length == 1,
        "macro removes descriptor");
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

    var variants = manifest.Replace("USE_MAPS = 1", "USE_MAPS = [1, 0] QUALITY = [-2, 1, 5] FIXED = 7")
        .Replace("cutoff (\"Cutoff\", Float) = 0.3", """
            #if QUALITY == 1
                cutoff ("Cutoff", Float) = 0.6
            #else
                cutoff ("Cutoff", Float) = 0.3
            #endif
            """)
        .Replace("Pass \"Main\" {", """
            #if QUALITY == 5
                Pass "Alternate" {
            #else
                Pass "Main" {
            #endif
            """)
        .Replace("gl_Position = material.tint * pc.scale;", """
            #if QUALITY == 5
                gl_Position = -material.tint * pc.scale;
            #else
                gl_Position = material.tint * pc.scale;
            #endif
            """);
    File.WriteAllText(source, variants);
    var stats = compiler.CompileVariants(source, root);
    Check(stats is { Variants: 6, UniqueStages: 4, StageLayouts: 3, PropertySets: 2 } &&
        stats.UniqueBytes < stats.TotalBytes, $"independent code, properties and layout indexing: {stats}");
    var original = File.ReadAllBytes(archive);
    File.WriteAllText(source, variants.Replace("gl_Position = -material", "gl_Position = missing * material"));
    Reject(() => compiler.CompileVariants(source, root), "failure in a non-default branch");
    Check(original.SequenceEqual(File.ReadAllBytes(archive)), "failed enumeration preserved archive");
    File.Delete(source);
    File.Delete(shared);
    File.Delete(shade);

    var initial = ShaderVariant.Load(stem);
    Check(initial.Index == 0 && initial.Interface.Definition.Defines["QUALITY"] == -2, "signed first choice is default");
    Reject(() => ShaderVariant.Load(stem, new Dictionary<string, int> { ["QUALITY"] = 0 }), "uncompiled value");
    Reject(() => ShaderVariant.Load(stem, new Dictionary<string, int> { ["quality"] = 1 }), "unknown runtime macro");
    Reject(() => ShaderVariant.Load(stem, new Dictionary<string, int> { ["FIXED"] = 0 }), "changing fixed macro");
    var ids = new HashSet<int>();
    var hashes = new HashSet<string>();
    foreach (var quality in new[] { -2, 1, 5 })
    foreach (var maps in new[] { 0, 1 })
    {
        var variant = ShaderVariant.Load(stem, new Dictionary<string, int> { ["USE_MAPS"] = maps, ["QUALITY"] = quality });
        var info = variant.Interface;
        Check(ids.Add(variant.Index) && info.Definition.VariantIndex(info.Definition.Defines) == variant.Index &&
            info.Definition.Pass == (quality == 5 ? "Alternate" : "Main") && info.Bindings.Length == maps + 1 &&
            info.Definition.Properties.Last().Default[0] == (quality == 1 ? 0.6 : 0.3), "active pass, properties and descriptors");
        VerifyCode(variant);
    }
    Check(hashes.Count == stats.UniqueStages, "number of distinct stage payloads");
    var off = new Dictionary<string, int> { ["USE_MAPS"] = 0 };
    var withoutMaps = ShaderVariant.Load(stem, off);
    Check(withoutMaps.Interface.Definition.Defines["QUALITY"] == -2, "partial selection uses defaults");
    var words = new uint[withoutMaps.FragmentBytes / 4];
    withoutMaps.ReadFragment(words);
    var unselected = MemoryMarshal.AsBytes(words.AsSpan());
    int offset = original.AsSpan().IndexOf(unselected);
    Check(offset >= 0 && original.AsSpan()[(offset + unselected.Length)..].IndexOf(unselected) < 0,
        "shared non-default code appears exactly once on disk");
    var broken = original.ToArray();
    broken[offset + 12] ^= 1;
    File.WriteAllBytes(archive, broken);
    VerifyCode(ShaderVariant.Load(stem));
    var deferred = ShaderVariant.Load(stem, off);
    deferred.ReadVertex(new uint[deferred.VertexBytes / 4]);
    Reject(() => deferred.ReadFragment(words), "unselected fragment read only on demand");
    File.WriteAllBytes(archive, original);
    deferred.ReadFragment(words);
    File.Delete(fs);
    VerifyCode(ShaderVariant.Load(stem, off)); // No default fragment dependency or retained file handles.
    broken = original.ToArray();
    broken[14] ^= 1;
    File.WriteAllBytes(archive, broken);
    Reject(() => ShaderVariant.Load(stem), "damaged archive header");

    // Entire passes, properties and stage bodies are conditional. Renaming a uniform changes
    // reflection without changing executable code. A third pass needs no resources at all.
    const string isolated = """
        Shader "Test/Isolation" {
            Defines { MODE = [0, 1, 2] }
        #if MODE == 2
            Pass "Procedural" {
                Vertex { void main() { gl_Position = vec4(1.0); } }
                Fragment { layout(location=0) out vec4 c; void main() { c = vec4(1.0); } }
            }
        #else
            #if MODE == 1
            #define FIELD contrast
            #else
            #define FIELD brightness
            #endif
            Properties { FIELD ("Intensity", Float) = 1 }
            Pass "Material" {
                Vertex { void main() { gl_Position = vec4(0.0); } }
                Fragment {
                    layout(set=0, binding=0) uniform Params { float FIELD; } material;
                    layout(location=0) out vec4 color;
                    void main() { color = vec4(material.FIELD); }
                }
            }
        #endif
        }
        """;
    Check(ShaderParser.ParseShader(isolated).Properties is [{ Name: "brightness" }], "preprocessed inline manifest");
    File.WriteAllText(source, isolated);
    stats = compiler.CompileVariants(source, root, new Dictionary<string, int> { ["MODE"] = 1 });
    var contrast = ShaderVariant.Load(stem);
    var brightness = ShaderVariant.Load(stem, new Dictionary<string, int> { ["MODE"] = 0 });
    var procedural = ShaderVariant.Load(stem, new Dictionary<string, int> { ["MODE"] = 2 });
    Check(stats.Variants == 3 && contrast.Interface.Material!.Fields.Single().Name == "contrast" &&
        brightness.Interface.Material!.Fields.Single().Name == "brightness" &&
        contrast.Interface.Fragment.CodeHash == brightness.Interface.Fragment.CodeHash, "same executable, independent names and layouts");
    Check(procedural.Interface is { Material: null, SetCount: 0, PushConstants.Length: 0 } &&
        procedural.Interface.Definition.Pass == "Procedural" && procedural.Interface.CreateMaterialDefaults().Length == 0,
        "entire alternate pass without resources");
    VerifyCode(contrast);
    VerifyCode(brightness);
    VerifyCode(procedural);

    var resources = Path.Combine(AppContext.BaseDirectory, "resources");
    var triangle = ShaderProgram.Load(Path.Combine(resources, "triangle.vert.spv"), Path.Combine(resources, "triangle.frag.spv"));
    Check(triangle.Interface.Vertex.Inputs is [{ Format: Format.R32G32Sfloat }, { Format: Format.R32G32B32Sfloat }] &&
        triangle.Interface.Material is { BlockSize: 32 } && triangle.Interface.PushConstants is [{ Size: 24 }],
        "MSBuild triangle and host ABI");
    var triangleStem = Path.Combine(resources, "triangle");
    hashes.Clear();
    foreach (int clamp in new[] { 1, 0 })
    foreach (int mode in new[] { 0, 1, 2 })
    {
        var item = ShaderVariant.Load(triangleStem, new Dictionary<string, int> { ["CLAMP_OUTPUT"] = clamp, ["COLOR_MODE"] = mode });
        Check(item.Interface.Material!.Binding == (mode == 1 ? 1u : 0u) &&
            item.Interface.Definition.Properties.Length == (mode == 1 ? 2 : 3), "triangle conditional interface");
        VerifyCode(item);
    }
    Check(hashes.Count == 7, "triangle shares one vertex across six fragment combinations");
    Console.WriteLine($"PASS · {checks} shader checks");

    void VerifyCode(ShaderVariant item)
    {
        var vertex = new uint[item.VertexBytes / 4];
        var fragment = new uint[item.FragmentBytes / 4];
        item.ReadVertex(vertex);
        item.ReadFragment(fragment);
        ValidateStage(vertex, item.Interface.Vertex.CodeHash);
        ValidateStage(fragment, item.Interface.Fragment.CodeHash);
    }

    void ValidateStage(uint[] code, string expected)
    {
        var bytes = MemoryMarshal.AsBytes(code.AsSpan());
        Check(Convert.ToHexString(SHA256.HashData(bytes)) == expected, "raw code digest");
        if (!hashes.Add(expected)) return;
        File.WriteAllBytes(scratch, bytes);
        Validate(scratch);
    }
}
finally
{
    foreach (var file in new[] { source, shared, shade, vs, fs, archive, scratch }) File.Delete(file);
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
