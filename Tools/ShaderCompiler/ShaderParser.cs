using System.Globalization;

namespace Toy3D.Shaders.Compiler;

public sealed record GlslMember(string Type, string Name, string Array);
public sealed record GlslDeclaration(string Storage, string Type, string Name, string Array,
    IReadOnlyDictionary<string, string?> Layout, GlslMember[] Members);
public sealed record GlslSource(IReadOnlyDictionary<string, string> Defines, GlslDeclaration[] Declarations);

public static class ShaderParser
{
    public static ShaderDefinition ParseShader(string source)
    {
        if (source.Length > 1024 * 1024) throw new InvalidDataException("Shader source exceeds 1 MB.");
        if (source.Contains('#'))
        {
            var normalized = ShaderSource.Normalize(source);
            if (ShaderSource.HasInclude(normalized))
                throw new InvalidDataException("Use ShaderCompiler.Compile(path) to resolve includes relative to a file.");
            var (definition, end) = ParseHeader(normalized);
            source = new ShaderCompiler().Preprocess("shader", normalized, end, definition.Defines);
        }
        return ParseProgram(source).Definition;
    }

    internal static (ShaderDefinition Definition, string Vertex, string Fragment) ParseProgram(string source)
    {
        var parser = Parse(source, true);
        var definition = parser.Definition ?? throw new InvalidDataException("Expected a Shader declaration with one Pass.");
        definition.Validate();
        return (definition, parser.Vertex, parser.Fragment);
    }

    internal static (ShaderDefinition Definition, int End) ParseHeader(string source)
    {
        var scanner = new Scanner { Manifest = true, HeaderOnly = true };
        scanner.SetSource(source, 0);
        if (scanner.yylex() != (int)Tokens.SHADER || scanner.yylex() != (int)Tokens.TEXT || scanner.yylex() != '{')
            scanner.Fail("Expected a named Shader.");
        int end = scanner.End;
        if (scanner.yylex() == (int)Tokens.DEFINES)
        {
            if (scanner.yylex() != '{') scanner.Fail("Expected Defines block.");
            int token;
            while ((token = scanner.yylex()) != '}')
                if (token == (int)Tokens.EOF) scanner.Fail("Unterminated Defines.");
            end = scanner.End;
        }
        var definition = Parse(source[..end] + "}", true).Header!;
        definition.Validate();
        return (definition, end);
    }

    // Reports written declarations. For the active branch of a variant, use ShaderCompiler.Compile.
    public static GlslSource ParseGlsl(string source) => Parse(source, false).Glsl;

    private static Parser Parse(string source, bool manifest)
    {
        if (source.Length > 1024 * 1024) throw new InvalidDataException("Shader source exceeds 1 MB.");
        var scanner = new Scanner { Manifest = manifest };
        scanner.SetSource(source, 0);
        var parser = new Parser(scanner);
        if (!parser.Parse()) scanner.Fail("Invalid syntax.");
        return parser;
    }
}

internal sealed partial class Scanner
{
    internal bool Manifest { get; init; }
    internal bool HeaderOnly { get; init; }
    internal int End => tokEPos;
    private bool stagePending, inStage;

    private int IdentifierToken(string word)
    {
        var token = Keyword(word);
        stagePending = token is Tokens.VERTEX or Tokens.FRAGMENT;
        return (int)token;
    }

    // The outer grammar treats each balanced GLSL body as a token. The GLSL grammar
    // then parses the active declarations without interpreting Shader keywords.
    private int StageBlock()
    {
        stagePending = false;
        inStage = true;
        int start = tokEPos, depth = 1;
        while (depth > 0)
        {
            int token = yylex();
            if (token == (int)Tokens.EOF) Fail("Unterminated shader stage.");
            if (token == '{') depth++;
            if (token == '}') depth--;
        }
        inStage = false;
        yylval = buffer.GetString(start, tokPos);
        return (int)Tokens.BLOCK;
    }

    internal Dictionary<string, string> Macros { get; } = new(StringComparer.Ordinal);

    private Tokens Keyword(string word) => Manifest && !inStage ? word switch
    {
        "Shader" => Tokens.SHADER,
        "Properties" => Tokens.PROPERTIES,
        "Defines" => Tokens.DEFINES,
        "Pass" => Tokens.PASS,
        "Vertex" => Tokens.VERTEX,
        "Fragment" => Tokens.FRAGMENT,
        _ => Tokens.ID,
    } : word switch
    {
        "layout" => Tokens.LAYOUT,
        "precision" => Tokens.PRECISION,
        "in" or "out" or "uniform" or "buffer" or "shared" or "const" => Tokens.STORAGE,
        "smooth" or "flat" or "noperspective" or "centroid" or "sample" or "patch" or
        "highp" or "mediump" or "lowp" or "readonly" or "writeonly" or "restrict" or
        "coherent" or "volatile" or "invariant" or "precise" => Tokens.QUALIFIER,
        "struct" => Tokens.STRUCT,
        _ => Tokens.ID,
    };

