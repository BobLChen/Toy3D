using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Toy3D.Shaders.Compiler;

public sealed record CompiledStage(GlslSource Source, byte[] Spirv);
public sealed record CompiledShader(ShaderInterface Interface, CompiledStage Vertex, CompiledStage Fragment);

public sealed class ShaderCompiler(string glslc = "glslc")
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>Retained UTF-16 source and SPIR-V payload per compilation. Zero disables stage reuse.</summary>
    public int StageCacheBudgetBytes
    {
        get;
        init { ArgumentOutOfRangeException.ThrowIfNegative(value); field = value; }
    } = 16 * 1024 * 1024;

    private readonly record struct StageKey(string Kind, string Source);
    private sealed record Stage(GlslSource Source, ShaderBytecode Bytecode);
    private sealed record ProgramData(ShaderDefinition Definition, Stage Vertex, Stage Fragment);

    public static string[] Dependencies(string path)
    {
        var sources = new HashSet<string>(StringComparer.Ordinal);
        ShaderSource.Read(path, file => sources.Add(file));
        sources.Remove(Path.GetFullPath(path));
        return sources.Order(StringComparer.Ordinal).ToArray();
    }

    public CompiledShader Compile(string path, IReadOnlyCollection<string>? keywords = null)
    {
        var compile = Prepare(path, ShaderSource.Read(path), keywords, out var definition);
        var program = compile(definition);
        var vertex = program.Vertex;
        var fragment = program.Fragment;
        var metadata = new ShaderInterface(program.Definition, vertex.Bytecode.Info, fragment.Bytecode.Info);
        return new(metadata, new(vertex.Source, SpirvShader.Pack(vertex.Bytecode.Code, metadata)),
            new(fragment.Source, SpirvShader.Pack(fragment.Bytecode.Code, metadata)));
    }

    public ShaderVariantStats CompileVariants(string path, string outputDirectory,
        IReadOnlyCollection<string>? defaults = null) =>
        CompileExpanded(path, ShaderSource.Read(path), outputDirectory, defaults);

    /// <summary>Publish all three files at the final stem under the same lock and rollback scope.</summary>
    public ShaderVariantStats CompileVariantsTo(string path, string outputStem,
        IReadOnlyCollection<string>? defaults = null) =>
        CompileTo(path, ShaderSource.Read(path), outputStem, defaults);

    internal ShaderVariantStats CompileExpanded(string path, string source, string outputDirectory,
        IReadOnlyCollection<string>? defaults = null) =>
        CompileTo(path, source, Path.Combine(outputDirectory, Path.GetFileNameWithoutExtension(path)), defaults);

    private ShaderVariantStats CompileTo(string path, string source, string stem, IReadOnlyCollection<string>? defaults)
    {
        var compile = Prepare(path, source, defaults, out var definition);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(stem))!);
        return ShaderVariant.Pack(stem, definition, selected =>
        {
            var program = compile(selected);
            return (program.Definition, program.Vertex.Bytecode, program.Fragment.Bytecode);
        });
    }

    private Func<ShaderDefinition, ProgramData> Prepare(string path, string source, IReadOnlyCollection<string>? defaults,
        out ShaderDefinition definition)
    {
        (definition, int end) = ShaderParser.ParseHeader(ref source);
        if (defaults != null) definition = definition.Variant(definition.VariantIndex(defaults));

        // The source cache only avoids glslc calls. Archive deduplication remains exact after eviction.
        var cache = new Dictionary<StageKey, (Stage Result, LinkedListNode<StageKey> Node)>();
        var recent = new LinkedList<StageKey>();
        long retained = 0;
        return selected =>
        {
            var expanded = Preprocess(path, source, end, selected.EnabledKeywords);
            var (active, vs, fs) = ShaderParser.ParseProgram(expanded, selected);
            return new(active, CompileStage("vert", vs), CompileStage("frag", fs));
        };

        Stage CompileStage(string stage, string glsl)
        {
            var key = new StageKey(stage, glsl);
            if (cache.TryGetValue(key, out var hit))
            {
                recent.Remove(hit.Node);
                recent.AddLast(hit.Node);
                return hit.Result;
            }
            var parsed = ShaderParser.ParseGlsl(glsl);
            var raw = Run(path, "#version 460\n" + glsl, stage, null);
            var layout = SpirvReflection.Read(raw);
            var code = StripDebug(raw);
            var hash = Convert.ToHexString(SHA256.HashData(code));
            var result = new Stage(parsed, new ShaderBytecode(layout with { CodeHash = hash }, code));
            long bytes = Size(key, result);
            if (bytes > StageCacheBudgetBytes) return result;
            while (cache.Count >= 128 || retained + bytes > StageCacheBudgetBytes)
            {
                var oldest = recent.First!.Value;
                recent.RemoveFirst();
                cache.Remove(oldest, out var evicted);
                retained -= Size(oldest, evicted.Result);
            }
            cache.Add(key, (result, recent.AddLast(key)));
            retained += bytes;
            return result;

            static long Size(StageKey key, Stage compiled) =>
                sizeof(char) * (long)key.Source.Length + compiled.Bytecode.Code.Length;
        }
    }

    internal string Preprocess(string path, string source, int headerEnd, string[] keywords)
    {
        // The GLSL preprocessor needs string tokens for labels and pass names. Enable them
        // for this pass only, before the manifest and individual stages are parsed.
        const string preamble = "#version 460\n#extension GL_EXT_debug_printf : enable\n";
        var expanded = Utf8.GetString(Run(path, preamble + source[headerEnd..], "vert", keywords)).ReplaceLineEndings("\n");
        var secondLine = expanded.IndexOf('\n', expanded.IndexOf('\n') + 1);
        if (secondLine < 0) throw new InvalidDataException("Incomplete shader preprocessor output.");
        return source[..headerEnd] + expanded[(secondLine + 1)..];
    }

    // Reflect names before stripping them. Two variants can name their parameters differently
    // yet share the exact same executable module. OpString can be referenced by shader instructions.
    private static byte[] StripDebug(byte[] code)
    {
        var words = MemoryMarshal.Cast<byte, uint>(code.AsSpan());
        if (code.Length % 4 != 0 || words.Length < 5) throw new InvalidDataException("Invalid glslc output.");
        int next = 5;
        for (int i = 5, size; i < words.Length; i += size)
        {
            size = (int)(words[i] >> 16);
            if (size == 0 || size > words.Length - i) throw new InvalidDataException("Invalid glslc instruction.");
            // OpSourceContinued, OpSource, OpSourceExtension, OpName, OpMemberName, OpLine, OpNoLine, OpModuleProcessed
            if ((ushort)words[i] is 2 or 3 or 4 or 5 or 6 or 8 or 317 or 330) continue;
            words.Slice(i, size).CopyTo(words[next..]);
            next += size;
        }
        return code[..(next * sizeof(uint))];
    }

    internal byte[] CompileKernel(string file, string source, string stage) =>
        stage is "comp" or "mesh" ? Run(file, source, stage, null) :
        throw new ArgumentException("Expected a compute or mesh shader.", nameof(stage));

    private byte[] Run(string file, string source, string stage, string[]? keywords)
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
        if (keywords != null)
        {
            start.ArgumentList.Add("-E");
            foreach (var keyword in keywords) start.ArgumentList.Add($"-D{keyword}=1");
        }
        else
        {
            start.ArgumentList.Add("-O");
            // Only material shaders need OpName and OpMemberName for reflection.
            if (stage is "vert" or "frag") start.ArgumentList.Add("-g");
        }
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not launch glslc.");
        var diagnostics = ReadOutput(process.StandardError.BaseStream, 1024 * 1024);
        var output = ReadOutput(process.StandardOutput.BaseStream, (keywords == null ? 16 : 1) * 1024 * 1024);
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
