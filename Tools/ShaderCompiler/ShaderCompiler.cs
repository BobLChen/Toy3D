using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Toy3D.Shaders.Compiler;

public sealed record CompiledStage(GlslSource Source, byte[] Spirv);
public sealed record CompiledShader(ShaderInterface Interface, CompiledStage Vertex, CompiledStage Fragment);

public sealed class ShaderCompiler(string glslc = "glslc")
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public CompiledShader Compile(string path, IReadOnlyDictionary<string, int>? overrides = null)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var definition = ShaderParser.ParseShader(ReadSource(path));
        if (overrides != null)
        {
            foreach (var (name, value) in overrides)
            {
                if (!definition.Defines.ContainsKey(name)) throw new InvalidDataException($"Unknown macro '{name}'.");
                definition.Defines[name] = value;
            }
        }

        var (vs, vertex) = CompileStage(definition.Vertex, "vert");
        var (fs, fragment) = CompileStage(definition.Fragment, "frag");
        var metadata = new ShaderInterface(definition, SpirvReflection.Read(vertex), SpirvReflection.Read(fragment));
        return new(metadata, new(vs, SpirvShader.Pack(vertex, metadata)), new(fs, SpirvShader.Pack(fragment, metadata)));

        (GlslSource, byte[]) CompileStage(string file, string stage)
        {
            if (!Regex.IsMatch(file, @"\A[A-Za-z0-9_][A-Za-z0-9_.-]*\." + stage + @"\z"))
                throw new InvalidDataException($"Expected a local .{stage} file name.");
            var stagePath = Path.Combine(directory, file);
            if (File.GetAttributes(stagePath).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException($"Expected a regular file for {file}.");
            var source = ReadSource(stagePath);
            // No external include resolver in this format. Do not let glslc read arbitrary files.
            var logical = source.ReplaceLineEndings("\n").Replace("\\\n", "");
            var directives = Regex.Replace(logical, @"/\*.*?\*/|//[^\r\n]*", " ",
                RegexOptions.Singleline | RegexOptions.NonBacktracking);
            if (Regex.IsMatch(directives, @"#\s*include\b"))
                throw new InvalidDataException($"External #include is unsupported in {file}.");

            var expanded = Utf8.GetString(Run(file, source, stage, definition.Defines));
            var parsed = ShaderParser.ParseGlsl(expanded);
            var code = Run(file, expanded, stage, null);
            return (parsed, code);
        }
    }

    private static string ReadSource(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 1024 * 1024) throw new InvalidDataException($"Source '{path}' exceeds 1 MB.");
        using var reader = new StreamReader(file, Utf8);
        return reader.ReadToEnd();
    }

    private byte[] Run(string file, string source, string stage, Dictionary<string, int>? defines)
    {
        var start = new ProcessStartInfo(glslc)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            StandardInputEncoding = Utf8,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "--target-env=vulkan1.4", "-fshader-stage=" + stage, "-o", "-", "-" },
        };
        if (defines != null)
        {
            start.ArgumentList.Add("-E");
            foreach (var (name, value) in defines)
                start.ArgumentList.Add($"-D{name}={value.ToString(CultureInfo.InvariantCulture)}");
        }
        else
        {
            start.ArgumentList.Add("-O");
            start.ArgumentList.Add("-g"); // Preserve OpName and OpMemberName for reflection.
        }
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not launch glslc.");
        var diagnostics = ReadOutput(process.StandardError.BaseStream, 1024 * 1024);
        var output = ReadOutput(process.StandardOutput.BaseStream, (defines == null ? 16 : 1) * 1024 * 1024);
        try
        {
            Task.WhenAll(WriteSource(), process.WaitForExitAsync(), output, diagnostics)
                .WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
            var messages = Encoding.UTF8.GetString(diagnostics.Result).Replace("<stdin>", file);
            if (process.ExitCode != 0) throw new InvalidDataException($"{file}: {messages.Trim()}");
            if (messages.Length > 0) Console.Error.Write(messages);
            return output.Result;
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"glslc timed out for {file}.");
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }

        async Task WriteSource()
        {
            await using var writer = process.StandardInput;
            await writer.WriteAsync(source).ConfigureAwait(false);
        }
    }

    private static async Task<byte[]> ReadOutput(Stream stream, int limit)
    {
        using var result = new MemoryStream();
        var buffer = new byte[16384];
        bool overflow = false;
        // Drain both pipes until EOF even if a macro expansion exceeds the limit.
        int count;
        while ((count = await stream.ReadAsync(buffer).ConfigureAwait(false)) != 0)
        {
            if (result.Length + count > limit) overflow = true;
            if (!overflow) result.Write(buffer, 0, count);
        }
        if (overflow) throw new InvalidDataException($"glslc exceeded the {limit} byte output limit.");
        return result.ToArray();
    }
}