    private void Directive(string text)
    {
        if (HeaderOnly) return;
        if (Manifest && !inStage) Fail("Expected a preprocessed shader.");
        var parts = text[1..].Split([' ', '\t'], 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return;
        if (parts[0] == "define") Macros[parts[1]] = parts.Length == 3 ? parts[2].Trim() : "";
        if (parts[0] == "undef") Macros.Remove(parts[1]);
    }

    internal void Fail(string message) => throw new InvalidDataException($"Line {yyline}, column {yycol + 1}: {message}");
    public override void yyerror(string format, params object[] args) => Fail(format);
}

internal partial class Parser(Scanner scanner) : QUT.Gppg.ShiftReduceParser<string, QUT.Gppg.LexLocation>(scanner)
{
    private readonly List<ShaderProperty> properties = [];
    private readonly Dictionary<string, int> defines = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int[]> defineOptions = new(StringComparer.Ordinal);
    private readonly List<int> choices = [];
    private readonly List<double> values = [];
    private double? minimum, maximum;
    private readonly List<GlslDeclaration> declarations = [];
    private readonly List<GlslMember> members = [];
    private readonly List<(string Name, string Array)> extra = [];
    private Dictionary<string, string?> layout = [];
    private string storage = "", instanceArray = "";

    internal ShaderDefinition? Header { get; private set; }
    internal ShaderDefinition? Definition { get; private set; }
    internal string Vertex { get; private set; } = "";
    internal string Fragment { get; private set; } = "";

    private void FinishShader(string pass, string vertex, string fragment)
    {
        Definition = Header! with { Pass = pass, Properties = properties.ToArray() };
        Vertex = vertex;
        Fragment = fragment;
    }

    internal GlslSource Glsl => new(scanner.Macros, declarations.ToArray());

    private double Number(string text)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !float.IsFinite((float)value))
            scanner.Fail($"Invalid number '{text}'.");
        return value;
    }

    private void SetRange(string type, string min, string max)
    {
        if (type != "Range") scanner.Fail($"Unexpected range on '{type}'.");
        minimum = Number(min);
        maximum = Number(max);
    }

    private void AddProperty(string name, string label, string type)
    {
        if (!Enum.TryParse<PropertyKind>(type, out var kind)) scanner.Fail($"Unknown property type '{type}'.");
        properties.Add(new(name, label, kind, values.ToArray(), minimum, maximum));
        values.Clear();
        minimum = maximum = null;
    }

    private void AddDefine(string name, string text)
    {
        if (!int.TryParse(text, CultureInfo.InvariantCulture, out var value) || !defines.TryAdd(name, value))
            scanner.Fail($"Invalid or duplicate integer macro '{name}'.");
    }

    private void AddChoice(string text)
    {
        if (!int.TryParse(text, CultureInfo.InvariantCulture, out var value))
            scanner.Fail($"Expected an integer macro option, got '{text}'.");
        choices.Add(value);
    }

    private void AddOptions(string name)
    {
        if (!defines.TryAdd(name, choices[0])) scanner.Fail($"Duplicate macro '{name}'.");
        defineOptions.Add(name, choices.ToArray());
        choices.Clear();
    }

    private void Layout(string key, string? value)
    {
        if (!layout.TryAdd(key, value)) scanner.Fail($"Duplicate layout key '{key}'.");
    }

    private void ClearQualifiers()
    {
        storage = instanceArray = "";
        layout = [];
    }

    private string Join(string left, string right)
    {
        if (left.Length + right.Length > 1024) scanner.Fail("Layout expression too long.");
        return left + right;
    }

    private void Member(string type, string name, string array)
    {
        members.Add(new(type, name, array));
        foreach (var variable in extra)
            members.Add(new(type, variable.Name, variable.Array));
        extra.Clear();
    }

    private void Variable(string type, string name, string array)
    {
        declarations.Add(new(storage, type, name, array, layout, []));
        foreach (var variable in extra)
            declarations.Add(new(storage, type, variable.Name, variable.Array, layout, []));
        extra.Clear();
        ClearQualifiers();
    }

    private void Block(string type, string name)
    {
        declarations.Add(new(storage, type, name, instanceArray, layout, members.ToArray()));
        members.Clear();
        ClearQualifiers();
    }

    private void Function(string type, string name)
    {
        declarations.Add(new("function", type, name, "", layout, []));
        ClearQualifiers();
    }
}
