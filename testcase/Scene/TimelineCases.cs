using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class TimelineCases
{
    internal static void Bindings()
    {
        using var scene = new SceneWorld();
        var director = scene.Add<Timeline>(scene.Create("A"));
        var other = scene.Add<Timeline>(scene.Create("B"));
        var first = scene.Create("First");
        for (int i = 0; i < 16384; ++i) scene.Create("Decor");
        for (int i = 0; i < 64; ++i)
        {
            var track = scene.Add<TimelineTrack>(scene.Create("Track"));
            track.Director = (i % 2 == 0 ? director : other).Node;
            track.Capture(0);
        }
        const int calls = 128;
        director.Rebind();
        long before = GC.GetAllocatedBytesForCurrentThread(), start = System.Diagnostics.Stopwatch.GetTimestamp();
        for (int i = 0; i < calls; i++) director.Rebind();
        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Track binding] {calls} rebinds, 64 tracks and 16384 unrelated nodes, {ms:F3} ms, {bytes} B");
        var a = director.Tracks();
        Check(bytes == 0 && a.Length == 32 && other.Tracks().Length == 32);
        var inserted = scene.Add<TimelineTrack>(first);
        inserted.Director = director.Node;
        inserted.Enabled = false;
        first.Active = false;
        a[0].Director = other.Node;
        director.Rebind();
        var b = director.Tracks();
        Check(b.Length == 32 && b[0] == inserted && a[0] != inserted && b[1] == a[1]);
        b[0] = b[1];
        Check(director.Tracks()[0] == inserted && other.Tracks()[0] == a[0]);
        a[1].Times[0] = double.NaN;
        Reject<InvalidDataException>(director.Rebind);
        a[1].Times[0] = 0;
        scene.Remove(inserted);
        director.Rebind();
        Check(director.Tracks().Length == 31);
        scene.Remove(director);
        Check(a[1].Director == null && a[0].Director == other.Node && other.Tracks().Length == 33);
    }

    public static void Curves()
    {
        using var scene = new SceneWorld();
        var sequence = scene.Add<Timeline>(scene.Create("Timing"));
        var node = scene.Create("Crane");
        var camera = scene.Add<Camera>(node);
        var lamp = scene.Add<LocalLight>(node);
        var track = scene.Add<TimelineTrack>(node);
        track.Director = sequence.Node;
        track.Curve = TimelineCurve.Hold;
        Reject<ArgumentOutOfRangeException>(() => track.SetEasing(0, Vector4.One));
        for (int i = 0; i < 4; i++)
        {
            node.Transform.Position = Vector3.UnitZ * i;
            node.Transform.Scale = new(i + 1);
            node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, i * 0.5f);
            lamp.Intensity = 4 * i;
            camera.FieldOfViewDegrees = 40 + i * 10;
            track.Capture(i);
        }
        Check(track.EasingAt(0) == null && track.Progress(0, 0.5) == 0);
        Reject<ArgumentOutOfRangeException>(() => track.EasingAt(-1));
        Reject<ArgumentOutOfRangeException>(() => track.SetEasing(3, Vector4.Zero));
        Reject<ArgumentOutOfRangeException>(() => track.SetEasing(1, new(0, 1, 0.5f, float.NaN)));
        Reject<ArgumentOutOfRangeException>(() => track.SetEasing(1, new(-1)));
        Reject<ArgumentOutOfRangeException>(() => track.SetEasing(1, new(0, 0.5f, 1.5f, 0)));
        Reject<ArgumentOutOfRangeException>(() => track.Progress(0, double.PositiveInfinity));
        var random = new Random(602);
        for (int curve = 0; curve < 96; curve++)
        {
            Vector4 p = curve switch
            {
                0 => new(0, 1, 0, 1), 1 => new(1, 0, 1, 0), 2 => new(1, 0, 0, 1), 3 => new(1, 1, 0, 0),
                _ => new(random.NextSingle(), random.NextSingle(), random.NextSingle(), random.NextSingle()),
            };
            track.SetEasing(0, p);
            for (int sample = 0; sample <= 256; sample++)
            {
                double t = sample / 256.0, u = 1 - t;
                double Coordinate(float a, float b) => u * u * t * 3 * a + u * t * t * 3 * b + t * t * t;
                double x = Coordinate(p.X, p.Z);
                double y = Coordinate(p.Y, p.W);
                Check(Math.Abs(track.Progress(0, x) - y) < 1e-6);
            }
        }
        var ease = new Vector4(1f / 3, 0, 2f / 3, 0);
        track.SetEasing(0, ease);
        track.SetEasing(1, Vector4.One);
        track.Capture(3);
        track.Move(0, 1.5);
        Check(track.EasingAt(0) == Vector4.One && track.EasingAt(1) == ease);
        track.Move(1, 0);
        track.SetEasing(1, null);
        track.RemoveAt(2);
        Check(track.EasingAt(0) == ease && track.EasingAt(1) == null);
        using var restored = SceneWorld.Deserialize(scene.Serialize());
        var replay = restored.Find<Timeline>(sequence.Id)!;
        var copy = restored.Find<GameObject>(node.Id)!;
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(restored));
        engine.Start();
        replay.Seek(0.5);
        Check(Math.Abs(copy.Transform.Position.Z - 0.125f) < 1e-6);
        Check(Math.Abs(copy.Transform.Scale.X - 1.125f) < 1e-6);
        Check(Math.Abs(copy.Get<Camera>()!.FieldOfViewDegrees - 41.25f) < 1e-5);
        Check(Math.Abs(copy.Get<LocalLight>()!.Intensity - 0.5f) < 1e-6);
        Check(Math.Abs(Quaternion.Dot(copy.Transform.Rotation, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.0625f))) > 0.99999f);
        replay.Seek(1.5);
        Check(copy.Transform.Position.Z == 1);
        track.SetEasing(0, null);
        Check(track.Progress(0, 0.8) == 0);
    }

    public static void Channels()
    {
        using var scene = new SceneWorld();
        var sequence = scene.Add<Timeline>(scene.Create("Director"));
        sequence.Duration = 40;
        var node = scene.Create("Crane");
        var lens = scene.Add<Camera>(node);
        var lamp = scene.Add<LocalLight>(node);
        var track = scene.Add<TimelineTrack>(node);
        track.Director = sequence.Node;
        track.Curve = TimelineCurve.Hold;
        for (int frame = 0; frame <= 32; ++frame)
        {
            node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, frame * 0.09f);
            track.Capture(frame);
        }
        var random = new Random(325);
        var channels = Enum.GetValues<TimelineChannel>()[1..];
        for (int frame = 32; frame >= 0; --frame)
        {
            foreach (var c in channels.Reverse())
            {
                if (c != TimelineChannel.Rotation) track.SetValue(frame, c, 1 + random.NextSingle() * 16);
                if (frame != 32 && (frame + (int)c) % 3 != 0)
                    track.SetEasing(frame, c, new(random.NextSingle(), random.NextSingle(), random.NextSingle(), random.NextSingle()));
            }
            if (frame % 2 != 0) track.SetEasing(frame, new(0, 1, 0.5f, 1));
        }
        Check(track.OverrideCount == 256 && lamp.Intensity == 12 && lens.FieldOfViewDegrees == 55);
        using var restored = SceneWorld.Deserialize(scene.Serialize());
        var director = restored.Find<Timeline>(sequence.Id)!;
        var replay = restored.Find<TimelineTrack>(track.Id)!;
        var copy = replay.Node;
        var camera = copy.Get<Camera>()!;
        var light = copy.Get<LocalLight>()!;
        director.Rebind();
        for (int i = 0; i < 32; ++i)
        {
            foreach (var c in channels) Check(track.EasingAt(i, c) == replay.EasingAt(i, c));
            for (int sample = 0; sample <= 40; ++sample)
            {
                double u = sample / 40.0;
                director.Seek(i + u);
                foreach (var c in channels)
                {
                    float t = track.Progress(i, u, c);
                    if (c == TimelineChannel.Rotation)
                    {
                        var expected = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (i + t) * 0.09f);
                        Check(Math.Abs(Quaternion.Dot(expected, copy.Transform.Rotation)) > 0.999999f);
                        continue;
                    }
                    float actual = c switch
                    {
                        <= TimelineChannel.PositionZ => copy.Transform.Position[c - TimelineChannel.PositionX],
                        <= TimelineChannel.ScaleZ => copy.Transform.Scale[c - TimelineChannel.ScaleX],
                        TimelineChannel.FieldOfView => camera.FieldOfViewDegrees,
                        TimelineChannel.Intensity => light.Intensity,
                        _ => light.Color[c - TimelineChannel.Red],
                    };
                    Check(Math.Abs(actual - float.Lerp(track.ValueAt(i, c), track.ValueAt(i + 1, c), t)) < 0.00001f);
                }
            }
        }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 4096; ++i) director.Seek(i / 128.0);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Channels] {channels.Length} channels, {track.OverrideCount} overrides, {bytes} B over 4096 samples");
        Check(bytes == 0);
        var key = track.EasingAt(2, TimelineChannel.ScaleX);
        Check(key != null);
        track.Move(2, 37);
        track.Capture(38);
        Check(track.EasingAt(32, TimelineChannel.ScaleX) == key);
        track.Capture(37);
        Check(track.EasingAt(32, TimelineChannel.ScaleX) == key);
        track.Move(32, 2);
        Check(track.EasingAt(2, TimelineChannel.ScaleX) == key);
        track.SetEasing(2, TimelineChannel.ScaleX, null);
        Check(track.OverrideCount == 255 && track.Progress(2, 0.5, TimelineChannel.ScaleX) == 0);
        track.SetEasing(2, TimelineChannel.All, Vector4.One);
        Check(track.Progress(2, 0.5, TimelineChannel.ScaleX) == 0.5f);
        track.RemoveAt(2);
        Check(track.OverrideCount == 248 && track.EasingAt(2, TimelineChannel.Red) == replay.EasingAt(3, TimelineChannel.Red));
        var previous = scene.Serialize();
        Reject<ArgumentOutOfRangeException>(() => track.SetEasing(0, (TimelineChannel)15, Vector4.Zero));
        Reject<ArgumentOutOfRangeException>(() => track.SetEasing(-1, TimelineChannel.Rotation, null));
        Reject<ArgumentOutOfRangeException>(() => track.SetEasing(0, TimelineChannel.Blue, new(1, 1, 1, float.NaN)));
        Reject<ArgumentOutOfRangeException>(() => track.SetValue(0, TimelineChannel.Rotation, 1));
        Reject<ArgumentOutOfRangeException>(() => track.SetValue(0, TimelineChannel.PositionY, float.PositiveInfinity));
        Reject<InvalidDataException>(() => track.SetValue(0, TimelineChannel.ScaleX, -1));
        Reject<InvalidDataException>(() => track.SetValue(0, TimelineChannel.FieldOfView, 0));
        Reject<InvalidDataException>(() => track.SetValue(0, TimelineChannel.Blue, -1));
        Check(previous.SequenceEqual(scene.Serialize()));

        var document = JsonNode.Parse(previous)!;
        var data = document["objects"]!.AsArray().Single(n => n!["id"]!.GetValue<Guid>() == track.Id)!["data"]!.AsObject();
        var codes = data["ChannelKeys"]!.AsArray();
        var curves = data["ChannelCurves"]!.AsArray();
        int first = codes[0]!.GetValue<int>();
        foreach (int bad in new[] { -1, 0, codes[1]!.GetValue<int>(), int.MaxValue })
        {
            codes[0] = bad;
            Reject<InvalidDataException>(() => SceneWorld.Deserialize(JsonSerializer.SerializeToUtf8Bytes(document)));
        }
        codes[0] = first;
        curves[0]![1] = 2;
        Reject<InvalidDataException>(() => SceneWorld.Deserialize(JsonSerializer.SerializeToUtf8Bytes(document)));
        curves.RemoveAt(0);
        Reject<InvalidDataException>(() => SceneWorld.Deserialize(JsonSerializer.SerializeToUtf8Bytes(document)));
        data.Remove("ChannelKeys");
        data.Remove("ChannelCurves");
        using var legacy = SceneWorld.Deserialize(JsonSerializer.SerializeToUtf8Bytes(document));
        Check(legacy.Find<TimelineTrack>(track.Id)!.OverrideCount == 0);
    }

    public static void Cuts()
    {
        using var scene = new SceneWorld();
        using var other = new SceneWorld();
        var sequence = scene.Add<Timeline>(scene.Create("Coverage"));
        var main = scene.Settings.MainCamera = scene.Add<Camera>(scene.Create("Main"));
        var left = scene.Add<Camera>(scene.Create("Left"));
        var right = scene.Add<Camera>(scene.Create("Right"));
        sequence.Duration = 4;
        sequence.SetCut(2, right);
        sequence.SetCut(1, right);
        sequence.SetCut(1, left);
        sequence.SetCut(3, left);
        sequence.MoveCut(2, 3.5);
        Check(sequence.CutCount == 3 && sequence.CutAt(0) == (1, left) && sequence.CutAt(2) == (3.5, left));
        Reject<InvalidDataException>(() => sequence.SetCut(double.NaN, left));
        Reject<InvalidDataException>(() => sequence.SetCut(4, main));
        Reject<InvalidOperationException>(() => sequence.MoveCut(1, 1));
        Reject<InvalidDataException>(() => sequence.SetCut(1, other.Add<Camera>(other.Create("Invalid"))));
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(scene));
        engine.Start();
        for (int i = 0; i <= 800; i++)
        {
            sequence.Seek(i / 200.0);
            Check(scene.Settings.MainCamera == main);
            Check(scene.ActiveCamera == (i < 200 || i == 800 ? main : i < 400 || i >= 700 ? left : right));
        }
        sequence.Seek(2.5);
        sequence.Pause();
        using var copy = SceneWorld.Deserialize(scene.Serialize());
        using var replay = new EngineHost();
        replay.Add(new SceneSimulation(copy));
        replay.Start();
        Check(copy.ActiveCamera == copy.Find<Camera>(right.Id) && copy.Settings.MainCamera?.Id == main.Id);
        right.Enabled = false;
        Check(scene.ActiveCamera == main);
        right.Enabled = true;
        Check(scene.ActiveCamera == right);
        scene.Remove(right);
        Check(sequence.CutCount == 2 && scene.ActiveCamera == left);
        scene.Delete(left.Node);
        Check(sequence.CutCount == 0 && scene.ActiveCamera == main);
        using var valid = SceneWorld.Deserialize(scene.Serialize());
        Check(valid.ActiveCamera?.Id == main.Id);
        var loaded = copy.Find<Timeline>(sequence.Id)!;
        loaded.RemoveCut(1);
        Check(copy.ActiveCamera?.Id == left.Id);
        replay.Dispose();
        Check(copy.ActiveCamera?.Id == main.Id);
    }

    public static void Run()
    {
        using var scene = new SceneWorld();
        var director = scene.Add<Timeline>(scene.Create("Sweep"));
        director.Duration = 2;
        var target = scene.Create("Dolly");
        var camera = scene.Settings.MainCamera = scene.Add<Camera>(target);
        var light = scene.Add<LocalLight>(scene.Create("Key light"));
        var sun = scene.Add<DirectionalLight>(scene.Create("Sun"));
        var tracks = new[] { target, light.Node, sun.Node }.Select(n =>
        {
            var track = scene.Add<TimelineTrack>(n);
            track.Director = director.Node;
            track.Curve = TimelineCurve.Linear;
            return track;
        }).ToArray();
        var lens = tracks[0];
        for (int i = 10; i >= 0; i--)
        {
            target.Transform.Position = new(i, 2 * i, -i);
            target.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, i * 0.1f);
            target.Transform.Scale = new(1 + i);
            camera.FieldOfViewDegrees = 10 + i;
            light.Intensity = 5 * i;
            sun.Intensity = i;
            light.Color = new(i, 0, 1);
            foreach (var track in tracks) track.Capture(i / 5.0);
        }
        Check(tracks.All(t => t.Times.Length == 11 && t.Times[0] == 0 && t.Times[^1] == 2));
        lens.Capture(0);
        Check(lens.Times.Length == 11);
        lens.Move(1, 0.55);
        Check(lens.Times[1] == 0.4 && lens.Times[2] == 0.55);
        Reject<InvalidOperationException>(() => lens.Move(2, 0.6));
        Reject<InvalidDataException>(() => lens.Move(2, double.NaN));
        Reject<InvalidDataException>(() => lens.Capture(2.1));
        Reject<ArgumentOutOfRangeException>(() => lens.RemoveAt(-1));
        lens.Move(2, 0.2);
        lens.RemoveAt(0);
        Check(lens.Times[0] == 0.2 && lens.Times.Length == 10);
        target.Transform.Scale = new(-1, 1, 1);
        Reject<InvalidDataException>(() => lens.Capture(0));
        target.Transform.Scale = new(1);
        lens.Capture(0);
        director.Duration = 1.99;
        Reject<InvalidDataException>(() => scene.Serialize());
        director.Duration = 2;
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(scene));
        int finished = 0;
        director.Finished += () => finished++;
        engine.Start();
        Check(director.Playing && director.Time == 0);
        for (int i = 0; i <= 200; i++)
        {
            double time = i * 0.01;
            float x = (float)time * 5;
            director.Seek(time);
            Check(Math.Abs(target.Transform.Position.X - x) < 1e-5f && Math.Abs(target.Transform.Scale.Z - (1 + x)) < 1e-5f);
            Check(Math.Abs(camera.FieldOfViewDegrees - (10 + x)) < 1e-5f);
            Check(Math.Abs(light.Intensity - x * 5) < 1e-5f && Math.Abs(sun.Intensity - x) < 1e-5f);
            Check(Math.Abs(light.Color.X - x) < 1e-5f);
            Check(Quaternion.Dot(Quaternion.CreateFromAxisAngle(Vector3.UnitY, x * 0.1f), target.Transform.Rotation) > 0.99999f);
        }
        lens.Curve = TimelineCurve.Hold;
        director.Seek(0.15);
        Check(target.Transform.Position.X == 0);
        lens.Curve = TimelineCurve.Smooth;
        director.Seek(0.05);
        Check(Math.Abs(target.Transform.Position.X - 0.15625f) < 1e-6);
        lens.AnimateLens = false;
        lens.AnimatePose = false;
        camera.FieldOfViewDegrees = 42;
        director.Seek(1);
        Check(camera.FieldOfViewDegrees == 42 && Math.Abs(target.Transform.Position.X - 0.15625f) < 1e-6);
        lens.AnimateLens = lens.AnimatePose = true;
        director.Seek(double.MaxValue);
        Check(director.Time == 2 && camera.FieldOfViewDegrees == 20);
        Reject<ArgumentOutOfRangeException>(() => director.Seek(double.NaN));
        director.Play();
        engine.Tick(0.25);
        director.Pause();
        engine.Tick(1.0);
        Check(director.Time == 0.25 && !director.Playing && finished == 0);
        using var restored = SceneWorld.Deserialize(scene.Serialize());
        using var replay = new EngineHost();
        replay.Add(new SceneSimulation(restored));
        replay.Start();
        replay.Tick(0.1);
        var loaded = restored.Find<Timeline>(director.Id)!;
        Check(loaded.State == TimelineState.Paused && loaded.Time == 0.25 && loaded.Tracks().Length == 3);
        director.Play();
        director.Speed = 4;
        engine.Tick(0.5);
        engine.Tick(0.1);
        Check(director.State == TimelineState.Finished && finished == 1);
        director.Loop = true;
        director.Play();
        engine.Tick(2.75);
        Check(director.Time == 1 && target.Transform.Position.X == 5 && finished == 1);
        scene.Delete(target);
        engine.Tick(0.01);
        Check(director.Tracks().Length == 2 && scene.Settings.MainCamera == null);
        scene.Remove(director);
        Check(tracks[1].Director == null && tracks[2].Director == null);
        restored.Delete(loaded.Node);
        Check(restored.Find<TimelineTrack>(lens.Id)!.Director == null);
        using var roundTrip = SceneWorld.Deserialize(restored.Serialize());
        Check(roundTrip.Nodes.Count == 3);
    }
}
