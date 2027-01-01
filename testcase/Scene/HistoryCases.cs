using System.Diagnostics;
using Toy3D.Core.Entities;
using Toy3D.Scenes;
using static Tests;

internal static class HistoryCases
{
    internal static void Run(bool benchmark)
    {
        using var doc = new SceneDocument(new SceneWorld());
        for (int i = 0; i < 12; i++) doc.World.Create($"Part {i}");
        var rng = new Random(442);
        var states = new List<(byte[] Bytes, Guid[] Selection)>();
        void Save() => states.Add((doc.World.Serialize(), doc.Selection.ToArray()));
        void Verify(int i)
        {
            Check(doc.World.Serialize().AsSpan().SequenceEqual(states[i].Bytes));
            Check(doc.Selection.SequenceEqual(states[i].Selection));
        }

        Save();
        for (int i = 1; i <= 87; ++i)
        {
            doc.Edit(world =>
            {
                if (i % 7 == 1) world.Create($"Added {i}");
                else if (i % 7 == 4) world.Delete(world.Nodes[^1]);
                else
                {
                    var node = world.Nodes[rng.Next(world.Nodes.Count)];
                    node.Name = new string('界', rng.Next(128)) + i;
                    if (i % 3 == 0) world.Nodes[0].Transform.Position = new(-i, i, 0);
                }
                doc.Select([world.Nodes[rng.Next(world.Nodes.Count)].Id]);
            });
            Save();
        }
        // An out-of-band edit is part of the redo state, never a base for decoding older steps.
        doc.World.Nodes[0].Name = "external";
        states.RemoveAt(87);
        Save();
        for (int i = 86; i >= 23; --i)
        {
            Check(doc.CanUndo);
            doc.Undo();
            Verify(i);
        }
        Check(!doc.CanUndo);
        for (int i = 24; i <= 87; ++i)
        {
            Check(doc.CanRedo);
            doc.Redo();
            Verify(i);
        }
        Check(!doc.CanRedo);
        doc.Undo();
        long original = doc.HistoryBytes;
        doc.Edit(_ => { });
        doc.BeginEdit();
        doc.World.Create("Cancelled");
        doc.EndEdit(false);
        Check(doc.HistoryBytes == original && doc.CanRedo);
        Verify(86);
        doc.Edit(w => w.Create("Branch"));
        Check(!doc.CanRedo);
        doc.Undo();
        Verify(86);

        // A rejected merge must leave the stack intact, including the base for the next step.
        bool fail = true;
        doc.Rebase(doc.World.Serialize(), (_, previous, _) =>
            fail ? throw new InvalidDataException() : previous.ToArray());
        original = doc.HistoryBytes;
        Reject<InvalidDataException>(doc.Undo);
        Check(doc.HistoryBytes == original && doc.CanUndo && doc.CanRedo);
        Verify(86);
        fail = false;
        doc.Undo();
        Verify(85);
        doc.Undo();
        Verify(84);
        doc.Dispose();
        Check(doc.HistoryBytes == 0 && !doc.CanRedo && !doc.CanUndo);
        SnapshotOwnership();
        DocumentLifetime();
        PlaybackLifetime();
        if (benchmark)
        {
            MeasureHistory();
            LargeReplacements();
        }
    }

