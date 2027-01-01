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

    public TimelineTrack[] Tracks() => CollectTracks(null);

    private TimelineTrack[] CollectTracks(TimelineTrack[]? previous)
    {
        // Director links are editable without a structural change. Match the current
        // order before reusing the private binding, and always isolate caller snapshots.
        var candidates = Node.Scene.Components<TimelineTrack>();
        int count = 0;
        foreach (var track in candidates)
        {
            if (track.Director != Node) continue;
            if (previous != null && (count >= previous.Length || previous[count] != track)) previous = null;
            count++;
        }
        if (previous?.Length == count) return previous;
        if (count == 0) return [];
        var result = new TimelineTrack[count];
        int index = 0;
        foreach (var track in candidates)
            if (track.Director == Node) result[index++] = track;
        return result;
    }

    internal void Validate()
    {
        if (!(Duration is >= 0.01 and <= MaxSeconds && Speed is >= 0 and <= 16 && Time >= 0 && Time <= Duration))
            throw new InvalidDataException("Invalid timeline range or speed.");
        ValidateCuts(CutTimes, CutCameras);
    }

    public void Rebind()
    {
        Validate();
        var next = CollectTracks(_tracks);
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
    private Vector3[] _positions = [], _scales = [], _colors = [];
    private Quaternion[] _rotations = [];
    private Vector2[] _lensAndPower = [];
    private Vector4[] _easing = [];
    private bool _sharedTimes;
    private int _spare;
    public int KeyCount => _times.Length - _spare;

    // An inspector can retain a key-time array while later edits change the track.
    [EngineProperty(Hidden = true)]
    public double[] Times
    {
        get
        {
            var times = Packed(ref _times);
            _sharedTimes = true;
            return times;
        }
        private set { _times = value; _spare = 0; _sharedTimes = true; }
    }
    [EngineProperty(Hidden = true)] private Vector3[] Positions { get => Packed(ref _positions); set => _positions = value; }
    [EngineProperty(Hidden = true)] private Quaternion[] Rotations { get => Packed(ref _rotations); set => _rotations = value; }
    [EngineProperty(Hidden = true)] private Vector3[] Scales { get => Packed(ref _scales); set => _scales = value; }
    [EngineProperty(Hidden = true)] private Vector3[] Colors { get => Packed(ref _colors); set => _colors = value; }
    [EngineProperty(Hidden = true)] private Vector2[] LensAndPower { get => Packed(ref _lensAndPower); set => _lensAndPower = value; }
    [EngineProperty(Hidden = true)] private Vector4[] Easing { get => Packed(ref _easing); set => _easing = value; }

    // Reflection can read serialized channels in any order. Trim all columns
    // together, and return the requested column after the resize.
    private T[] Packed<T>(ref T[] column)
    {
        if (_spare != 0) ResizeKeys(KeyCount);
        return column;
    }

    private void ResizeKeys(int capacity)
    {
        int count = KeyCount;
        Array.Resize(ref _times, capacity);
        Array.Resize(ref _positions, capacity);
        Array.Resize(ref _rotations, capacity);
        Array.Resize(ref _scales, capacity);
        Array.Resize(ref _colors, capacity);
        Array.Resize(ref _lensAndPower, capacity);
        if (_easing.Length != 0) Array.Resize(ref _easing, capacity);
        _spare = capacity - count;
        _sharedTimes = false;
    }

    private readonly record struct Key(double Time, Transform3 Pose, Vector3 Color, Vector2 LensAndPower, Vector4 Handles);

    private Key Read(int i) => new(_times[i], new(_positions[i], _rotations[i], _scales[i]), _colors[i], _lensAndPower[i], Handles(i));

    public void Capture(double time)
    {
        var lamp = Node.Get<LocalLight>();
        var sun = Node.Get<DirectionalLight>();
        var camera = Node.Get<Camera>();
        double end = CheckTimes();
        int index = Array.BinarySearch(_times, 0, KeyCount, time);
        var key = new Key(time, Node.Transform.Local, lamp?.Color ?? sun?.Color ?? Vector3.One,
            new(camera?.FieldOfViewDegrees ?? 55, lamp?.Intensity ?? sun?.Intensity ?? 1), Handles(index));
        ValidateKey(key, index, end);
        var rotation = Quaternion.Normalize(key.Pose.Rotation);
        if (index >= 0)
        {
            _positions[index] = key.Pose.Position;
            _rotations[index] = rotation;
            _scales[index] = key.Pose.Scale;
            _colors[index] = key.Color;
            _lensAndPower[index] = key.LensAndPower;
            return;
        }
        int count = KeyCount, at = ~index;
        if (count >= MaxKeys) throw new InvalidDataException("Excessive timeline key count.");
        if (_spare == 0)
        {
            // An inspector requesting a snapshot after every edit needs exact-size
            // arrays. During continuous recording grow geometrically instead.
            ResizeKeys(_sharedTimes ? count + 1 : Math.Clamp(count * 2, 4, MaxKeys));
        }
        Insert(_times, time);
        Insert(_positions, key.Pose.Position);
        Insert(_rotations, rotation);
        Insert(_scales, key.Pose.Scale);
        Insert(_colors, key.Color);
        Insert(_lensAndPower, key.LensAndPower);
        if (_easing.Length != 0) Insert(_easing, Inherit);
        _spare--;
        ShiftChannels(at, insert: true);

        void Insert<T>(T[] data, T value)
        {
            if (at < count) Array.Copy(data, at, data, at + 1, count - at);
            data[at] = value;
        }
    }

    public void Move(int index, double time)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)KeyCount);
        if (_times[index] == time) return;
        double end = CheckTimes(index);
        if (!(time >= 0 && time <= end && double.IsFinite(time))) throw new InvalidDataException("Invalid key time.");
        int destination = Array.BinarySearch(_times, 0, KeyCount, time);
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
            Relocate(_positions);
            Relocate(_rotations);
            Relocate(_scales);
            Relocate(_colors);
            Relocate(_lensAndPower);
            if (_easing.Length != 0) Relocate(_easing);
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
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)KeyCount);
        CheckTimes(index);
        int count = KeyCount - 1;
        if (_sharedTimes)
        {
            _times = (double[])_times.Clone();
            _sharedTimes = false;
        }
        Remove(_times);
        Remove(_positions);
        Remove(_rotations);
        Remove(_scales);
        Remove(_colors);
        Remove(_lensAndPower);
        if (_easing.Length != 0)
        {
            Remove(_easing);
            if (!_easing.AsSpan(0, count).ContainsAnyExcept(Inherit)) _easing = [];
        }
        _spare++;
        if (count <= _times.Length / 4) ResizeKeys(count * 2);
        ShiftChannels(index, insert: false);

        void Remove<T>(T[] data)
        {
            if (index < count) Array.Copy(data, index + 1, data, index, count - index);
        }
    }

    internal void Validate()
    {
        int n = _times.Length;
        if (_easing.Length != 0 && _easing.Length != n) throw new InvalidDataException("Mismatched easing keys.");
        if (n != _positions.Length || n != _rotations.Length || n != _scales.Length || n != _colors.Length || n != _lensAndPower.Length)
            throw new InvalidDataException("Mismatched timeline key channels.");
        double end = CheckTimes();
        for (int i = 0; i < KeyCount; i++) ValidateKey(Read(i), i, end);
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
        int last = KeyCount - 1;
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
        key.Pose.Validate();
        // Every key on a valid track has the same scale signs. Compare with a
        // different key, allowing a one-key track to change sign.
        int other = index == 0 ? 1 : 0;
        if (other >= KeyCount) return;
        var scale = _scales[other];
        var next = key.Pose.Scale;
        if ((scale.X < 0) != (next.X < 0) || (scale.Y < 0) != (next.Y < 0) || (scale.Z < 0) != (next.Z < 0))
            throw new InvalidDataException("Interpolating between these scales would cross zero.");
    }

    internal void Apply(double time)
    {
        if (KeyCount == 0) return;
        int i = Array.BinarySearch(_times, 0, KeyCount, time);
        if (i < 0) i = Math.Max(0, ~i - 1);
        int j = Math.Min(i + 1, KeyCount - 1);
        Span<float> weights = stackalloc float[Stride];
        SampleChannels(i, j, time, weights);
        if (AnimatePose)
        {
            var position = new Vector3(weights[(int)TimelineChannel.PositionX..]);
            var scale = new Vector3(weights[(int)TimelineChannel.ScaleX..]);
            Node.Transform.Local = new(Vector3.Lerp(_positions[i], _positions[j], position),
                Quaternion.Slerp(Quaternion.Normalize(_rotations[i]), Quaternion.Normalize(_rotations[j]), weights[(int)TimelineChannel.Rotation]),
                Vector3.Lerp(_scales[i], _scales[j], scale));
        }
        var values = Vector2.Lerp(_lensAndPower[i], _lensAndPower[j], new Vector2(weights[(int)TimelineChannel.FieldOfView..]));
        if (AnimateLens && Node.Get<Camera>() is { } camera) camera.FieldOfViewDegrees = Math.Clamp(values.X, 1, 175);
        if (!AnimateLight) return;
        var color = Vector3.Lerp(_colors[i], _colors[j], new Vector3(weights[(int)TimelineChannel.Red..]));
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
