using System.IO.Compression;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using static Tests;

internal static class CookingCases
{
    internal static void Run()
    {
        using var temp = new TestDirectory();
        var project = StarterProject.Create(temp.Root);
        var builder = new ProjectBuilder(project);
        var catalog = builder.Build().Catalog;
        var store = new ProjectAssetStore(project);
        var destination = Path.Combine(temp.Root, "nested", "Game");

        foreach (var path in new[] { "Textures/Weave.png", "Coral.material", "Cube.prefab", project.Settings.StartupScene! })
        {
            var record = catalog[path];
            var file = store.Location(record);
            var original = File.ReadAllBytes(file);
            var damaged = record.Storage == AssetStorage.Legacy
                ? File.ReadAllBytes(ProjectPaths.Resolve(project.Sources, path)) : original.ToArray();
            damaged[damaged.Length / 2] ^= 0x80;
            // Corrupt the uncompressed payload. Changing a Brotli representation alone
            // can still produce the exact same content.
            Fail(record.Storage == AssetStorage.Legacy ? Encode(damaged) : damaged);
            if (record.Kind == AssetKind.Material)
            {
                Fail(original[..^1]);
                Fail([.. original, 0xff]);
                Fail(Encode(new byte[record.Length + 1]));
                Fail(Encode(new byte[record.Length - 1]));
            }

            void Fail(byte[] bytes)
            {
                File.WriteAllBytes(file, bytes);
                try
                {
                    Reject<InvalidDataException>(() => builder.Cook(destination), path);
                    Check(!Directory.Exists(destination));
                    Check(!Directory.EnumerateDirectories(temp.Root, ".toy-build-*", SearchOption.AllDirectories).Any());
                }
                finally { File.WriteAllBytes(file, original); }
            }
        }

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Reject<OperationCanceledException>(() => builder.Cook(destination, canceled.Token));
        Reject<OperationCanceledException>(() => builder.PublishWindowsAsync(destination, canceled.Token).GetAwaiter().GetResult());
        Reject<OperationCanceledException>(() => builder.PublishWindowsAsync(destination, canceled.Token, true).GetAwaiter().GetResult());
        Check(!Directory.Exists(destination));
        Reject<IOException>(() => builder.Cook(Path.Combine(project.Sources, "Build")));
        // Exercise both repeated output drains and additional input blocks.
        Random random = new(32);
        string padding = new(Enumerable.Range(0, 512 * 1024).Select(_ => " \t\n\r"[random.Next(4)]).ToArray());
        var prefab = ProjectPaths.Resolve(project.Sources, "Cube.prefab");
        File.AppendAllText(prefab, padding + new string(' ', 512 * 1024));
        builder.Cook(destination);
        var game = new ProjectPaths(destination);
        Check(AssetCatalog.Open(game)["Textures/Weave.png"].Blob == catalog["Textures/Weave.png"].Blob);
        Reject<IOException>(() => builder.Cook(destination));
        Check(File.Exists(game.Manifest));
        using var shipped = new AssetManager(game);
        var cube = shipped.Catalog["Cube.prefab"];
        Check(new FileInfo(new ProjectAssetStore(game).Location(cube)).Length > 64 * 1024);
        using var lease = shipped.Acquire(cube.Id);
        Check(lease.Value.AsSpan().SequenceEqual(File.ReadAllBytes(prefab)));

        static byte[] Encode(byte[] payload)
        {
            using var output = new MemoryStream();
            using (var encoder = new BrotliStream(output, CompressionLevel.Fastest, true)) encoder.Write(payload);
            return output.ToArray();
        }
    }
}