    private static void DocumentLifetime()
    {
        var schema = new SceneSchema();
        schema.Types.Register<ScriptProbe>();
        using var doc = new SceneDocument(new SceneWorld(schema));
        var node = doc.World.Create("Original");
        var script = doc.World.Add<ScriptProbe>(node);
        var revision = doc.World.Serialize();
        doc.Select([node.Id]);
        doc.Edit(_ => node.Name = "Edited");
        script.Destroying = () => throw new IOException("Retired world");
        Reject<AggregateException>(doc.Undo);
        Check(!node.IsAlive && doc.Selected.Single().Name == "Original");
        Check(!doc.CanUndo && doc.CanRedo);
        doc.Redo();
        Check(doc.Selected.Single().Name == "Edited" && doc.CanUndo && !doc.CanRedo);

        var live = doc.EditWorld;
        long history = doc.HistoryBytes;
        Reject<InvalidDataException>(() => doc.Integrate("{}"u8.ToArray(), revision));
        using (var host = new Toy3D.Core.EngineHost())
        {
            host.Add(new SceneSimulation(live));
            host.Start();
            Reject<InvalidOperationException>(doc.Undo);
            Reject<InvalidOperationException>(() => doc.Integrate(revision, revision));
            Reject<InvalidOperationException>(doc.Dispose);
            Check(doc.EditWorld == live && doc.CanUndo && history == doc.HistoryBytes);
        }

        bool called = false;
        doc.World.Find<ScriptProbe>(script.Id)!.Destroying = () =>
        {
            called = true;
            Reject<InvalidOperationException>(doc.Undo);
            Reject<InvalidOperationException>(doc.Dispose);
            throw new IOException("Retired during rebase");
        };
        bool merged = false;
        Reject<AggregateException>(() => doc.Rebase(revision, (_, previous, _) =>
        {
            Reject<InvalidOperationException>(doc.Redo);
            merged = true;
            return previous.ToArray();
        }));
        Check(called && !merged && doc.CanUndo);
        doc.Undo();
        Check(merged && doc.CanRedo && !doc.CanUndo);
        doc.Redo();
        doc.Dispose();
        Reject<ObjectDisposedException>(() => doc.Integrate(revision, revision));
        Reject<ObjectDisposedException>(doc.BeginEdit);
        Check(doc.Selection.Count == 0 && doc.HistoryBytes == 0 && !doc.Playing);
    }

    private readonly record struct DuringJob(Action Attempt) : IEntityJob
    {
        public void Execute(EntityChunk chunk) => Attempt();
    }

    private static void PlaybackLifetime()
    {
        var schema = new SceneSchema();
        schema.Types.Register<ScriptProbe>();
        using var doc = new SceneDocument(new SceneWorld(schema));
        var node = doc.World.Create("Edit node");
        var probe = doc.World.Add<ScriptProbe>(node);
        doc.Select([node.Id]);
        doc.Edit(_ => node.Name = "Ready");
        var editStore = doc.World.Entities;
        var entity = editStore.Create();
        editStore.Run(editStore.Query, new DuringJob(() => Reject<InvalidOperationException>(doc.Undo)));
        Check(editStore.Alive(entity) && doc.CanUndo && node.IsAlive);
        doc.Play();
        var play = doc.World;
        var running = play.Find<ScriptProbe>(probe.Id)!;
        void RejectStop()
        {
            Reject<InvalidOperationException>(doc.Stop);
            Reject<InvalidOperationException>(doc.Dispose);
            Check(doc.Playing && doc.World == play && running.IsAlive);
        }
        var updates = 0;
        running.Updating = () => { ++updates; RejectStop(); };
        doc.Tick(0);
        Check(updates == 1);
        play.Entities.Create();
        play.Entities.Run(play.Entities.Query, new DuringJob(RejectStop));
        Task.Run(RejectStop).GetAwaiter().GetResult();
        doc.Tick(0);
        Check(updates == 2);
        running.Stopping = () => throw new IOException("Stop failed");
        running.Destroying = () => throw new IOException("Destroy failed");
        AggregateException? failure = null;
        try { doc.Stop(); }
        catch (AggregateException error) { failure = error.Flatten(); }
        Check(failure?.InnerExceptions is [IOException, IOException]);
        Check(!doc.Playing && !running.IsAlive && doc.Selected.Single() == node && doc.CanUndo);
        doc.Play();
        Reject<InvalidOperationException>(doc.Step);
        Reject<ArgumentOutOfRangeException>(() => doc.Tick(double.NaN));
        Task.Run(() => Reject<InvalidOperationException>(() => doc.Tick(0))).GetAwaiter().GetResult();
        Check(doc.Playing && !doc.Paused);
        running = doc.World.Find<ScriptProbe>(probe.Id)!;
        running.Updating = () => throw new IOException("Update failed");
        doc.Select([]);
        Reject<IOException>(() => doc.Tick(0));
        Check(!doc.Playing && !running.IsAlive && doc.Selected.Single() == node && doc.CanUndo);

        doc.Play();
        doc.Paused = true;
        running = doc.World.Find<ScriptProbe>(probe.Id)!;
        running.Updating = () => throw new InvalidDataException("Step failed");
        running.Stopping = () => throw new IOException("Stop failed");
        running.Destroying = () => throw new FormatException("Destroy failed");
        failure = null;
        try { doc.Step(); }
        catch (AggregateException error) { failure = error.Flatten(); }
        Check(failure?.InnerExceptions.Count == 3);
        Check(failure!.InnerExceptions.Select(e => e.Message).Order().SequenceEqual(
            ["Destroy failed", "Step failed", "Stop failed"]));
        Check(!doc.Playing && !doc.Paused && !running.IsAlive && doc.Selected.Single() == node && doc.CanUndo);

        doc.Play();
        doc.Tick(0);
        Check(doc.Playing);
        doc.Stop();
        doc.Undo();
        Check(doc.Selected.Single().Name == "Edit node" && !node.IsAlive);
    }

