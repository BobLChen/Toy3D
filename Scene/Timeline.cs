using System.Numerics;
using Toy3D.Core;
using Toy3D.Core.Geometry;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

public enum TimelineCurve { Linear, Smooth, Hold }
public enum TimelineState { Initial, Playing, Paused, Finished }

/// <summary>Coordinates local poses, camera lenses and lights on the same clock.</summary>
[EngineType("Timeline")]
public sealed partial class Timeline : PresentationScript
{
    public const int MaxSeconds = 86400;
    [EngineProperty(Minimum = 0.01, Maximum = MaxSeconds, Step = 0.1)] public double Duration { get; set; } = 5;
    [EngineProperty(Minimum = 0, Maximum = 16, Step = 0.1)] public float Speed { get; set; } = 1;
    [EngineProperty] public bool PlayOnStart { get; set; } = true;
    [EngineProperty] public bool Loop { get; set; }
    [EngineProperty(Hidden = true)] public double Time { get; private set; }
    [EngineProperty(Hidden = true)] public TimelineState State { get; private set; }
    public bool Playing => State == TimelineState.Playing;
    public event Action? Finished;
    private TimelineTrack[] _tracks = [];
    private bool _ready;

    public TimelineTrack[] Tracks() => Node.Scene.Nodes.Select(n => n.Get<TimelineTrack>())
        .OfType<TimelineTrack>().Where(t => t.Director == Node).ToArray();

    internal void Validate()
    {
        if (!(Duration is >= 0.01 and <= MaxSeconds && Speed is >= 0 and <= 16 && Time >= 0 && Time <= Duration))
            throw new InvalidDataException("Invalid timeline range or speed.");
        ValidateCuts(CutTimes, CutCameras);
    }

    public void Rebind()
    {
        Validate();
        var next = Tracks();
        foreach (var track in next) track.Validate();
        foreach (var track in _tracks) if (!track.IsAlive || track.Director != Node) track.ReleaseMedia();
        _tracks = next;
    }

    public override void Start()
    {
        Rebind();
        if (State == TimelineState.Initial)
        {
            if (!PlayOnStart) return;
            State = TimelineState.Playing;
        }
        Seek(Time);
    }

    // Audio and animation sources may occur after the director in the scene.
    internal void SourcesReady()
    {
        _ready = true;
        if (State != TimelineState.Initial) Seek(Time);
    }

    public void Play()
    {
        Rebind();
        State = TimelineState.Playing;
        Seek(Time == Duration ? 0 : Time);
    }

    public void Pause()
    {
        State = TimelineState.Paused;
        foreach (var track in _tracks) track.ReleaseAudio();
    }

    public void Seek(double time) => Sample(time, true);

    private void Sample(double time, bool seek)
    {
        if (!double.IsFinite(time)) throw new ArgumentOutOfRangeException(nameof(time));
        Time = Math.Clamp(time, 0, Duration);
        UpdateCamera();
        foreach (var track in _tracks)
        {
            if (!track.IsAlive || !track.Enabled || track.Director != Node || !track.Node.ActiveInHierarchy)
            {
                track.ReleaseMedia();
                continue;
            }
            if (_ready && track.ClipCount > 0) track.SampleMedia(Time, Playing ? Speed : 0, seek);
            track.Apply(Time);
        }
    }

    internal void Advance(in FrameTime time)
    {
        if (!Playing) return;
        double next = Time + time.DeltaSeconds * Speed;
        if (next < Duration) Sample(next, false);
        else if (Loop) Seek(next % Duration);
        else
        {
            Seek(Duration);
            State = TimelineState.Finished;
            Finished?.Invoke();
        }
    }

    public override void Stop()
    {
        foreach (var track in _tracks) track.ReleaseMedia();
        _tracks = [];
        _ready = false;
        UpdateCamera();
    }
}

[EngineType("TimelineTrack")]
public sealed partial class TimelineTrack : Component
{
    public const int MaxKeys = 4096;
    [EngineProperty] public GameObject? Director { get; set; }
    [EngineProperty] public TimelineCurve Curve { get; set; } = TimelineCurve.Smooth;
    [EngineProperty] public bool AnimatePose { get; set; } = true;
    [EngineProperty] public bool AnimateLens { get; set; } = true;
    [EngineProperty] public bool AnimateLight { get; set; } = true;
    [EngineProperty(Hidden = true)] public double[] Times { get; private set; } = [];
    [EngineProperty(Hidden = true)] private Vector3[] Positions { get; set; } = [];
    [EngineProperty(Hidden = true)] private Quaternion[] Rotations { get; set; } = [];
    [EngineProperty(Hidden = true)] private Vector3[] Scales { get; set; } = [];
    [EngineProperty(Hidden = true)] private Vector3[] Colors { get; set; } = [];
    [EngineProperty(Hidden = true)] private Vector2[] LensAndPower { get; set; } = [];

    private readonly record struct Key(int Source, double Time, Transform3 Pose, Vector3 Color, Vector2 LensAndPower, Vector4 Handles);

    private Key Read(int i) => new(i, Times[i], new(Positions[i], Rotations[i], Scales[i]), Colors[i], LensAndPower[i], Handles(i));

