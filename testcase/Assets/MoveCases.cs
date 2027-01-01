using Toy3D.Assets;
using Toy3D.Assets.Build;
using static Tests;

internal static class MoveCases
{
    public static void Run()
    {
        using var temp = new TestDirectory();
        var paths = ProjectPaths.Create(temp.Root, "Moves");
        var builder = new ProjectBuilder(paths);
        string FileAt(string path) => ProjectPaths.Resolve(paths.Sources, path);
        const string path = "note.bin";
        File.WriteAllText(FileAt(path), "payload");
        var item = builder.Build().Catalog[path];
        foreach (string suffix in new[] { ".tmp", ".toyimport", ".meta", ".toyinvite", ".toyaccount", ".toylobby",
            ".toyprofile", ".toylive", ".rdc" })
        {
            string reserved = "saved" + suffix.ToUpperInvariant();
            Reject<IOException>(() => builder.Move(path, reserved));
            Check(File.Exists(FileAt(path)) && File.Exists(FileAt(path + ".meta")));
            Check(!File.Exists(FileAt(reserved)) && !File.Exists(FileAt(reserved + ".meta")));
            File.WriteAllText(FileAt(reserved), "private");
            Reject<IOException>(() => builder.Move(reserved, "leak.bin"));
            Check(File.ReadAllText(FileAt(reserved)) == "private");
            File.Delete(FileAt(reserved));
        }
        Check(builder.Build().Catalog[item.Id].Path == path);

        foreach (string suffix in new[] { "", ".meta", ".toyimport" })
        {
            string conflict = FileAt("taken.bin" + suffix);
            Directory.CreateDirectory(conflict);
            Reject<IOException>(() => builder.Move(item, "taken.bin"));
            Check(File.ReadAllText(FileAt(path)) == "payload" && File.Exists(FileAt(path + ".meta")));
            Directory.Delete(conflict);
            File.WriteAllText(conflict, "preserve");
            Reject<IOException>(() => builder.Move(item, "taken.bin"));
            Check(File.ReadAllText(conflict) == "preserve" && File.Exists(FileAt(path)));
            File.Delete(conflict);
        }
        Reject<InvalidDataException>(() => builder.Move(item, "../escape.bin"));
        var stale = item with { Id = Guid.NewGuid() };
        Reject<IOException>(() => builder.Move(stale, "other.bin"));
        Reject<IOException>(() => builder.MoveToTrash(stale));
        Check(!Directory.Exists(Path.Combine(paths.Root, "Trash")));
        if (OperatingSystem.IsWindows())
        {
            using var held = File.OpenRead(FileAt(path + ".meta"));
            Reject<IOException>(() => builder.Move(item, "other.bin"));
            Check(File.ReadAllText(FileAt(path)) == "payload" && !File.Exists(FileAt("other.bin")));
        }
        Check(builder.Build().Catalog[item.Id].Path == path);
        builder.MoveToTrash(item);
        string trash = ProjectPaths.Resolve(paths.Root, $"Trash/{item.Id:N}/{path}");
        Check(File.ReadAllText(trash) == "payload" && File.Exists(trash + ".meta"));
        Check(!builder.Build().Catalog.TryGet(item.Id, out _));
        CheckImports(temp.Root);
        Concurrency(paths);
    }

    private static void CheckImports(string root)
    {
        var paths = StarterProject.Create(Path.Combine(root, "Textures"));
        var builder = new ProjectBuilder(paths);
        var linked = builder.Build().Catalog["Textures/Grid.png"];
        string FileAt(string path) => ProjectPaths.Resolve(paths.Sources, path);
        var imported = builder.Import(FileAt(linked.Path), "Maps/Copy.png");
        builder.Move(imported, "Maps/Renamed.png");
        var updated = builder.Build().Catalog[imported.Id];
        Check(updated.Path == "Maps/Renamed.png" && updated.Blob == imported.Blob);
        Check(!File.Exists(FileAt(imported.Path + ".toyimport")) && !File.Exists(FileAt(updated.Path)));
        Reject<IOException>(() => builder.MoveToTrash(updated with { Id = Guid.NewGuid() }));
        builder.MoveToTrash(updated);
        Check(File.Exists(ProjectPaths.Resolve(paths.Root, $"Trash/{imported.Id:N}/{updated.Path}.toyimport")));
        Check(!builder.Build().Catalog.TryGet(imported.Id, out _));

        if (OperatingSystem.IsWindows())
        {
            using var held = File.OpenRead(FileAt(linked.Path + ".toyimport"));
            Reject<IOException>(() => builder.Move(linked, "Maps/Rollback.png"));
            foreach (string suffix in new[] { "", ".meta", ".toyimport" })
                Check(File.Exists(FileAt(linked.Path + suffix)) && !File.Exists(FileAt("Maps/Rollback.png" + suffix)));
        }
        File.Delete(FileAt(linked.Path));
        var detached = builder.Build().Catalog[linked.Id];
        builder.Move(detached, "Maps/New.png");
        foreach (string suffix in new[] { ".meta", ".toyimport" })
            Check(!File.Exists(FileAt(linked.Path + suffix)) && File.Exists(FileAt("Maps/New.png" + suffix)));
        Check(builder.Build().Catalog["Maps/New.png"].Id == linked.Id);
        Check(ProjectPaths.ReadJson<ImportSettings>(FileAt("Maps/New.png.meta")).Id == linked.Id);
    }

    private static void Concurrency(ProjectPaths paths)
    {
        var other = new ProjectBuilder(new ProjectPaths(paths.Root + Path.DirectorySeparatorChar));
        const string from = "data.bin", to = "Items/data.bin";
        File.WriteAllText(ProjectPaths.Resolve(paths.Sources, from), "data");
        File.WriteAllText(ProjectPaths.Resolve(paths.Sources, "a.inc"), "include");
        using var entered = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        using var moving = new ManualResetEventSlim();
        bool reentry = false;
        var builder = new ProjectBuilder(paths, new Probe(() =>
        {
            try { other.Move(from, to); }
            catch (InvalidOperationException) { reentry = true; }
            entered.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Importer not released.");
        }));
        var build = Task.Run(() => builder.Build());
        Task move;
        try
        {
            Check(entered.Wait(TimeSpan.FromSeconds(10)));
            Check(reentry, "Import callbacks must not mutate their own project");
            using var canceled = new CancellationTokenSource(50);
            Reject<OperationCanceledException>(() => other.Build(canceled.Token));
            move = Task.Run(() => { moving.Set(); other.Move(from, to); });
            Check(moving.Wait(TimeSpan.FromSeconds(5)) && !move.Wait(100));
            Check(File.Exists(ProjectPaths.Resolve(paths.Sources, from)));
        }
        finally { resume.Set(); }
        var first = build.GetAwaiter().GetResult().Catalog;
        move.GetAwaiter().GetResult();
        var second = other.Build().Catalog;
        Check(!first.TryGet(to, out _) && !second.TryGet(from, out _) && first[from].Id == second[to].Id);
    }

    private sealed class Probe(Action action) : IAssetImporter
    {
        public AssetKind Kind => AssetKind.Include;
        public string Version => "1";
        public IEnumerable<string> Dependencies(string file) { action(); return []; }
        public byte[] Import(string file, ImportSettings settings, Func<string, Guid> resolve) => File.ReadAllBytes(file);
    }
}