    private static void SnapshotOwnership()
    {
        using var doc = new SceneDocument(new SceneWorld());
        var id = doc.World.Create("0000").Id;
        string Name() => doc.World.Find<GameObject>(id)!.Name;
        void Set(int value) => doc.Edit(w => w.Find<GameObject>(id)!.Name = value.ToString("D4"));
        for (int i = 1; i <= 12; i++) Set(i);
        doc.BeginEdit();
        doc.World.Find<GameObject>(id)!.Name = "TEMP";
        doc.EndEdit(false);
        Check(Name() == "0012");
        for (int i = 11; i >= 0; i--)
        {
            doc.Undo();
            Check(Name() == i.ToString("D4"));
            doc.Edit(_ => { });
        }
        for (int i = 1; i <= 12; i++)
        {
            doc.Redo();
            Check(Name() == i.ToString("D4"));
        }

        var seen = new List<(ReadOnlyMemory<byte> Memory, byte[] Original)>();
        doc.Rebase(doc.World.Serialize(), (expected, previous, current) =>
        {
            foreach (var borrowed in new[] { expected, previous, current }) seen.Add((borrowed, borrowed.ToArray()));
            return previous.ToArray();
        });
        for (int i = 0; i < 6; i++) doc.Undo();
        Check(seen.Count == 18 && Name() == "0006");
        for (int i = 0; i < 4; i++) doc.Redo();
        Check(Name() == "0010");
        for (int i = 20; i < 34; i++) Set(i);
        for (int i = 0; i < 17; i++) doc.Undo();
        Check(Name() == "0007");
        foreach (var (memory, original) in seen) Check(memory.Span.SequenceEqual(original));
    }

    private static void LargeReplacements()
    {
        using var doc = new SceneDocument(new SceneWorld());
        var node = doc.World.Create("First");
        // Different bytes throughout the edited range defeat prefix/suffix sharing.
        for (int i = 0; i < 19; ++i)
        {
            doc.Edit(_ => node.Name = new string((char)('a' + i), 4 * 1024 * 1024));
            Check(doc.HistoryBytes <= 64L * 1024 * 1024);
        }
        int step = 18;
        while (doc.CanUndo)
        {
            doc.Undo();
            Check(doc.World.Nodes[0].Name[0] == 'a' + --step);
            Check(doc.HistoryBytes <= 128L * 1024 * 1024);
        }
        Check(step == 3);
        while (doc.CanRedo)
        {
            doc.Redo();
            Check(doc.World.Nodes[0].Name[0] == 'a' + ++step);
        }
        Check(step == 18);
    }

    private static void MeasureHistory()
    {
        using var doc = new SceneDocument(new SceneWorld());
        for (int i = 0; i < 2048; i++) doc.World.Create($"Actor {i}").Transform.Position = new(i, 0, i);
        var node = doc.World.Nodes[1024];
        doc.Select([node.Id]);
        int size = doc.World.Serialize().Length;
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 1; i <= 65; i++) doc.Edit(_ => node.Name = $"Edit {i}");
        var elapsed = Stopwatch.GetElapsedTime(start);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        var bytes = doc.HistoryBytes;
        long restoring = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        int retained = 0;
        while (doc.CanUndo)
        {
            doc.Undo();
            Check(doc.Selected.Single().Name == $"Edit {64 - retained}");
            ++retained;
        }
        restoring = GC.GetAllocatedBytesForCurrentThread() - restoring;
        Console.WriteLine($"[History restore] {retained} undos, {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms, {restoring} B allocated");
        Check(retained == 64 && bytes < size + 8192 && doc.HistoryBytes < size + 8192);
        Console.WriteLine($"[History] {size} B world, 65 edits in {elapsed.TotalMilliseconds:F1} ms, {allocated} B allocated, {bytes} B retained, {retained} undos");
    }
}
