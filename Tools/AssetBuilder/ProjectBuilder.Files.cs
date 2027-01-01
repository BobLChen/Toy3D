namespace Toy3D.Assets.Build;

public sealed partial class ProjectBuilder
{
    // The editor, file watcher and standalone build tools may each create their own
    // builder. Serialize edits per project in this process, without retaining closed projects.
    private sealed class ProjectEdit : IDisposable
    {
        private static readonly Dictionary<string, ProjectEdit> Active = new(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        private readonly string _root;
        private readonly int _owner = Environment.CurrentManagedThreadId;
        private TaskCompletionSource? _completion;

        public ProjectEdit(string root, CancellationToken token = default)
        {
            _root = Path.TrimEndingDirectorySeparator(root);
            while (true)
            {
                Task pending;
                lock (Active)
                {
                    token.ThrowIfCancellationRequested();
                    if (Active.TryAdd(_root, this)) return;
                    var current = Active[_root];
                    if (current._owner == _owner)
                        throw new InvalidOperationException("Cannot edit a project from inside its own import.");
                    pending = (current._completion ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
                }
                pending.Wait(token);
            }
        }

        public void Dispose()
        {
            lock (Active)
            {
                Active.Remove(_root);
                _completion?.SetResult();
            }
        }
    }

    private static bool Ignored(string file) =>
        file.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
        file.EndsWith(".toyinvite", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".toyaccount", StringComparison.OrdinalIgnoreCase) ||
        file.EndsWith(".toylobby", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".toyprofile", StringComparison.OrdinalIgnoreCase) ||
        file.EndsWith(".toylive", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".rdc", StringComparison.OrdinalIgnoreCase);

    public void Move(string from, string to) => Relocate(from, to, null, false);
    public void Move(AssetRecord asset, string to) => Relocate(asset.Path, to, asset.Id, false);
    public void MoveToTrash(AssetRecord asset) => Relocate(asset.Path, asset.Path, asset.Id, true);

    private void Relocate(string from, string to, Guid? expected, bool trash)
    {
        from = ProjectPaths.Normalize(from);
        to = ProjectPaths.Normalize(to);
        if (Ignored(from) || Ignored(to) || from.EndsWith(IndexSuffix, StringComparison.OrdinalIgnoreCase) ||
            to.EndsWith(IndexSuffix, StringComparison.OrdinalIgnoreCase) || KindOf(from) != KindOf(to) ||
            TextureGraph.IsSource(from) != TextureGraph.IsSource(to) || ShaderGraph.IsSource(from) != ShaderGraph.IsSource(to))
            throw new IOException("Invalid asset move.");

        using var edit = new ProjectEdit(paths.Root);
        string root = paths.Sources;
        string destination = trash ? $"Trash/{expected:N}/{to}" : to;
        string source = ProjectPaths.Resolve(root, from);
        string meta = ProjectPaths.Resolve(root, from + ".meta");
        string receipt = ProjectPaths.Resolve(root, from + IndexSuffix);
        bool linked = File.Exists(source), indexed = File.Exists(receipt), metadata = File.Exists(meta);
        if (!linked && !indexed || linked && !metadata)
            throw new FileNotFoundException("Missing asset or metadata.", from);
        if (expected is { } id && (metadata && ProjectPaths.ReadJson<ImportSettings>(meta).Id != id ||
            indexed && ImportPackage.Open(paths, from, receipt).Id != id))
            throw new IOException("Asset identity changed. Refresh the project before moving this asset.");

        var plan = new List<(string Source, string Target)>(3);
        void Plan(string file, string suffix, bool present)
        {
            string target = ProjectPaths.Resolve(trash ? paths.Root : root, destination + suffix);
            if (Path.Exists(target) || Directory.Exists(file)) throw new IOException("Asset path already in use.");
            if (present) plan.Add((file, target));
        }
        Plan(source, "", linked);
        Plan(meta, ".meta", metadata);
        Plan(receipt, IndexSuffix, indexed);
        Directory.CreateDirectory(Path.GetDirectoryName(plan[0].Target)!);
        int moved = 0;
        try
        {
            foreach (var part in plan)
            {
                File.Move(part.Source, part.Target);
                moved++;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            List<Exception>? failures = null;
            while (moved > 0)
            {
                var part = plan[--moved];
                try { File.Move(part.Target, part.Source); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    (failures ??= [error]).Add(e);
                }
            }
            if (failures != null) throw new AggregateException("Asset move rollback was incomplete.", failures);
            throw;
        }
    }
}
