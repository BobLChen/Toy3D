using System.Numerics;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Scenes;
using static Tests;

internal static class LiveCases
{
    public static void Run()
    {
        using var temp = new TestDirectory();
        string file = Path.Combine(temp.Root, "Shared 工程.toylive");
        using var scene = SceneWorld.Demo();
        Guid cube = scene.Nodes.Single(n => n.Name == "Cube").Id;
        var seed = scene.Serialize();
        var host = LiveScene.Start(file, seed, scene);
        Reject<IOException>(() => LiveScene.Start(file, seed, scene));
        Reject<InvalidDataException>(() => LiveScene.Start(file + ".toy3d", seed, scene));
        Reject<InvalidDataException>(() => LiveScene.Join(file, seed, prefab: true));
        Reject<InvalidDataException>(() => LiveScene.Join(file, [1, 2, 3]));
        Reject<InvalidDataException>(() => host.Exchange(host.Initial, new byte[16 * 1024 * 1024 + 1]));
        using var unrelated = SceneWorld.Demo();
        Reject<InvalidDataException>(() => host.Exchange(host.Initial, unrelated.Serialize()));
        Check(host.Exchange(host.Initial, seed) == host.Initial);

        var peer = LiveScene.Join(file, seed);
        var common = peer.Exchange(peer.Initial, seed);
        Check(common.Number == 1 && common.Author == host.Author && common.Content.Span.SequenceEqual(seed));
        scene.Find<GameObject>(cube)!.Name = "Arch";
        var mine = host.Exchange(host.Initial, scene.Serialize(), cube);
        Check(mine.Number == 2 && mine.Selection == cube);
        using var other = SceneWorld.Deserialize(seed);
        other.Find<GameObject>(cube)!.Transform.Position = new(1, 2, 3);
        var local = other.Serialize();
        var stale = peer.Exchange(common, local);
        Check(stale.Number == mine.Number && stale.Author == host.Author && stale.Content.Span.SequenceEqual(mine.Content.Span));
        var both = new SceneMerge(common.Content, local, stale.Content).Resolve();
        var shared = peer.Exchange(stale, both);
        Check(shared.Number == 3 && shared.Author == peer.Author);
        var pulled = host.Exchange(mine, mine.Content);
        using var read = SceneWorld.Deserialize(pulled.Content);
        Check(read.Find<GameObject>(cube) is { Name: "Arch" } arch && arch.Transform.Position == new Vector3(1, 2, 3));
        var late = LiveScene.Join(file, both);
        Check(late.Exchange(late.Initial, both).Number == 3);
        using (new FileStream(file + ".edit.tmp", FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
        {
            Reject<IOException>(() => host.Exchange(pulled, seed));
            Check(host.Exchange(pulled, both) == pulled);
        }
        Check(host.Exchange(pulled, seed).Number == 4);

        // Independent writers may have stale snapshots. Retry against the returned revision, never last-writer-wins.
        const int authors = 6, each = 8;
        var writers = Enumerable.Range(0, authors).Select(_ => LiveScene.Join(file, seed)).ToArray();
        var start = System.Diagnostics.Stopwatch.StartNew();
        Parallel.For(0, authors, new ParallelOptions { MaxDegreeOfParallelism = authors }, i =>
        {
            var client = writers[i];
            var version = client.Exchange(client.Initial, seed);
            for (int edit = 0; edit < each; ++edit)
            {
                using var world = SceneWorld.Deserialize(version.Content);
                world.Create($"Writer {i} transaction {edit}");
                var draft = world.Serialize();
                while (true)
                {
                    if (start.Elapsed.TotalSeconds > 40) throw new TimeoutException("Writer starvation");
                    LiveScene.Revision outcome;
                    try { outcome = client.Exchange(version, draft); }
                    catch (IOException) { Thread.Sleep(4 + i); continue; }
                    if (outcome.Author == client.Author)
                    {
                        version = outcome;
                        break;
                    }
                    draft = new SceneMerge(version.Content, draft, outcome.Content).Resolve();
                    version = outcome;
                }
            }
        });
        var latest = host.Exchange(host.Initial, seed);
        Check(latest.Number == 4 + authors * each);
        using var final = SceneWorld.Deserialize(latest.Content);
        for (int i = 0; i < authors; i++)
        for (int edit = 0; edit < each; ++edit)
            Check(final.Nodes.Count(n => n.Name == $"Writer {i} transaction {edit}") == 1);
        foreach (var client in writers) Check(client.Exchange(client.Initial, seed).Content.Span.SequenceEqual(latest.Content.Span));
        Console.WriteLine($"[Live] {authors} concurrent writers, {authors * each} edits, revision {latest.Number}, {start.Elapsed.TotalMilliseconds:F0} ms");
        // Force frequent handoffs of the lock file without publishing another revision.
        int staleReads = 0;
        Parallel.ForEach(writers, client =>
        {
            for (int i = 0; i < 192; i++)
            {
                LiveScene.Revision head;
                try { head = client.Exchange(common, local); }
                catch (IOException) { continue; }
                if (head.Number != latest.Number || !head.Content.Span.SequenceEqual(latest.Content.Span))
                    throw new InvalidDataException("A stale writer changed the session.");
                Interlocked.Increment(ref staleReads);
            }
        });
        Check(staleReads > 0 && !File.Exists(file + ".edit.tmp"));
        Check(host.Exchange(latest, latest.Content) == latest);
        var revision = File.ReadAllBytes(file);
        var damaged = revision.ToArray();
        damaged[^1] ^= 1;
        ProjectPaths.WriteAtomic(file, damaged);
        Reject<InvalidDataException>(() => host.Exchange(latest, seed));
        Check(File.ReadAllBytes(file).SequenceEqual(damaged));
        ProjectPaths.WriteAtomic(file, revision.AsSpan(0, 36));
        Reject<InvalidDataException>(() => host.Exchange(latest, latest.Content));
        ProjectPaths.WriteAtomic(file, revision);
        var replacement = Path.Combine(temp.Root, "other.toylive");
        LiveScene.Start(replacement, seed, scene);
        ProjectPaths.WriteAtomic(file, File.ReadAllBytes(replacement));
        Reject<InvalidDataException>(() => host.Exchange(latest, seed));
        Check(File.ReadAllBytes(file).SequenceEqual(File.ReadAllBytes(replacement)));

        using var prefab = new SceneWorld();
        var root = prefab.Create("Root");
        var original = prefab.Serialize();
        var parts = LiveScene.Start(Path.Combine(temp.Root, "part.toylive"), original, prefab, true);
        prefab.Create("Child", root);
        var valid = parts.Exchange(parts.Initial, prefab.Serialize(), root.Id);
        Check(valid.Number == 2);
        prefab.Create("Second root");
        Reject<InvalidDataException>(() => parts.Exchange(valid, prefab.Serialize()));
        Check(parts.Exchange(valid, valid.Content) == valid);
        UndoHistory();
    }

    private static void UndoHistory()
    {
        using var document = new SceneDocument(SceneWorld.Demo());
        var id = document.World.Nodes.Single(n => n.Name == "Cube").Id;
        GameObject Cube(SceneWorld w) => w.Find<GameObject>(id)!;
        var position = Cube(document.World).Transform.Position;
        int rebuilt = 0;
        void Update(int y)
        {
            using var other = SceneWorld.Deserialize(document.World.Serialize());
            Cube(other).Transform.Scale = new(1, y, 1);
            document.Rebase(other.Serialize(), (expected, target, current) =>
            {
                rebuilt++;
                return new SceneMerge(expected, target, current).Resolve();
            });
        }
        for (int i = 1; i <= 64; i++) document.Edit(world => Cube(world).Transform.Position = new(i, 0, 0));
        Update(2);
        Update(3);
        Check(rebuilt == 0);
        for (int i = 63; i >= 0; --i)
        {
            document.Undo();
            Check(Cube(document.World).Transform.Scale.Y == 3);
            Check(Cube(document.World).Transform.Position == (i == 0 ? position : new Vector3(i, 0, 0)));
        }
        Check(rebuilt == 64 && !document.CanUndo);
        Update(4);
        for (int i = 1; i <= 64; ++i)
        {
            document.Redo();
            Check(Cube(document.World).Transform.Scale.Y == 4 && Cube(document.World).Transform.Position.X == i);
        }
        Check(rebuilt == 128 && !document.CanRedo);
    }
}
