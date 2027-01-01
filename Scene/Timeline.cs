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
    private double[] _times = [];
    private bool _sharedTimes;

    // An inspector can retain a key-time array while later edits change the track.
    [EngineProperty(Hidden = true)]
    public double[] Times
    {
        get { _sharedTimes = true; return _times; }
        private set { _times = value; _sharedTimes = true; }
    }
    [EngineProperty(Hidden = true)] private Vector3[] Positions { get; set; } = [];
    [EngineProperty(Hidden = true)] private Quaternion[] Rotations { get; set; } = [];
    [EngineProperty(Hidden = true)] private Vector3[] Scales { get; set; } = [];
    [EngineProperty(Hidden = true)] private Vector3[] Colors { get; set; } = [];
    [EngineProperty(Hidden = true)] private Vector2[] LensAndPower { get; set; } = [];

    private readonly record struct Key(double Time, Transform3 Pose, Vector3 Color, Vector2 LensAndPower, Vector4 Handles);

    private Key Read(int i) => new(_times[i], new(Positions[i], Rotations[i], Scales[i]), Colors[i], LensAndPower[i], Handles(i));

    public void Capture(double time)
    {
        var lamp = Node.Get<LocalLight>();
        var sun = Node.Get<DirectionalLight>();
        var camera = Node.Get<Camera>();
        double end = CheckTimes();
        int index = Array.BinarySearch(_times, time);
        var key = new Key(time, Node.Transform.Local, lamp?.Color ?? sun?.Color ?? Vector3.One,
            new(camera?.FieldOfViewDegrees ?? 55, lamp?.Intensity ?? sun?.Intensity ?? 1), Handles(index));
        ValidateKey(key, index, end);
        var rotation = Quaternion.Normalize(key.Pose.Rotation);
        if (index >= 0)
        {
            Positions[index] = key.Pose.Position;
            Rotations[index] = rotation;
            Scales[index] = key.Pose.Scale;
            Colors[index] = key.Color;
            LensAndPower[index] = key.LensAndPower;
            return;
        }
        if (_times.Length >= MaxKeys) throw new InvalidDataException("Excessive timeline key count.");
        int at = ~index;
        _times = Insert(_times, time);
        _sharedTimes = false;
        Positions = Insert(Positions, key.Pose.Position);
        Rotations = Insert(Rotations, rotation);
        Scales = Insert(Scales, key.Pose.Scale);
        Colors = Insert(Colors, key.Color);
        LensAndPower = Insert(LensAndPower, key.LensAndPower);
        if (Easing.Length != 0) Easing = Insert(Easing, Inherit);
        ShiftChannels(at, insert: true);

        T[] Insert<T>(T[] data, T value) => [.. data.AsSpan(0, at), value, .. data.AsSpan(at)];
    }

    public void Move(int index, double time)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_times.Length);
        if (_times[index] == time) return;
        double end = CheckTimes(index);
        if (!(time >= 0 && time <= end && double.IsFinite(time))) throw new InvalidDataException("Invalid key time.");
        int destination = Array.BinarySearch(_times, time);
        if (destination >= 0) throw new InvalidOperationException("Another key already occupies this time.");
        destination = ~destination;
        if (destination > index) destination--;
        if (_sharedTimes)
        {
            _times = (double[])_times.Clone();
            _sharedTimes = false;
        }
        if (destination != index)
        {
            Relocate(_times);
            Relocate(Positions);
            Relocate(Rotations);
            Relocate(Scales);
            Relocate(Colors);
            Relocate(LensAndPower);
            if (Easing.Length != 0) Relocate(Easing);
            MoveChannels(index, destination);
        }
        _times[destination] = time;

        void Relocate<T>(T[] data)
        {
            var item = data[index];
            if (index < destination) Array.Copy(data, index + 1, data, index, destination - index);
            else Array.Copy(data, destination, data, destination + 1, index - destination);
            data[destination] = item;
        }
    }

    public void RemoveAt(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_times.Length);
        CheckTimes(index);
        _times = Remove(_times);
        _sharedTimes = false;
        Positions = Remove(Positions);
        Rotations = Remove(Rotations);
        Scales = Remove(Scales);
        Colors = Remove(Colors);
        LensAndPower = Remove(LensAndPower);
        if (Easing.Length != 0)
        {
            Easing = Remove(Easing);
            if (Array.TrueForAll(Easing, h => h == Inherit)) Easing = [];
        }
        ShiftChannels(index, insert: false);

        T[] Remove<T>(T[] data) => [.. data.AsSpan(0, index), .. data.AsSpan(index + 1)];
    }

    internal void Validate()
    {
        int n = _times.Length;
        if (Easing.Length != 0 && Easing.Length != n) throw new InvalidDataException("Mismatched easing keys.");
        if (n != Positions.Length || n != Rotations.Length || n != Scales.Length || n != Colors.Length || n != LensAndPower.Length)
            throw new InvalidDataException("Mismatched timeline key channels.");
        double end = CheckTimes();
        for (int i = 0; i < n; i++) ValidateKey(Read(i), i, end);
        ValidateChannels();
        ValidateMedia();
    }

    // The public array is mutable. Check its ordering before using binary search
    // after it has escaped. Private arrays stay sorted by construction.
    private double CheckTimes(int removing = -1)
    {
        if (_times.Length > MaxKeys) throw new InvalidDataException("Excessive timeline key count.");
        var director = Director?.Get<Timeline>();
        if (Director != null && director == null) throw new InvalidDataException("Select a Timeline as the track director.");
        double end = director?.Duration ?? Timeline.MaxSeconds;
        if (_sharedTimes)
        {
            double previous = -1;
            foreach (double time in _times)
            {
                if (!(time >= 0 && time > previous && double.IsFinite(time)))
                    throw new InvalidDataException("Invalid timeline key order.");
                previous = time;
            }
        }
        int last = _times.Length - 1;
        if (last == removing) last--;
        if (last >= 0 && !(_times[last] <= end)) throw new InvalidDataException("Duration shorter than the last key.");
        return end;
    }

    private void ValidateKey(in Key key, int index, double end)
    {
        if (!(key.Time >= 0 && key.Time <= end && double.IsFinite(key.Time) &&
            key.LensAndPower.X is >= 1 and <= 175 && key.LensAndPower.Y is >= 0 and <= 100000 &&
            float.IsFinite(key.Color.LengthSquared()) && Vector3.Min(key.Color, Vector3.Zero) == Vector3.Zero))
            throw new InvalidDataException("Invalid key or duration shorter than the last key.");
        if (key.Handles != Inherit && !ValidHandles(key.Handles))
            throw new InvalidDataException("Invalid timeline easing controls.");
        _ = key.Pose.Matrix;
        // Every key on a valid track has the same scale signs. Compare with a
        // different key, allowing a one-key track to change sign.
        int other = index == 0 ? 1 : 0;
        if (other >= Scales.Length) return;
        var scale = Scales[other];
        var next = key.Pose.Scale;
        if ((scale.X < 0) != (next.X < 0) || (scale.Y < 0) != (next.Y < 0) || (scale.Z < 0) != (next.Z < 0))
            throw new InvalidDataException("Interpolating between these scales would cross zero.");
    }

    internal void Apply(double time)
    {
        if (_times.Length == 0) return;
        int i = Array.BinarySearch(_times, time);
        if (i < 0) i = Math.Max(0, ~i - 1);
        int j = Math.Min(i + 1, _times.Length - 1);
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
