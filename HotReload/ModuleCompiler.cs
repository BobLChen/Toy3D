using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;

namespace Toy3D.HotReload;

internal sealed record ModuleImage(byte[] Dll, byte[] Pdb, IReadOnlyDictionary<string, ImmutableArray<byte>> Sources)
{
    public IReadOnlySet<string> ChangesSince(IReadOnlyDictionary<string, ImmutableArray<byte>> active)
    {
        var changed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, checksum) in Sources)
            if (!active.TryGetValue(path, out var prior) || !checksum.AsSpan().SequenceEqual(prior.AsSpan()))
                changed.Add(path);
        foreach (var path in active.Keys)
            if (!Sources.ContainsKey(path)) changed.Add(path);
        return changed;
    }
}

internal sealed class ModuleCompiler(string directory)
{
    // Modules share the host's framework and already resolved application dependencies.
    private static readonly Lazy<ImmutableArray<MetadataReference>> References = new(() =>
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path) is not ("Toy3D.Inspector.dll" or "Toy3D.Scene.dll"))
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)).ToImmutableArray());

    private static readonly CSharpParseOptions ParseOptions = new(preprocessorSymbols: [
#if DEBUG
        "DEBUG",
#endif
        "TRACE", "NET", "NET11_0", "NET11_0_OR_GREATER",
    ]);
    private readonly string _name = $"Toy3D.{Path.GetFileName(directory)}.Live";
    private CSharpCompilation? _compilation;

    public ModuleImage? Compile(CancellationToken cancellation)
    {
        bool first = _compilation == null;
        _compilation ??= CSharpCompilation.Create(_name, references: References.Value,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                optimizationLevel: OptimizationLevel.Debug, nullableContextOptions: NullableContextOptions.Enable));
        var next = _compilation;
        var previous = next.SyntaxTrees.ToDictionary(tree => tree.FilePath);
        bool changed = false;
        Span<byte> checksum = stackalloc byte[SHA256.HashSizeInBytes];
        foreach (var path in Sources(directory))
        {
            cancellation.ThrowIfCancellationRequested();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
            if (previous.Remove(path, out var tree))
            {
                // Watchers may coalesce events and timestamps may be preserved. Compare the
                // raw bytes with the portable PDB checksum before allocating Roslyn text.
                SHA256.HashData(stream, checksum);
                if (checksum.SequenceEqual(tree.GetText(cancellation).GetChecksum().AsSpan())) continue;
                stream.Position = 0;
            }
            var text = SourceText.From(stream, Encoding.UTF8, SourceHashAlgorithm.Sha256);
            next = tree == null
                ? next.AddSyntaxTrees(CSharpSyntaxTree.ParseText(text, ParseOptions, path, cancellation))
                : next.ReplaceSyntaxTree(tree, tree.WithChangedText(text));
            changed = true;
        }
        if (!first && !changed && previous.Count == 0) return null;
        _compilation = next.RemoveSyntaxTrees(previous.Values);

        using var dll = new MemoryStream();
        using var pdb = new MemoryStream();
        var result = _compilation.Emit(dll, pdb, options: new EmitOptions(
            debugInformationFormat: DebugInformationFormat.PortablePdb, pdbFilePath: _name + ".pdb"),
            cancellationToken: cancellation);
        if (!result.Success)
        {
            var errors = result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(5);
            throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        }
        // A compilation may fail activation or be superseded in the UI queue. Keep
        // only checksums with the image so the host can compare with what actually ran.
        var sources = _compilation.SyntaxTrees.ToDictionary(t => t.FilePath,
            t => t.GetText(cancellation).GetChecksum(), StringComparer.Ordinal);
        return new ModuleImage(dll.ToArray(), pdb.ToArray(), sources);
    }

    private static IEnumerable<string> Sources(string directory)
    {
        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden,
            IgnoreInaccessible = false,
        };
        foreach (var file in Directory.EnumerateFiles(directory, "*.cs", options)) yield return file;
        foreach (var child in Directory.EnumerateDirectories(directory, "*", options))
        {
            if (Path.GetFileName(child) is "obj" or "bin") continue;
            foreach (var file in Sources(child)) yield return file;
        }
    }
}
