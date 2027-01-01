using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Toy3D.Scenes;
using Toy3D.Shaders;

namespace Toy3D.Assets.Build;

public sealed partial class ProjectBuilder
{
    // Resolve the engine from the built tool, never from the editable game project.
    public Task<string> PublishWindowsAsync(string output, CancellationToken token = default) =>
        PublishWindowsAsync(output, token, readyToRun: false);

    /// <summary>Optionally precompile the self-contained player as a composite ReadyToRun image.</summary>
    public Task<string> PublishWindowsAsync(string output, CancellationToken token, bool readyToRun) =>
        Task.Run(() => PublishPlayer(output, token, readyToRun), token);

    private async Task<string> PublishPlayer(string output, CancellationToken token, bool readyToRun)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Build on Windows x64.");
        token.ThrowIfCancellationRequested();
        using var publication = new Publication(paths, output);
        string player = typeof(ProjectBuilder).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "PlayerProject").Value!;
        if (!File.Exists(player)) throw new FileNotFoundException("Rebuild AssetBuilder in the engine checkout.", player);
        var staging = publication.Staging;
        CookInto(Path.Combine(staging.FullName, "Content"), token);
        token.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(player)!, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "publish", player, "-c", "Release", "-r", "win-x64", "--self-contained",
                "-p:DebugType=None", "-p:Toy3DShipping=true", "-o", staging.FullName, "-v:q" },
        };
        if (readyToRun)
        {
            info.ArgumentList.Add("-p:PublishReadyToRun=true");
            info.ArgumentList.Add("-p:PublishReadyToRunComposite=true");
        }
        using var process = Process.Start(info) ?? throw new IOException("Cannot run dotnet publish.");
        using var cancel = token.Register(() => { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } });
        var stdout = ReadBuildLog(process.StandardOutput);
        var stderr = ReadBuildLog(process.StandardError);
        await process.WaitForExitAsync();
        string log = await stderr + await stdout;
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new IOException($"Player build failed. {log[..Math.Min(2048, log.Length)]}");
        foreach (var file in new[] { "Toy3D.exe", "coreclr.dll", "Toy3D.PhysX.dll", "resources/mesh.variants" })
            if (!File.Exists(ProjectPaths.Resolve(staging.FullName, file))) throw new IOException($"Missing {file}.");
        if (readyToRun && !File.Exists(ProjectPaths.Resolve(staging.FullName, "Toy3D.r2r.dll")))
            throw new IOException("The requested composite ReadyToRun image was not produced.");
        GameRelease.Create(staging.FullName, token);
        publication.Commit(token);
        return Path.Combine(publication.Target, "Toy3D.exe");
    }

    // Keep draining both pipes to avoid blocking the child, but retain only the
    // prefix of each stream that can reach the diagnostic shown in the editor.
    private static async Task<string> ReadBuildLog(StreamReader reader)
    {
        const int limit = 2048;
        var buffer = new char[2 * limit];
        int kept = 0, read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(kept, limit))) != 0)
            kept = Math.Min(limit, kept + read);
        return new(buffer, 0, kept);
    }

    // Stage beside the target so a failed validation or cancellation never leaves
    // a visible half-build, and a concurrent publisher cannot be overwritten.
    private sealed class Publication : IDisposable
    {
        public string Target { get; }
        public DirectoryInfo Staging { get; }
        private bool _committed;

        public Publication(ProjectPaths project, string output)
        {
            var target = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(output)));
            if (target.Exists || File.Exists(target.FullName) || target.Parent == null)
                throw new IOException("Choose a new output folder.");
            string[] inputs = [project.Sources, project.Imported, project.Library];
            for (var next = target; next != null; next = next.Parent)
            {
                if (next.Attributes != (FileAttributes)(-1) && next.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Output paths cannot follow links.");
                if (inputs.Contains(next.FullName, StringComparer.OrdinalIgnoreCase))
                    throw new IOException("Build outside Assets, Imported and Library.");
            }
            Target = target.FullName;
            target.Parent.Create();
            Staging = target.Parent.CreateSubdirectory(".toy-build-" + Guid.NewGuid().ToString("N"));
        }

        public void Commit(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Directory.Move(Staging.FullName, Target);
            _committed = true;
        }

        public void Dispose()
        {
            if (_committed) return;
            Staging.Refresh();
            if (Staging.Exists && !Staging.Attributes.HasFlag(FileAttributes.ReparsePoint)) Staging.Delete(recursive: true);
        }
    }

    public void Cook(string destination, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var publication = new Publication(paths, destination);
        CookInto(publication.Staging.FullName, token);
        publication.Commit(token);
    }

    private void CookInto(string destination, CancellationToken token)
    {
        string start = paths.Settings.StartupScene ?? throw new InvalidDataException("Set the startup scene first.");
        var catalog = Build(token).Catalog;
        if (catalog[start].Kind != AssetKind.Scene) throw new InvalidDataException("Expected a startup scene.");
        var store = new ProjectAssetStore(paths);
        var shipped = new Dictionary<Guid, AssetRecord>();
        var copied = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in catalog.Entries.Where(a => a.Kind is AssetKind.Scene or AssetKind.Prefab or AssetKind.Material))
            Include(root);
        void Include(AssetRecord asset)
        {
            token.ThrowIfCancellationRequested();
            // Shader includes have already been compiled into the program.
            if (asset.Kind == AssetKind.Include || shipped.ContainsKey(asset.Id)) return;
            var inputs = asset.Dependencies.Select(id => catalog[id]).Where(a => a.Kind != AssetKind.Include).ToArray();
            foreach (var child in inputs) Include(child);
            shipped.Add(asset.Id, asset with { Dependencies = inputs.Select(a => a.Id).ToArray() });
            bool shader = asset.Kind == AssetKind.Shader;
            string source = shader ? ProjectPaths.Resolve(paths.Library, asset.Blob + "/program") : store.Location(asset);
            if (!copied.TryAdd(source, asset.Length))
            {
                if (copied[source] != asset.Length) throw new InvalidDataException("Conflicting asset lengths.");
                return;
            }
            string target = ProjectPaths.Resolve(destination, Path.GetRelativePath(paths.Root, source));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (shader)
            {
                long size = 0;
                foreach (var suffix in Suffixes)
                {
                    var file = ProjectPaths.Resolve(paths.Library, asset.Blob + "/program" + suffix);
                    size += new FileInfo(file).Length;
                    if (size > asset.Length) throw new InvalidDataException("Oversized shader package.");
                    File.Copy(file, target + suffix);
                }
                if (size != asset.Length) throw new InvalidDataException("Truncated shader package.");
                ShaderVariant.VerifyArchive(target, token);
            }
            else ArtifactWriter.CopyVerified(source, target, asset, token);
        }
        Directory.CreateDirectory(ProjectPaths.Resolve(destination, "Library"));
        ProjectPaths.WriteAtomic(ProjectPaths.Resolve(destination, ProjectPaths.SettingsFile),
            JsonSerializer.SerializeToUtf8Bytes(paths.Settings, ProjectPaths.Json));
        var game = new ProjectPaths(destination);
        if (File.Exists(ProjectPaths.Resolve(paths.Root, InputActions.FileName)))
        {
            var actions = new InputActions();
            actions.Load(paths);
            actions.Save(game);
        }
        var manifest = new AssetManifest(1, shipped.Values.OrderBy(a => a.Path, StringComparer.Ordinal).ToArray());
        ProjectPaths.WriteAtomic(game.Manifest, JsonSerializer.SerializeToUtf8Bytes(manifest, ProjectPaths.Json));
        using var assets = new AssetManager(game, 0);
        foreach (var scene in assets.Catalog.Entries.Where(a => a.Kind == AssetKind.Scene))
        {
            token.ThrowIfCancellationRequested();
            using var lease = assets.Acquire(scene.Id);
            using var world = SceneWorld.Deserialize(lease.Value);
            world.Validate();
        }
    }
}
