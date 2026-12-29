using System.Text;
using System.Text.RegularExpressions;

namespace Toy3D.Shaders.Compiler;

// Expand quoted includes ourselves so the external compiler never resolves paths from a shader.
internal static class ShaderSource
{
    private const int MaxBytes = 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Regex Comments = new(
        """("(?:\\.|[^"\\\n])*")|//[^\n]*|/\*.*?\*/""",
        RegexOptions.Singleline | RegexOptions.NonBacktracking);
    private static readonly Regex Include = new(
        """^\s*#\s*include\s*"([a-zA-Z0-9_./-]+\.(?:glsl|inc))"\s*$""",
        RegexOptions.NonBacktracking);

    private static readonly Regex KeywordPragma = new(
        @"^[ \t]*#[ \t]*pragma[ \t]+(multi_compile|shader_feature)\b([^\n]*)",
        RegexOptions.Multiline | RegexOptions.NonBacktracking);

    // Collect sets before preprocessing so a keyword can control even Properties or an entire Pass.
    // Consume only the directive, keeping its newline and all ordinary GLSL preprocessor directives.
    public static ShaderKeywordSet[] ExtractKeywordSets(ref string source)
    {
        var sets = new List<ShaderKeywordSet>();
        source = KeywordPragma.Replace(source, match =>
        {
            var kind = match.Groups[1].Value == "multi_compile"
                ? ShaderKeywordKind.MultiCompile : ShaderKeywordKind.ShaderFeature;
            var keywords = match.Groups[2].Value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < keywords.Length; i++)
                if (keywords[i].All(c => c == '_')) keywords[i] = ShaderKeywordSet.Off;
            if (kind == ShaderKeywordKind.ShaderFeature && keywords.Length == 1)
                keywords = [ShaderKeywordSet.Off, keywords[0]];
            sets.Add(new(kind, keywords));
            return "";
        });
        return sets.ToArray();
    }

    public static bool HasInclude(string source) => Regex.IsMatch(source, @"#\s*include\b", RegexOptions.NonBacktracking);

    public static string Normalize(string source) =>
        Comments.Replace(source.ReplaceLineEndings("\n").Replace("\\\n", ""),
            m => m.Groups[1].Success ? m.Value : " " + new string('\n', m.Value.Count(c => c == '\n')));

    public static string Read(string path, Action<string>? visited = null)
    {
        var stack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new StringBuilder();
        int budget = MaxBytes;
        Expand(Path.GetFullPath(path));
        return result.ToString();

        void Expand(string file)
        {
            if (stack.Count >= 32 || !stack.Add(file))
                throw new InvalidDataException($"Cyclic or excessively nested include '{file}'.");
            visited?.Invoke(file);
            using var input = File.OpenRead(file);
            if (input.Length > budget) throw new InvalidDataException("Shader sources exceed 1 MB.");
            budget -= (int)input.Length;
            using var reader = new StreamReader(input, Utf8);
            var source = Normalize(reader.ReadToEnd());
            foreach (var line in source.Split('\n'))
            {
                if (!HasInclude(line))
                {
                    result.Append(line).Append('\n');
                    continue;
                }

                var match = Include.Match(line);
                if (!match.Success) throw new InvalidDataException($"Expected a quoted local .glsl or .inc include in '{file}'.");
                var target = Path.GetDirectoryName(file)!;
                foreach (var part in match.Groups[1].Value.Split('/'))
                {
                    if (part is "" or "." or ".." || part.EndsWith('.'))
                        throw new InvalidDataException("Invalid shader include path.");
                    target = Path.Combine(target, part);
                    if (File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint))
                        throw new InvalidDataException("Shader includes cannot follow links.");
                }
                Expand(target);
            }
            stack.Remove(file);
        }
    }
}
