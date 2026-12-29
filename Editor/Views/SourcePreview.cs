using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;
using static Toy3D.Editor.Theme.Palette;

namespace Toy3D.Editor.Views;

// Color spans in the original string so selection, copying and line numbers keep their offsets.
internal sealed class SourcePreview : SelectableTextBlock
{
    private static readonly Regex Tokens = new(
        """//[^\r\n]*|/\*[\s\S]*?\*/|"(?:\\.|[^"\\\r\n])*"|#?\b[A-Za-z_]\w*|\b\d+(?:\.\d+)?""",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    protected override TextLayout CreateTextLayout(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 65536)
            return base.CreateTextLayout(text);

        var font = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        TextRunProperties Ink(IBrush brush) => new GenericTextRunProperties(font, FontSize, foregroundBrush: brush);
        var keyword = Ink(Purple);
        var literal = Ink(Green);
        var number = Ink(Amber);
        var comment = Ink(Muted);
        var function = Ink(Highlight);
        var spans = new List<ValueSpan<TextRunProperties>>();
        foreach (var token in Tokens.EnumerateMatches(text))
        {
            var part = text.AsSpan(token.Index, token.Length);
            var style = part[0] switch
            {
                '/' => comment,
                '"' => literal,
                '#' => keyword,
                >= '0' and <= '9' => number,
                _ => part switch
                {
                    "Shader" or "Properties" or "Pass" or "multi_compile" or "shader_feature" or "Fragment" or "Vertex" or
                    "in" or "out" or "uniform" or "layout" or "const" or "void" or "return" => keyword,
                    "vec2" or "vec3" or "vec4" or "mat2" or "mat3" or "mat4" or "float" or "int" or
                    "Float" or "Range" or "Color" or "Int" or "Vector" or "true" or "false" or "null" => literal,
                    _ when token.Index + token.Length < text.Length && text[token.Index + token.Length] == '(' => function,
                    _ => null,
                },
            };
            if (style is not null) spans.Add(new(token.Index, token.Length, style));
        }
        return new TextLayout(text, font, FontSize, Foreground, lineHeight: LineHeight, textStyleOverrides: spans);
    }
}
