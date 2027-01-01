using System.Diagnostics;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using static Tests;

internal static class RescanCases
{
    internal static void Run()
    {
        using var temp = new TestDirectory();
        var paths = ProjectPaths.Create(temp.Root, "Scan");
        var builder = new ProjectBuilder(paths);
        var empty = new AssetCatalog(new(1, []));
        foreach (var bad in new[] { "", " ", "./item", "a//b", @"a\..\b", "/top", @"\top", "x/", "x /y", "x.", "a:b",
                     "a*b", "a?b", "a\"b", "a<b", "a>b", "a|b", "\t", "x\0y", "x\u001fy", "x\u007fy", "x\u009fy" })
        {
            Reject<InvalidDataException>(() => ProjectPaths.Normalize(bad));
            Reject<InvalidDataException>(() => empty.TryGet(bad.AsSpan(), out _));
        }
        for (int i = 0; i <= 255; i++)
        {
            char ch = (char)i;
            if (char.IsControl(ch)) Reject<InvalidDataException>(() => ProjectPaths.Normalize($"a{ch}b"));
        }
        Check(ProjectPaths.Normalize(@"空间\素材\动画 .v2\🎲.bin") == "空间/素材/动画 .v2/🎲.bin");
        CheckLink(paths);
        var names = Enumerable.Range(0, 256).Select(i => $"Scenes/世界/Props/Set{i % 8}/data{i}.bin").ToArray();
        foreach (var name in names)
        {
            var file = ProjectPaths.Resolve(paths.Sources, name);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, name);
        }

        var baseline = builder.Build();
        Check(baseline.Built == names.Length);
        var previous = File.GetLastWriteTimeUtc(paths.Manifest);
        var catalog = baseline.Catalog;
        Check(catalog[names[0]].Id == catalog[names[0].ToUpperInvariant().Replace('/', '\\')].Id);
        var mixed = names[0].ToUpperInvariant().Replace('/', '\\');
        Check(catalog.TryGet(mixed.AsSpan(), out var found) && found.Id == catalog[names[0]].Id);
        Check(catalog.TryGet(names[0].ToUpperInvariant().AsSpan(), out found) && found.Id == catalog[names[0]].Id);
        Check(!catalog.TryGet("not/in/catalog".AsSpan(), out _));
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        int hits = 0;
        for (int i = 0; i < 256; i++)
        foreach (var name in names)
            if (catalog.TryGet(name, out _)) hits++;
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(hits == 256 * names.Length && allocated == 0);
        Console.WriteLine($"[Path] {hits} catalog hits, {ms:F2} ms, {allocated} B allocated");

        before = GC.GetAllocatedBytesForCurrentThread();
        hits = 0;
        for (int i = 0; i < 256; i++)
        foreach (var name in names)
            if (catalog.TryGet(name.AsSpan(), out _)) hits++;
        Check(hits == 256 * names.Length && GC.GetAllocatedBytesForCurrentThread() == before);

        Span<double> times = stackalloc double[5];
        before = GC.GetTotalAllocatedBytes(precise: true);
        for (int pass = 0; pass < times.Length; pass++)
        {
            start = Stopwatch.GetTimestamp();
            var current = builder.Build();
            times[pass] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Check(current.Reused == names.Length && current.Built == 0);
        }
        allocated = (GC.GetTotalAllocatedBytes(precise: true) - before) / times.Length;
        times.Sort();
        Console.WriteLine($"[Project] {names.Length} unchanged, median {times[2]:F2} ms, {allocated} B per scan across threads");
        Check(previous == File.GetLastWriteTimeUtc(paths.Manifest));

