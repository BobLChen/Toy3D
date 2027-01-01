using System.Diagnostics;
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
        if (benchmark)
        {
            MeasureHistory();
            LargeReplacements();
        }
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
        int retained = 0;
        while (doc.CanUndo)
        {
            doc.Undo();
            Check(doc.Selected.Single().Name == $"Edit {64 - retained}");
            ++retained;
        }
        Check(retained == 64 && bytes < size + 8192 && doc.HistoryBytes < size + 8192);
        Console.WriteLine($"[History] {size} B world, 65 edits in {elapsed.TotalMilliseconds:F1} ms, {allocated} B allocated, {bytes} B retained, {retained} undos");
    }
}
