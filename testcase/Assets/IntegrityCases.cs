using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using static Tests;

internal static class IntegrityCases
{
    internal static void Run()
    {
        using var temp = new TestDirectory();
        var project = StarterProject.Create(temp.Root);
        var builder = new ProjectBuilder(project, new WatchImporter());
        var store = new ProjectAssetStore(project);
        var clip = new ModelAnimation(0, 1, [new(0, TrackType.Position, "", [new(0, Vector4.One, 0)])]);
        File.WriteAllBytes(Path.Combine(project.Sources, "Loop.anim"), JsonSerializer.SerializeToUtf8Bytes(clip,
            new JsonSerializerOptions(ProjectPaths.Json) { IncludeFields = true }));
        File.WriteAllText(Path.Combine(project.Sources, "Shared.inc"), "shared input");
        var data = new byte[4 * 1024 * 1024];
        new Random(17).NextBytes(data);
        File.WriteAllBytes(Path.Combine(project.Sources, "A.dat"), data);
        File.WriteAllBytes(Path.Combine(project.Sources, "B.dat"), data);
        var catalog = builder.Build().Catalog;
        var manifest = File.ReadAllBytes(project.Manifest);
        var assets = catalog.Entries.ToArray();
        Check(builder.CheckLibrary().Length == 0);
        Check(catalog["A.dat"].Blob == catalog["B.dat"].Blob);
        var untouched = store.Location(catalog["Cube.prefab"]);
        var date = File.GetLastWriteTimeUtc(untouched);
        var originals = assets.Select(store.Location).Distinct().ToDictionary(name => name, File.ReadAllBytes);
        string[] affected = ["A.dat", "B.dat", "Shared.inc", "Loop.anim", "Textures/Weave.png", "Coral.material"];
        foreach (var name in affected.Select(p => store.Location(catalog[p])).Distinct())
        {
            var bytes = originals[name].ToArray();
            bytes[bytes.Length / 2] ^= 0x80;
            File.WriteAllBytes(name, bytes);
        }
        File.Delete(store.Location(catalog["Coral.material"]));
        var damaged = builder.CheckLibrary();
        Check(damaged.Select(a => a.Path).ToHashSet().SetEquals(affected));
        Check(!File.Exists(store.Location(catalog["Coral.material"])) && File.ReadAllBytes(project.Manifest).SequenceEqual(manifest));
        using (var stop = new CancellationTokenSource())
        {
            stop.Cancel();
            Reject<OperationCanceledException>(() => builder.CheckLibrary(stop.Token));
            Reject<OperationCanceledException>(() => builder.RepairLibrary(stop.Token));
        }

        var repair = builder.RepairLibrary();
        Check(repair.Built + repair.Reused == assets.Length && repair.Built == affected.Length - 1);
        foreach (var (path, bytes) in originals) Check(File.ReadAllBytes(path).SequenceEqual(bytes));
        Check(File.ReadAllBytes(project.Manifest).SequenceEqual(manifest) && File.GetLastWriteTimeUtc(untouched) == date);
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        var faults = builder.CheckLibrary();
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long memory = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Integrity] {assets.Length} records, {originals.Count} files, {ms:F2} ms, {memory} B, {repair.Built} rebuilt");
        Check(faults.Length == 0 && memory < data.Length / 2 && builder.RepairLibrary().Built == 0);

        // An imported file can outlive its source. A bad blob is not recoverable from a receipt alone.
        string texture = "Textures/Weave.png";
        string png = ProjectPaths.Resolve(project.Sources, texture);
        string imported = store.Location(catalog[texture]);
        var raw = File.ReadAllBytes(png);
        File.Delete(png);
        Check(builder.RepairLibrary().Built == 0);
        File.WriteAllBytes(imported, new byte[originals[imported].Length]);
        Reject<InvalidDataException>(() => builder.RepairLibrary());
        Check(builder.CheckLibrary().Single().Path == texture && File.ReadAllBytes(project.Manifest).SequenceEqual(manifest));
        File.WriteAllBytes(png, raw);
        Check(builder.RepairLibrary().Built == 1 && builder.CheckLibrary().Length == 0);
        Check(File.ReadAllBytes(imported).SequenceEqual(originals[imported]));

        // A valid compressed stream with trailing data must not be accepted as a valid blob.
        string shared = store.Location(catalog["Shared.inc"]);
        using (var extra = File.Open(shared, FileMode.Append)) extra.WriteByte(0);
        Check(builder.CheckLibrary().Single().Path == "Shared.inc");
        Check(builder.RepairLibrary().Built == 1 && File.ReadAllBytes(shared).SequenceEqual(originals[shared]));
    }
}
