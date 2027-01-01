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
        foreach (var bad in new[] { "./item", "a//b", @"a\..\b", "/top", @"\top", "x/", "x /y", "x.", "a:b",
                     "a*b", "a?b", "a\"b", "a<b", "a>b", "a|b", "\t", "x\0y", "x\u001fy", "x\u007fy", "x\u009fy" })
            Reject<InvalidDataException>(() => ProjectPaths.Normalize(bad));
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
        start = Stopwatch.GetTimestamp();
        var current = builder.Build();
        ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Project] {current.Reused} unchanged, {ms:F2} ms, {allocated} B allocated");
        Check(current.Reused == names.Length && current.Built == 0);
        Check(previous == File.GetLastWriteTimeUtc(paths.Manifest));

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
