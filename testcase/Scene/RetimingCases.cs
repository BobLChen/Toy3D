using System.Diagnostics;
using System.Numerics;
using Toy3D.Scenes;
using static Tests;

internal static class RetimingCases
{
    internal static void Run()
    {
        const int count = 1024, edits = 256;
        using var scene = new SceneWorld();
        var director = scene.Add<Timeline>(scene.Create("Timeline"));
        director.Duration = count + 2;
        var node = scene.Create("Camera");
        var track = scene.Add<TimelineTrack>(node);
        track.Director = director.Node;
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++)
        {
            node.Transform.Position = new(i, 0, 0);
            track.Capture(i);
        }
        Report("capture", before, start);
        static Vector4 Handles(int i) => new(i / (float)count, 1, 0.375f, 0.125f);
        for (int i = 0; i < count - 1; i++)
        {
            if (i % 5 == 0) track.SetEasing(i, Handles(i));
            if (i % 2 == 0) track.SetEasing(i, TimelineChannel.Red, Handles(i));
            if (i % 3 == 0) track.SetEasing(i, TimelineChannel.PositionX, Handles(i));
        }
        var snapshot = track.Times;
        track.Move(1, 1.5);
        Check(snapshot[1] == 1);
        track.Move(1, 1);
        track.SetValue(0, TimelineChannel.PositionY, 0.5f);
        before = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        for (int i = 0; i < edits; i++)
        {
            track.Move(20, 20.5);
            track.SetValue(20, TimelineChannel.PositionY, i);
            track.Move(20, 20);
        }
        Report("local", before, start);
        before = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        for (int i = 0; i < edits; i++)
        {
            track.Move(0, count);
            track.Move(count - 1, 0);
        }
        Report("across", before, start);
        Check(track.ValueAt(20, TimelineChannel.PositionY) == edits - 1);
        Check(track.Times.SequenceEqual(snapshot));

        var random = new Random(885);
        for (int edit = 0; edit < 128; edit++)
        {
            int source = random.Next(track.Times.Length);
            if (edit % 7 == 0) track.RemoveAt(source);
            else track.Move(source, random.Next(count) + (edit + 1) / 256.0);
            for (int i = 0; i < track.Times.Length - 1; i++)
            {
                int key = (int)track.ValueAt(i, TimelineChannel.PositionX);
                Check(track.Times[i] < track.Times[i + 1]);
                Check(track.EasingAt(i) == (key % 5 == 0 ? Handles(key) : null));
                Check(track.EasingAt(i, TimelineChannel.Red) == (key % 2 == 0 ? Handles(key) : null));
                Check(track.EasingAt(i, TimelineChannel.PositionX) == (key % 3 == 0 && key != count - 1 ? Handles(key) : null));
            }
        }
        var prior = scene.Serialize();
        Reject<InvalidDataException>(() => track.Move(0, count + 3));
        Reject<InvalidOperationException>(() => track.Move(0, track.Times[1]));
        Reject<InvalidDataException>(() => track.SetValue(0, TimelineChannel.ScaleX, -5));
        Check(prior.AsSpan().SequenceEqual(scene.Serialize()));
        using var document = new SceneDocument(SceneWorld.Deserialize(prior));
        var restored = document.World.Find<TimelineTrack>(track.Id)!;
        Check(restored.Times.SequenceEqual(track.Times));
        document.Edit(_ =>
        {
            restored.Move(3, count + 1);
            restored.RemoveAt(5);
            restored.SetValue(8, TimelineChannel.PositionX, -12);
            restored.Capture(count + 0.25);
            restored.SetEasing(3, TimelineChannel.Rotation, Handles(12));
        });
        byte[] committed = document.World.Serialize();
        Check(!committed.AsSpan().SequenceEqual(prior));
        document.Undo();
        Check(document.World.Serialize().AsSpan().SequenceEqual(prior));
        document.Redo();
        Check(document.World.Serialize().AsSpan().SequenceEqual(committed));