        // Errors from concurrent reads retain path order and never replace the catalog.
        var snapshot = File.ReadAllBytes(paths.Manifest);
        string[] metadata = names.Order(StringComparer.Ordinal).Take(2)
            .Select(name => ProjectPaths.Resolve(paths.Sources, name + ".meta")).ToArray();
        var contents = metadata.Select(File.ReadAllBytes).ToArray();
        foreach (var file in metadata) File.WriteAllText(file, "{");
        string tail = ProjectPaths.Resolve(paths.Sources, "zzz.bin", out bool exists);
        Check(!exists);
        File.WriteAllText(tail, "last");
        try { builder.Build(); throw new Exception("Expected invalid import settings."); }
        catch (InvalidDataException error) { Check(error.Message.Contains(Path.GetFileName(metadata[0]), StringComparison.Ordinal)); }
        Check(snapshot.AsSpan().SequenceEqual(File.ReadAllBytes(paths.Manifest)) && !File.Exists(tail + ".meta"));
        File.WriteAllBytes(metadata[0], contents[0]);
        File.WriteAllBytes(metadata[1], contents[0]);
        Reject<InvalidDataException>(() => builder.Build());
        Check(snapshot.AsSpan().SequenceEqual(File.ReadAllBytes(paths.Manifest)));
        File.WriteAllBytes(metadata[1], contents[1]);
        var overflow = builder.Build();
        Check(overflow.Built == 1 && overflow.Reused == names.Length);
        Check(overflow.Catalog["zzz.bin"].Id == ProjectPaths.ReadJson<ImportSettings>(tail + ".meta").Id);
        Check(overflow.Catalog.Entries.Select(e => e.Path).SequenceEqual(names.Append("zzz.bin").Order(StringComparer.Ordinal)));
        ProjectPaths.Resolve(paths.Sources, "Scenes", out bool directoryIsFile);
        ProjectPaths.Resolve(paths.Sources, "zzz.bin", out exists);
        Check(!directoryIsFile && exists);
        File.Delete(tail);

        // A present blob alone cannot authorize reuse after a metadata change.
        var store = new ProjectAssetStore(paths);
        var missing = catalog[names[3]];
        File.Delete(store.Location(missing));
        Check(!store.Exists(missing));
        var rebuilt = builder.Build();
        Check(rebuilt.Built == 1 && store.Exists(missing));
        var previousSettings = ProjectPaths.ReadJson<ImportSettings>(metadata[0]);
        ProjectPaths.WriteAtomic(metadata[0], System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            previousSettings with { Srgb = !previousSettings.Srgb }, ProjectPaths.Json));
        var edited = builder.Build();
        Check(edited.Built == 1 && edited.Catalog[previousSettings.Id].Revision != catalog[previousSettings.Id].Revision);

        string changed = ProjectPaths.Resolve(paths.Sources, names[0]);
        var time = File.GetLastWriteTimeUtc(changed);
        File.WriteAllText(changed, names[0].Replace("data0", "dataX"));
        File.SetLastWriteTimeUtc(changed, time);
        Check(builder.Build().Built == 1);
        var renamed = names[1] + ".bin";
        builder.Move(names[1], renamed);
        File.Delete(ProjectPaths.Resolve(paths.Sources, names[2]));
        Check(builder.Build().Built == 0);
        var disk = AssetCatalog.Open(paths);
        Check(!disk.TryGet(names[1], out _) && !disk.TryGet(names[2], out _));
        Check(disk[renamed].Id == catalog[names[1]].Id && disk[names[0]].Blob != catalog[names[0]].Blob);
    }

    private static void CheckLink(ProjectPaths paths)
    {
        var link = Path.Combine(paths.Sources, "alias");
        try { Directory.CreateSymbolicLink(link, paths.Library); }
        catch (Exception error) when (OperatingSystem.IsWindows() &&
            (error is UnauthorizedAccessException || error is IOException && (error.HResult & 0xffff) == 1314))
        {
            Console.WriteLine("[Path] Symbolic link creation denied by Windows.");
            return;
        }
        try { Reject<InvalidDataException>(() => ProjectPaths.Resolve(paths.Sources, "alias/file.bin")); }
        finally { Directory.Delete(link); }
    }
}
