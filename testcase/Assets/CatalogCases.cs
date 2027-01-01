using System.Diagnostics;
using System.Text.Json;
using Toy3D.Assets;
using static Tests;

internal static class CatalogCases
{
    private static readonly string Digest = new('a', 64);

    private static AssetRecord Record(int index, params Guid[] references) =>
        new(new Guid(index + 1, 0, 0, new byte[8]), $"group/{index}.bin", AssetKind.Binary, Digest, Digest, 1, references);

    internal static void Run()
    {
        const int roots = 1024, fanout = 16;
        var assets = new AssetRecord[roots * (1 + fanout)];
        for (int i = 0; i < roots; i++) assets[i] = Record(i);
        for (int i = roots; i < assets.Length; i++) assets[i] = Record(i, assets[i % roots].Id);
        var catalog = new AssetCatalog(new(1, assets));
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        Check(catalog.Dependents(assets[0].Id).Count() == fanout);
        double cold = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        long before = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        int found = 0;
        for (int i = 0; i < roots; i++) found += catalog.Dependents(assets[i].Id).Count();
        double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(found == roots * fanout && allocated == 0);
        Console.WriteLine($"[catalog] {assets.Length} entries, first query {cold:F3} ms, {bytes} B, {roots} queries {elapsed:F3} ms, {allocated} B");
        Check(!catalog.Dependents(Guid.Empty).Any());

        var chain = new AssetRecord[129];
        chain[0] = Record(0);
        for (int i = 1; i < chain.Length; i++) chain[i] = Record(i, chain[i - 1].Id);
        _ = new AssetCatalog(new(1, chain[..128]));
        _ = new AssetCatalog(new(1, chain[..128].Reverse().ToArray()));
        Reject<InvalidDataException>(() => new AssetCatalog(new(1, chain.Reverse().ToArray())));
        Reject<InvalidDataException>(() => new AssetCatalog(new(1, chain)));
        var random = new Random(908);
        for (int i = 0; i < 32; i++)
        {
            var valid = chain[..128];
            random.Shuffle(valid);
            _ = new AssetCatalog(new(1, valid));
            var invalid = chain.ToArray();
            random.Shuffle(invalid);
            Reject<InvalidDataException>(() => new AssetCatalog(new(1, invalid)));
        }

        var leaf = Record(0);
        Guid[] source = [leaf.Id];
        var a = Record(1, source);
        var b = Record(2, leaf.Id, a.Id, leaf.Id);
        var c = Record(3) with { Dependencies = [leaf.Id, b.Id, a.Id] };
        source[0] = a.Id;
        a.Dependencies[0] = b.Id;
        Check(a.Dependencies.SequenceEqual([leaf.Id]));
        var manifest = new AssetManifest(1, [c, leaf, b, a]);
        var roundTrip = JsonSerializer.Deserialize<AssetManifest>(JsonSerializer.Serialize(manifest))!;
        var shared = new AssetCatalog(roundTrip);
        Check(shared.Matches(manifest) && shared.Matches(roundTrip));
        Check(!shared.Matches(null!) && !shared.Matches(new(2, manifest.Entries)));
        Check(!shared.Matches(new(1, [c, a, leaf, b])) && !shared.Matches(new(1, [c, leaf, b])));
        foreach (var changed in new AssetRecord[]
        {
            null!, c with { Id = Guid.NewGuid() }, c with { Path = c.Path.ToUpperInvariant() },
            c with { Kind = AssetKind.Model }, c with { Revision = new('b', 64) }, c with { Blob = new('b', 64) },
            c with { Length = 42 }, c with { Storage = AssetStorage.Imported },
            c with { Dependencies = [b.Id, leaf.Id, a.Id] },
        })
            Check(!shared.Matches(new(1, [changed, leaf, b, a])));
        var ok = new bool[64];
        Parallel.For(0, ok.Length, i =>
        {
            ok[i] = shared.Dependents(leaf.Id).Select(r => r.Id).SequenceEqual([c.Id, b.Id, a.Id]);
        });
        Check(ok.All(x => x));
        Check(shared.Dependents(a.Id).Select(r => r.Id).SequenceEqual([c.Id, b.Id]));
        Check(!shared.Dependents(c.Id).Any());
        Check(shared.Dependents(b.Id).Single().Id == c.Id);
        shared[a.Id].Dependencies[0] = c.Id;
        Check(shared[a.Id].Dependencies.Single() == leaf.Id && !shared.Dependents(c.Id).Any());
        Reject<InvalidDataException>(() => new AssetCatalog(new(1, [c, a, b, leaf with { Dependencies = [c.Id] }])));
        Reject<InvalidDataException>(() => new AssetCatalog(new(1, [a, b])));
        Reject<InvalidDataException>(() => new AssetCatalog(new(1, [a with { Dependencies = null! }])));
        Reject<InvalidDataException>(() => new AssetCatalog(new(1, [null!])));
        Reject<InvalidDataException>(() => new AssetCatalog(null!));
        Check(!new AssetCatalog(new(1, [])).Dependents(a.Id).Any());
    }
}
