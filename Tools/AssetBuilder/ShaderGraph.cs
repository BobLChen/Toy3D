using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Toy3D.Assets.Build;

public enum SurfaceOp
{
    Constant, UV, Time, WorldPosition, WorldNormal, ViewDirection, Fresnel, Tint,
    SampleTexture, X, Y, Z, W, Sine, Cosine, Fraction, Absolute, OneMinus, Saturate, Normalize, Length,
    Add, Subtract, Multiply, Divide, Minimum, Maximum, Dot, Cross, Power, Step, Mix, SmoothStep,
    BaseColor, Alpha, MapUV, Roughness, Metallic, Emission, Normal,
}

public sealed record SurfaceNode(int Id, SurfaceOp Operation, float X, float Y, int A = 0, int B = 0, int C = 0,
    Vector4 Value = default)
{
    [JsonIgnore] public bool Output => Operation >= SurfaceOp.BaseColor;
    [JsonIgnore] public int Ports => Operation switch
    {
        < SurfaceOp.SampleTexture => 0,
        < SurfaceOp.Add => 1,
        < SurfaceOp.Mix => 2,
        < SurfaceOp.BaseColor => 3,
        _ => 1,
    };
    public int Input(int port) => port switch
    {
        0 => A, 1 => B, 2 => C, _ => throw new ArgumentOutOfRangeException(nameof(port)),
    };
    public SurfaceNode Connect(int port, int source) => port switch
    {
        0 when Ports > 0 => this with { A = source },
        1 when Ports > 1 => this with { B = source },
        2 when Ports > 2 => this with { C = source },
        _ => throw new ArgumentOutOfRangeException(nameof(port)),
    };
}

/// <summary>Offline compiler for pure, per-fragment surface expressions. Inputs never supply GLSL tokens.</summary>
public sealed record ShaderGraph(int Version, SurfaceNode[] Nodes)
{
    public const int Limit = 64;
    private static readonly JsonSerializerOptions Options = new(ProjectPaths.Json) { IncludeFields = true };
    private static readonly Lazy<string> Template = new(BuildTemplate);
    internal static readonly Lazy<string> Revision = new(() =>
        "surface-1-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Template.Value))));
    public static bool IsSource(string path) => path.EndsWith(".shadergraph", StringComparison.OrdinalIgnoreCase);

    public static SurfaceNode[] Iridescent() =>
    [
        new(1, SurfaceOp.Constant, 0, 0, Value: new(0.025f, 0.06f, 0.35f, 1)),
        new(2, SurfaceOp.Constant, 0, 142, Value: new(0.1f, 0.94f, 0.84f, 1)),
        new(3, SurfaceOp.Fresnel, 0, 284),
        new(4, SurfaceOp.Mix, 216, 91, 1, 2, 3),
        new(5, SurfaceOp.BaseColor, 432, 91, 4),
        new(6, SurfaceOp.Time, 0, 467),
        new(7, SurfaceOp.Sine, 216, 467, 6),
        new(8, SurfaceOp.Absolute, 432, 467, 7),
        new(9, SurfaceOp.Roughness, 648, 467, 8),
        new(10, SurfaceOp.Constant, 216, 297, Value: new(0.35f)),
        new(11, SurfaceOp.Metallic, 432, 297, 10),
    ];

    public static SurfaceNode[] Bands() =>
    [
        new(1, SurfaceOp.UV, 0, 0),
        new(2, SurfaceOp.Y, 205, 0, 1),
        new(3, SurfaceOp.Constant, 205, 134, Value: new(48)),
        new(4, SurfaceOp.Multiply, 410, 80, 2, 3),
        new(5, SurfaceOp.Time, 410, 221),
        new(6, SurfaceOp.Add, 615, 157, 4, 5),
        new(7, SurfaceOp.Sine, 820, 157, 6),
        new(8, SurfaceOp.Constant, 410, 391, Value: new(0.12f, 0.015f, 0.27f, 1)),
        new(9, SurfaceOp.Constant, 410, 530, Value: new(0.98f, 0.35f, 0.06f, 1)),
        new(10, SurfaceOp.Mix, 820, 430, 8, 9, 7),
        new(11, SurfaceOp.BaseColor, 1025, 430, 10),
    ];

    public static ShaderGraph Read(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > 128 * 1024) throw new InvalidDataException("Shader graph exceeds 128 KB.");
        try
        {
            var graph = JsonSerializer.Deserialize<ShaderGraph>(bytes, Options) ?? throw new InvalidDataException("Missing shader graph.");
            graph.Validate();
            return graph;
        }
        catch (JsonException error) { throw new InvalidDataException("Invalid shader graph JSON.", error); }
    }

