using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;

namespace Toy3D.HotReload;

internal sealed record ModuleImage(byte[] Dll, byte[] Pdb, int ChangedFiles);

internal sealed class ModuleCompiler(string directory)
{
    // Both modules share the host's framework and already resolved application dependencies.
    private static readonly Lazy<ImmutableArray<MetadataReference>> References = new(() =>
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path) is not ("Toy3D.Inspector.dll" or "Toy3D.Scene.dll"))
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)).ToImmutableArray());

    private static readonly CSharpParseOptions ParseOptions = new(preprocessorSymbols: ["DEBUG", "TRACE", "NET", "NET11_0", "NET11_0_OR_GREATER"]);
    private readonly string _name = $"Toy3D.{Path.GetFileName(directory)}.Live";
    private CSharpCompilation? _compilation;

    public ModuleImage? Compile(CancellationToken cancellation)
    {
        _compilation ??= CSharpCompilation.Create(_name, references: References.Value,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                optimizationLevel: OptimizationLevel.Debug, nullableContextOptions: NullableContextOptions.Enable));
        var next = _compilation;
        var previous = next.SyntaxTrees.ToDictionary(tree => tree.FilePath);
        int changed = 0;
        foreach (var path in Sources(directory))
        {
            cancellation.ThrowIfCancellationRequested();
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var text = SourceText.From(stream, Encoding.UTF8, SourceHashAlgorithm.Sha256);
            if (previous.Remove(path, out var tree))
            {
                if (tree.GetText(cancellation).GetChecksum().AsSpan().SequenceEqual(text.GetChecksum().AsSpan()))
                    continue;
                next = next.ReplaceSyntaxTree(tree, tree.WithChangedText(text));
            }
            else
            {
                next = next.AddSyntaxTrees(CSharpSyntaxTree.ParseText(text, ParseOptions, path, cancellation));
            }
            changed++;
        }
        changed += previous.Count;
        if (changed == 0 && !next.SyntaxTrees.IsEmpty) return null;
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
        return new ModuleImage(dll.ToArray(), pdb.ToArray(), changed);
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