        var exposed = track.Times;
        exposed[1] = exposed[0];
        Reject<InvalidDataException>(() => track.Move(2, count + 0.5));
        Reject<InvalidDataException>(() => track.Capture(count + 1));
        Reject<InvalidDataException>(() => scene.Serialize());
        EdgeCases();
        Recording();

        static void Report(string label, long before, long start)
        {
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Check(label == "capture" ? bytes < 512 * 1024 : bytes == 0);
            Console.WriteLine($"[Retiming] {count} keys, {label}, {ms:F2} ms, {bytes} B allocated");
        }
    }
    private static void Recording()
    {
        using var world = new SceneWorld();
        var director = world.Add<Timeline>(world.Create("Director"));
        var target = world.Create("Node");
        var track = world.Add<TimelineTrack>(target);
        const int capacity = TimelineTrack.MaxKeys;
        director.Duration = capacity + 1;
        track.Director = director.Node;
        track.Curve = TimelineCurve.Linear;
        for (int i = 0; i < capacity; i++)
        {
            target.Transform.Position = new(i, i, 0);
            track.Capture(i);
            if (i == 1) track.SetEasing(0, Vector4.One);
        }
        Check(track.KeyCount == capacity);
        Reject<InvalidDataException>(() => track.Capture(capacity));
        track.Capture(capacity - 1);
        for (int i = 0; i < 901; i++) track.RemoveAt(track.KeyCount - 1);
        int live = capacity - 901;
        Check(track.KeyCount == live && track.EasingAt(0) == Vector4.One);
        Reject<ArgumentOutOfRangeException>(() => track.RemoveAt(live));
        Reject<ArgumentOutOfRangeException>(() => track.SetValue(live, TimelineChannel.ScaleZ, 4));
        Reject<ArgumentOutOfRangeException>(() => track.SetEasing(live - 1, Vector4.One));
        director.Rebind();
        director.Seek(live - 1.5);
        Check(target.Transform.Position.X == live - 1.5f);
        director.Seek(capacity);
        Check(target.Transform.Position.X == live - 1);
        var bytes = world.Serialize();
        using var restored = SceneWorld.Deserialize(bytes);
        var copy = restored.Find<TimelineTrack>(track.Id)!;
        Check(copy.KeyCount == live && copy.Times.Length == live && copy.Times[^1] == live - 1);
        Check(copy.EasingAt(live - 2) == null && copy.EasingAt(0) == Vector4.One);
        var snapshot = copy.Times;
        copy.Capture(2.5);
        copy.RemoveAt(0);
        Check(snapshot[0] == 0 && snapshot[3] == 3);
        Check(copy.KeyCount == live && copy.Times[0] == 1 && copy.Times[2] == 2.5);
        while (copy.KeyCount > 1) copy.RemoveAt(copy.KeyCount - 1);
        copy.Capture(3);
        Check(copy.Times.SequenceEqual([1.0, 3.0]) && copy.EasingAt(0) == null);
        restored.Validate();
    }

    private static void EdgeCases()
    {
        using var scene = new SceneWorld();
        var director = scene.Add<Timeline>(scene.Create("Timeline"));
        var track = scene.Add<TimelineTrack>(scene.Create("Track"));
        track.Director = director.Node;
        track.Capture(1);
        track.SetValue(0, TimelineChannel.ScaleZ, -2);
        track.SetValue(0, TimelineChannel.ScaleZ, 2);
        track.Capture(4);
        foreach (var channel in Enum.GetValues<TimelineChannel>()) track.SetEasing(0, channel, Vector4.One);
        track.Capture(0);
        track.Capture(2);
        track.Move(1, 3);
        foreach (var channel in Enum.GetValues<TimelineChannel>()) Check(track.EasingAt(2, channel) == Vector4.One);
        director.Duration = 3;
        Reject<InvalidDataException>(() => track.SetValue(1, TimelineChannel.PositionY, 42));
        track.Move(3, 2.5);
        director.Duration = 2.5;
        track.RemoveAt(3);
        Check(track.OverrideCount == 0);
        Check(track.Times.SequenceEqual([0.0, 2.0, 2.5]));
        while (track.Times.Length > 0) track.RemoveAt(0);
        track.Capture(0);
        scene.Validate();
    }
}
