using System.Diagnostics;
using System.Security.Cryptography;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using static Tests;

internal static class RawImportCases
{
    internal static void Run()
    {
        using var temp = new TestDirectory();
        var project = ProjectPaths.Create(temp.Root, "Raw");
        var builder = new ProjectBuilder(project);
        string source = Path.Combine(project.Sources, "mesh.bin");
        string include = Path.Combine(project.Sources, "a.inc");
        File.WriteAllBytes(include, []);
        var empty = builder.Build().Catalog["a.inc"];
        Check(empty.Length == 0 && empty.Kind == AssetKind.Include);
        var bytes = new byte[12 * 1024 * 1024 + 17];
        new Random(512).NextBytes(bytes);
        File.WriteAllBytes(source, bytes);
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        var result = builder.Build();
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Raw asset] {bytes.Length} B, {ms:F2} ms, {allocated} B allocated");
        Check(allocated < 1024 * 1024);
        var record = result.Catalog["mesh.bin"];
        Check(record.Storage == AssetStorage.Legacy && record.Length == bytes.Length);
        Check(record.Blob == Convert.ToHexString(SHA256.HashData(bytes)));
        Check(result.Built == 1 && result.Reused == 1);
        using (var assets = new AssetManager(project))
        {
            using var lease = assets.Acquire(record.Id);
            using var zero = assets.Acquire(empty.Id);
            Check(lease.Value.AsSpan().SequenceEqual(bytes) && zero.Value.Length == 0);
        }
        File.Copy(source, Path.Combine(project.Sources, "second.bin"));
        Check(builder.Build().Catalog["second.bin"].Blob == record.Blob);
        Check(Directory.GetFiles(project.Library, "*.br").Length == 2 && builder.Build().Reused == 3);

        // Change the next source after discovery but before compression, including an equal-length edit.
        byte[] manifest = File.ReadAllBytes(project.Manifest);
        foreach (var replacement in new byte[][] { [1], [9, 8, 7, 6, 5], [4, 3, 2, 1] })
        {
            File.WriteAllBytes(source, [1, 2, 3, 4]);
            var racing = new ProjectBuilder(project, new DuringImport(() => File.WriteAllBytes(source, replacement)));
            Reject<IOException>(() => racing.Build());
            Check(File.ReadAllBytes(project.Manifest).AsSpan().SequenceEqual(manifest));
            Check(Directory.GetFiles(project.Library, "*.br").Length == 2);
            Check(!Directory.EnumerateFiles(project.Library, "*.tmp", SearchOption.AllDirectories).Any());
        }
        Check(builder.Build().Catalog[record.Id].Blob == Convert.ToHexString(SHA256.HashData(new byte[] { 4, 3, 2, 1 })));
    }

    private sealed class DuringImport(Action action) : IAssetImporter
    {
        public AssetKind Kind => AssetKind.Include;
        public string Version => "test";
        public IEnumerable<string> Dependencies(string file)
        {
            action();
            return [];
        }
        public byte[] Import(string file, ImportSettings settings, Func<string, Guid> resolve) => File.ReadAllBytes(file);
    }
}
