using System.Numerics;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class TimelineCases
{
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
