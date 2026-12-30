using System.Security.Cryptography;
using System.Text.Json;

namespace Toy3D.Assets.Build;

public sealed partial class ProjectBuilder
{
    private const string IndexSuffix = ".toyimport";
    private sealed record ImportRequest(string File, string Path, ImportSettings? Settings);

    /// <summary>Cook an external file without copying any original into the project.</summary>
    public AssetRecord Import(string source, string? destination = null, ImportSettings? settings = null,
        CancellationToken token = default)
    {
        string full = Path.GetFullPath(source);
        string relative = Path.GetRelativePath(paths.Sources, full);
        bool inside = !Path.IsPathRooted(relative) && relative.Split(Path.DirectorySeparatorChar)[0] != "..";
        string target = ProjectPaths.Normalize(destination ?? (inside ? relative : "Imported/" + Path.GetFileName(full)));
        if (KindOf(full) is not (AssetKind.ModelScene or AssetKind.Texture) || KindOf(full) != KindOf(target) ||
            TextureGraph.IsSource(full) != TextureGraph.IsSource(target))
            throw new InvalidDataException("Import expects an FBX model or texture.");
        var existing = ProjectPaths.Resolve(paths.Sources, target);
        if (File.Exists(existing) && !string.Equals(full, existing, OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new IOException("A source file already owns this path.");
        lock (_buildLock)
        {
            if (File.Exists(existing) && settings != null)
                throw new InvalidOperationException("Use the source .meta file to edit linked import settings.");
            return Compile(token, new(full, target, settings)).Catalog[target];
        }
    }

    private sealed record Receipt(string Path, byte[] Contents);
    private List<Receipt> CollectImports(Dictionary<string, Source> sources, List<string> indexes,
        Dictionary<Guid, AssetRecord> built, ImportRequest? request, CancellationToken token)
    {
        var updates = new List<Receipt>();
        var packages = new Dictionary<string, ImportPackage>(StringComparer.OrdinalIgnoreCase);
        foreach (var index in indexes)
        {
            token.ThrowIfCancellationRequested();
            string path = ProjectPaths.Normalize(Path.GetRelativePath(paths.Sources, index)[..^IndexSuffix.Length]);
            if (!packages.TryAdd(path, ImportPackage.Open(paths, path, index)))
                throw new InvalidDataException("Duplicate import path.");
        }

        foreach (var source in sources.Values)
        {
            if (source.Kind != AssetKind.ModelScene &&
                (source.Kind != AssetKind.Texture || _importers[source.Kind] is not TextureImporter)) continue;
            Cook(source, true, request?.Path.Equals(source.Path, StringComparison.OrdinalIgnoreCase) == true);
        }
        if (request != null && !sources.ContainsKey(request.Path))
        {
            var prior = packages.GetValueOrDefault(request.Path);
            var settings = request.Settings ?? new ImportSettings(prior?.Id ?? Guid.NewGuid());
            if (settings.Id == Guid.Empty || prior != null && prior.Id != settings.Id)
                throw new InvalidDataException("Invalid or changed import identity.");
            using var input = File.OpenRead(request.File);
            if (input.Length > ProjectPaths.MaxFile) throw new InvalidDataException("Oversized import.");
            Cook(new(request.Path, request.File, settings, KindOf(request.File),
                Convert.ToHexString(SHA256.HashData(input))), false, true);
        }
        foreach (var package in packages.Values)
        {
            if (!package.Available()) throw new InvalidDataException($"Missing imported data for '{package.Path}'.");
            foreach (var entry in package.Entries)
                if (!built.TryAdd(entry.Id, entry) ||
                    entry.Id != package.Id && sources.ContainsKey(entry.Path))
                    throw new InvalidDataException($"Duplicate imported asset at '{entry.Path}'.");
        }
        return updates;

        void Cook(Source source, bool linked, bool force)
        {
            token.ThrowIfCancellationRequested();
            var prior = packages.GetValueOrDefault(source.Path);
            var settings = source.Settings;
            var kind = source.Kind;
            string fingerprint = Digest(JsonSerializer.SerializeToUtf8Bytes(new
            {
                Hash = TextureGraph.IsSource(source.File) ? source.Hash + "/graph-1" : source.Hash,
                settings, kind, TextureImporter.CodecVersion,
                ModelVersion = kind == AssetKind.ModelScene ? FbxImporter.Version : null,
                Usage = kind == AssetKind.Texture ? TextureImporter.InferUsage(source.File) : TextureUsage.Auto,
            }));
            if (!force && prior?.Current(fingerprint, Path.GetDirectoryName(source.File)!) == true) return;
            var package = new ImportPackage(paths, source.Path, settings.Id);
            if (kind == AssetKind.Texture)
            {
                if (linked && TextureGraph.IsSource(source.File))
                {
                    foreach (string file in TextureGraph.Load(source.File).Inputs(source.File))
                    {
                        token.ThrowIfCancellationRequested();
                        using var input = File.OpenRead(file);
                        if (input.Length > ProjectPaths.MaxFile) throw new InvalidDataException("Oversized graph image.");
                        package.Track(Path.GetRelativePath(Path.GetDirectoryName(source.File)!, file),
                            Convert.ToHexString(SHA256.HashData(input)));
                    }
                }
                var texture = TextureImporter.Load(source.File, settings);
                package.Add(settings.Id, "", kind, texture.Save);
            }
            else FbxImporter.Import(source.File, settings, package, token);
            packages[source.Path] = package;
            var bytes = package.Encode(fingerprint, linked);
            if (bytes.Length > 16 * 1024 * 1024) throw new InvalidDataException("Oversized import index.");
            string path = ProjectPaths.Resolve(paths.Sources, source.Path + IndexSuffix);
            if (!File.Exists(path) || !ProjectPaths.ReadBytes(path).AsSpan().SequenceEqual(bytes)) updates.Add(new(path, bytes));
        }
    }
}