    public void Capture(double time)
    {
        var lamp = Node.Get<LocalLight>();
        var sun = Node.Get<DirectionalLight>();
        var camera = Node.Get<Camera>();
        int index = Array.IndexOf(Times, time);
        var key = new Key(index, time, Node.Transform.Local, lamp?.Color ?? sun?.Color ?? Vector3.One,
            new(camera?.FieldOfViewDegrees ?? 55, lamp?.Intensity ?? sun?.Intensity ?? 1), Handles(index));
        Replace(index, key);
    }

    public void Move(int index, double time)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)Times.Length);
        if (Times[index] == time) return;
        if (Times.Contains(time)) throw new InvalidOperationException("Another key already occupies this time.");
        Replace(index, Read(index) with { Time = time });
    }

    public void RemoveAt(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)Times.Length);
        Replace(index, null);
    }

    private void Replace(int index, Key? replacement)
    {
        var keys = new List<Key>(Times.Length + 1);
        for (int i = 0; i < Times.Length; i++) if (i != index) keys.Add(Read(i));
        if (replacement is { } key) keys.Add(key);
        keys.Sort(static (a, b) => a.Time.CompareTo(b.Time));
        ValidateKeys(keys.Count, i => keys[i]);
        ReorderChannels(keys);
        Times = keys.Select(k => k.Time).ToArray();
        Positions = keys.Select(k => k.Pose.Position).ToArray();
        Rotations = keys.Select(k => Quaternion.Normalize(k.Pose.Rotation)).ToArray();
        Scales = keys.Select(k => k.Pose.Scale).ToArray();
        Colors = keys.Select(k => k.Color).ToArray();
        LensAndPower = keys.Select(k => k.LensAndPower).ToArray();
        Easing = keys.Any(k => k.Handles != Inherit) ? keys.Select(k => k.Handles).ToArray() : [];
    }

    internal void Validate()
    {
        int n = Times.Length;
        if (Easing.Length != 0 && Easing.Length != n) throw new InvalidDataException("Mismatched easing keys.");
        if (n != Positions.Length || n != Rotations.Length || n != Scales.Length || n != Colors.Length || n != LensAndPower.Length)
            throw new InvalidDataException("Mismatched timeline key channels.");
        ValidateKeys(n, Read);
        ValidateChannels();
        ValidateMedia();
    }

    private void ValidateKeys(int count, Func<int, Key> read)
    {
        if (count > MaxKeys) throw new InvalidDataException("Excessive timeline key count.");
        var director = Director?.Get<Timeline>();
        if (Director != null && director == null) throw new InvalidDataException("Select a Timeline as the track director.");
        double end = director?.Duration ?? Timeline.MaxSeconds;
        double previous = -1;
        Vector3 scale = default;
        for (int i = 0; i < count; i++)
        {
            var key = read(i);
            if (!(key.Time >= 0 && key.Time > previous && key.Time <= end &&
                key.LensAndPower.X is >= 1 and <= 175 && key.LensAndPower.Y is >= 0 and <= 100000 &&
                float.IsFinite(key.Color.LengthSquared()) && Vector3.Min(key.Color, Vector3.Zero) == Vector3.Zero))
                throw new InvalidDataException("Invalid key or duration shorter than the last key.");
            if (key.Handles != Inherit && !ValidHandles(key.Handles))
                throw new InvalidDataException("Invalid timeline easing controls.");
            _ = key.Pose.Matrix;
            var next = key.Pose.Scale;
            if (i != 0 && (MathF.Sign(scale.X) != MathF.Sign(next.X) || MathF.Sign(scale.Y) != MathF.Sign(next.Y) ||
                MathF.Sign(scale.Z) != MathF.Sign(next.Z)))
                throw new InvalidDataException("Interpolating between these scales would cross zero.");
            previous = key.Time;
            scale = next;
        }
    }

    internal void Apply(double time)
    {
        if (Times.Length == 0) return;
        int i = Array.BinarySearch(Times, time);
        if (i < 0) i = Math.Max(0, ~i - 1);
        int j = Math.Min(i + 1, Times.Length - 1);
        Span<float> weights = stackalloc float[Stride];
        SampleChannels(i, j, time, weights);
        if (AnimatePose)
        {
            var position = new Vector3(weights[(int)TimelineChannel.PositionX..]);
            var scale = new Vector3(weights[(int)TimelineChannel.ScaleX..]);
            Node.Transform.Local = new(Vector3.Lerp(Positions[i], Positions[j], position),
                Quaternion.Slerp(Quaternion.Normalize(Rotations[i]), Quaternion.Normalize(Rotations[j]), weights[(int)TimelineChannel.Rotation]),
                Vector3.Lerp(Scales[i], Scales[j], scale));
        }
        var values = Vector2.Lerp(LensAndPower[i], LensAndPower[j], new Vector2(weights[(int)TimelineChannel.FieldOfView..]));
        if (AnimateLens && Node.Get<Camera>() is { } camera) camera.FieldOfViewDegrees = Math.Clamp(values.X, 1, 175);
        if (!AnimateLight) return;
        var color = Vector3.Lerp(Colors[i], Colors[j], new Vector3(weights[(int)TimelineChannel.Red..]));
        if (Node.Get<LocalLight>() is { } lamp)
        {
            lamp.Color = color;
            lamp.Intensity = Math.Clamp(values.Y, 0, 100000);
        }
        else if (Node.Get<DirectionalLight>() is { } sun)
        {
            sun.Color = color;
            sun.Intensity = Math.Clamp(values.Y, 0, 16);
        }
    }
}