    public byte[] Save()
    {
        Validate();
        return JsonSerializer.SerializeToUtf8Bytes(this, Options);
    }

    public void Validate() => Plan();

    private List<SurfaceNode> Plan()
    {
        if (Version != 1 || Nodes == null || Nodes.Length > Limit)
            throw new InvalidDataException("Expected shader graph v1 with up to 64 nodes.");
        var ids = new SurfaceNode?[Limit + 1];
        var outputs = new HashSet<SurfaceOp>();
        foreach (var n in Nodes)
        {
            if (n == null || n.Id is <= 0 or > Limit || ids[n.Id] != null || !Enum.IsDefined(n.Operation) ||
                !(Math.Abs(n.X) <= 100000 && Math.Abs(n.Y) <= 100000 && Vector4.LessThanOrEqualAll(Vector4.Abs(n.Value), new(10000))))
                throw new InvalidDataException("Invalid shader node, ID, position or value.");
            if (n.Output && !outputs.Add(n.Operation)) throw new InvalidDataException($"Only one {n.Operation} output is allowed.");
            ids[n.Id] = n;
        }
        var state = new byte[Limit + 1];
        var order = new List<SurfaceNode>();
        foreach (var n in Nodes)
            if (n.Output && n.A != 0) Visit(n, true);
        foreach (var n in Nodes) Visit(n, false);
        return order;

        void Visit(SurfaceNode n, bool active)
        {
            if (state[n.Id] == 2) return;
            if (state[n.Id] == 1) throw new InvalidDataException("A shader link would create a cycle.");
            state[n.Id] = 1;
            for (int i = 0; i < 3; i++)
            {
                int id = n.Input(i);
                if (id == 0) continue;
                if (i >= n.Ports || id is < 1 or > Limit || ids[id] is not { Output: false } input)
                    throw new InvalidDataException($"Invalid connection on node #{n.Id}.");
                Visit(input, active);
            }
            state[n.Id] = 2;
            if (active) order.Add(n);
        }
    }

    private const string Variants = "#pragma multi_compile _ DEFERRED FORWARD SHADOW TRANSPARENT";
    private const string Hook = "// Evaluate surface graph here.";

    private static string BuildTemplate()
    {
        // Use the engine's own pass and includes. A graph has no file references of its own.
        // Resolve only embedded engine snippets, independent of include order or the working directory.
        var active = new HashSet<string>(StringComparer.Ordinal);
        var include = new Regex("""^[ \t]*#[ \t]*include[ \t]*"(?:coast/)?([a-zA-Z0-9_-]+\.glsl)"[ \t]*$""",
            RegexOptions.Multiline | RegexOptions.NonBacktracking);
        long budget = 1024 * 1024;
        string ReadTemplate(string name)
        {
            if (active.Count >= 32 || !active.Add(name))
                throw new InvalidDataException($"Cyclic or excessively nested surface template {name}.");
            using var stream = typeof(ShaderGraph).Assembly.GetManifestResourceStream("Surface." + name)
                ?? throw new InvalidDataException($"Missing surface template {name}.");
            if ((budget -= stream.Length) < 0) throw new InvalidDataException("Surface templates exceed 1 MB.");
            using var reader = new StreamReader(stream);
            string text = include.Replace(reader.ReadToEnd().ReplaceLineEndings("\n"), m => ReadTemplate(m.Groups[1].Value));
            active.Remove(name);
            return text;
        }
        string scene = ReadTemplate("coastObject.shader");
        int start = scene.IndexOf("Pass \"Deferred\"", StringComparison.Ordinal);
        int end = scene.LastIndexOf('}');
        if (start < 0 || end <= start) throw new InvalidDataException("Missing Coast object pass.");
        scene = scene[start..end].Replace("#pragma multi_compile _ SHADOW FORWARD TRANSPARENT", "");
        string simple = ReadTemplate("graphForward.inc");
        if (!simple.Contains(Hook) || !scene.Contains(Hook) || scene.Contains("#include") || scene.Contains("#pragma"))
            throw new InvalidDataException("Unsupported surface template revision.");
        return $$"""
            Shader "Toy3D/SurfaceGraph"
            {
                {{Variants}}
                #if defined(DEFERRED) || defined(FORWARD) || defined(SHADOW) || defined(TRANSPARENT)
                #define SURFACE_COAST
                {{scene}}
                #else
                {{simple}}
                #endif
            }
            """;
    }

    public string Source(bool forwardOnly = false)
    {
        string template = Template.Value;
        if (forwardOnly) template = template.Replace(Variants, "");
        return template.Replace(Hook, Expressions());
    }

