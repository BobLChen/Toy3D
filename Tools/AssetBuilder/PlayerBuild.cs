using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Toy3D.Scenes;

namespace Toy3D.Assets.Build;

public sealed partial class ProjectBuilder
{
    // Resolve the engine from the built tool, never from the editable game project.
    public async Task<string> PublishWindowsAsync(string output, CancellationToken token = default)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Build on Windows x64.");
        var target = new DirectoryInfo(output);
        if (target.Exists || File.Exists(target.FullName) || target.Parent == null)
            throw new IOException("Choose a new output folder.");
        for (var next = target; next != null; next = next.Parent)
        {
            if (next.Exists && next.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Output paths cannot follow links.");
            if (new[] { paths.Sources, paths.Imported, paths.Library }.Contains(next.FullName, StringComparer.OrdinalIgnoreCase))
                throw new IOException("Build outside Assets, Imported and Library.");
        }
        string player = typeof(ProjectBuilder).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "PlayerProject").Value!;
        if (!File.Exists(player)) throw new FileNotFoundException("Rebuild AssetBuilder in the engine checkout.", player);
        target.Parent.Create();
        var staging = target.Parent.CreateSubdirectory(".toy-build-" + Guid.NewGuid().ToString("N"));
        try
        {
            await Task.Run(() => Cook(Path.Combine(staging.FullName, "Content"), token), token);
            var info = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = Path.GetDirectoryName(player)!, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                ArgumentList = { "publish", player, "-c", "Release", "-r", "win-x64", "--self-contained",
                    "-p:DebugType=None", "-p:Toy3DShipping=true", "-o", staging.FullName, "-v:q" },
            };
            using var process = Process.Start(info) ?? throw new IOException("Cannot run dotnet publish.");
            using var cancel = token.Register(() => { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } });
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            string log = await stderr + await stdout;
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new IOException($"Player build failed. {log[..Math.Min(2048, log.Length)]}");
            foreach (var file in new[] { "Toy3D.exe", "coreclr.dll", "Toy3D.PhysX.dll", "resources/mesh.variants" })
                if (!File.Exists(ProjectPaths.Resolve(staging.FullName, file))) throw new IOException($"Missing {file}.");
            GameRelease.Create(staging.FullName);
            Directory.Move(staging.FullName, target.FullName);
            return Path.Combine(target.FullName, "Toy3D.exe");
        }
        finally
        {
            staging.Refresh();
            if (staging.Exists && !staging.Attributes.HasFlag(FileAttributes.ReparsePoint)) staging.Delete(recursive: true);
        }
    }

    public void Cook(string destination, CancellationToken token = default)
    {
        if (Directory.Exists(destination) || File.Exists(destination)) throw new IOException("Content folder already exists.");
        string start = paths.Settings.StartupScene ?? throw new InvalidDataException("Set the startup scene first.");
        var catalog = Build(token).Catalog;
        if (catalog[start].Kind != AssetKind.Scene) throw new InvalidDataException("Expected a startup scene.");
        var store = new ProjectAssetStore(paths);
        var shipped = new Dictionary<Guid, AssetRecord>();
        var copied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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
            if (asset.Kind == AssetKind.Shader)
                foreach (var suffix in Suffixes) Copy(ProjectPaths.Resolve(paths.Library, asset.Blob + "/program" + suffix));
            else Copy(store.Location(asset));
        }
        void Copy(string source)
        {
            if (!copied.Add(source)) return;
            string target = ProjectPaths.Resolve(destination, Path.GetRelativePath(paths.Root, source));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target);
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
            using var lease = assets.Acquire(scene.Id);
            using var world = SceneWorld.Deserialize(lease.Value);
            world.Validate();
        }
    }
}
