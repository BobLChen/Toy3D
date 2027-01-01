using Toy3D.Shaders;

namespace Toy3D.Assets.Build;

public sealed partial class ProjectBuilder
{
    /// <summary>Check the published catalog without importing sources or updating the project.</summary>
    public AssetRecord[] CheckLibrary(CancellationToken token = default)
    {
        using var edit = new ProjectEdit(paths.Root, token);
        token.ThrowIfCancellationRequested();
        var verifier = new LibraryVerifier(paths, token, repair: false);
        return AssetCatalog.Open(paths).Entries.Where(asset => !verifier.Valid(asset)).ToArray();
    }

    /// <summary>Build from source with content checks on reused artifacts, including imported subassets.</summary>
    public BuildResult RepairLibrary(CancellationToken token = default)
    {
        using var edit = new ProjectEdit(paths.Root, token);
        token.ThrowIfCancellationRequested();
        return Compile(token, verifier: new LibraryVerifier(paths, token, repair: true));
    }

    private sealed class LibraryVerifier(ProjectPaths project, CancellationToken token, bool repair)
    {
        private readonly ProjectAssetStore _store = new(project);
        private readonly Dictionary<(string File, int Length), bool> _results = [];
        private readonly HashSet<Guid> _damaged = [];

        public bool WasDamaged(Guid id) => _damaged.Contains(id);

        public bool ValidPackage(ImportPackage package)
        {
            // Count every damaged subasset even when a single reimport repairs several.
            bool valid = true;
            foreach (var entry in package.Entries) valid &= Valid(entry);
            return valid;
        }

        public bool Valid(AssetRecord asset)
        {
            token.ThrowIfCancellationRequested();
            bool shader = asset.Kind == AssetKind.Shader;
            string file = shader ? ProjectPaths.Resolve(project.Library, asset.Blob + "/program") : _store.Location(asset);
            if (_results.TryGetValue((file, asset.Length), out bool valid)) return valid;
            try
            {
                if (shader)
                {
                    long size = 0;
                    foreach (string suffix in Suffixes)
                        size += new FileInfo(ProjectPaths.Resolve(project.Library, asset.Blob + "/program" + suffix)).Length;
                    if (size != asset.Length) throw new InvalidDataException("Unexpected shader package size.");
                    ShaderVariant.VerifyArchive(file, token);
                }
                else ArtifactWriter.Verify(file, asset, token);
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException
                or EndOfStreamException or InvalidDataException)
            {
                // Do not hide permission failures, sharing violations or cancellation.
                // A failed check must be retried after the replacement is written.
                if (repair) _damaged.Add(asset.Id);
                else _results[(file, asset.Length)] = false;
                return false;
            }
            _results[(file, asset.Length)] = true;
            return true;
        }
    }
}