    public string Expressions()
    {
        var code = new StringBuilder();
        code.AppendLine("""
            #ifdef SURFACE_COAST
            float sgTime = scene.eyeTime.w;
            vec3 sgView = -viewRay(point);
            vec3 sgPoint = point + scene.origin.xyz;
            #else
            float sgTime = lightTime.w;
            vec3 sgView = normalize(toEye);
            vec3 sgPoint = point;
            #endif
            vec3 sgNormal = normalize(direction);
            vec4 sg0 = vec4(0);
            """);
        static string F(float x) => x.ToString("R", CultureInfo.InvariantCulture);
        foreach (var node in Plan())
        {
            var (a, b, c) = ($"sg{node.A}", $"sg{node.B}", $"sg{node.C}");
            var v = node.Value;
            string expression = node.Operation switch
            {
                SurfaceOp.Constant => $"vec4({F(v.X)},{F(v.Y)},{F(v.Z)},{F(v.W)})",
                SurfaceOp.UV => "vec4(texcoord,0,1)",
                SurfaceOp.Time => "vec4(sgTime)",
                SurfaceOp.WorldPosition => "vec4(sgPoint,1)",
                SurfaceOp.WorldNormal => "vec4(sgNormal,0)",
                SurfaceOp.ViewDirection => "vec4(sgView,0)",
                SurfaceOp.Fresnel => "vec4(1-clamp(dot(sgView,sgNormal),0,1))",
                SurfaceOp.Tint => "color",
                SurfaceOp.SampleTexture => node.A == 0 ? "texture(albedo,texcoord)" : $"texture(albedo,{a}.xy)",
                SurfaceOp.X => $"{a}.xxxx",
                SurfaceOp.Y => $"{a}.yyyy",
                SurfaceOp.Z => $"{a}.zzzz",
                SurfaceOp.W => $"{a}.wwww",
                SurfaceOp.Sine => $"sin({a})",
                SurfaceOp.Cosine => $"cos({a})",
                SurfaceOp.Fraction => $"fract({a})",
                SurfaceOp.Absolute => $"abs({a})",
                SurfaceOp.OneMinus => $"1-{a}",
                SurfaceOp.Saturate => $"clamp({a},0,1)",
                SurfaceOp.Normalize => $"vec4({a}.xyz*inversesqrt(max(dot({a}.xyz,{a}.xyz),1e-12)),0)",
                SurfaceOp.Length => $"vec4(length({a}.xyz))",
                SurfaceOp.Add => $"{a}+{b}",
                SurfaceOp.Subtract => $"{a}-{b}",
                SurfaceOp.Multiply => $"{a}*{b}",
                SurfaceOp.Divide => $"{a}*sign({b})/max(abs({b}),vec4(1e-6))",
                SurfaceOp.Minimum => $"min({a},{b})",
                SurfaceOp.Maximum => $"max({a},{b})",
                SurfaceOp.Dot => $"vec4(dot({a}.xyz,{b}.xyz))",
                SurfaceOp.Cross => $"vec4(cross({a}.xyz,{b}.xyz),0)",
                SurfaceOp.Power => $"pow(max(abs({a}),vec4(1e-6)),clamp({b},-6,6))",
                SurfaceOp.Step => $"step({a},{b})",
                SurfaceOp.Mix => $"mix({a},{b},clamp({c}.x,0,1))",
                SurfaceOp.SmoothStep => $"smoothstep(vec4(0),vec4(1),({c}-{a})/max({b}-{a},vec4(1e-6)))",
                SurfaceOp.BaseColor => $"layerColor.rgb = max(vec3(0),{a}.rgb);",
                SurfaceOp.Alpha => $"layerColor.a = clamp({a}.x,0,1);",
                SurfaceOp.MapUV => $"mapUV = {a}.xy;",
                SurfaceOp.Roughness => $"response.x = clamp({a}.x,0,1);",
                SurfaceOp.Metallic => $"response.y = clamp({a}.x,0,1);",
                SurfaceOp.Emission => $"glow = max(vec3(0),{a}.rgb);",
                SurfaceOp.Normal => $"if (dot({a}.xyz,{a}.xyz) > 1e-12) shadingNormal = normalize({a}.xyz);",
                _ => throw new InvalidDataException("Unknown shader node."),
            };
            if (!node.Output) code.AppendLine($"vec4 sg{node.Id} = clamp({expression},-60000,60000);");
            else if (node.Operation >= SurfaceOp.Roughness) code.AppendLine("#ifndef SHADOW").AppendLine(expression).AppendLine("#endif");
            else code.AppendLine(expression);
        }
        return code.ToString();
    }
}
