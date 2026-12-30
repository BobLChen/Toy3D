using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Core.Geometry;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

[EngineType("AnimationPlayer")]
public sealed class AnimationPlayer : ScriptComponent
{
    [EngineProperty(Hidden = true)] public Guid Model { get; set; }
    [EngineProperty] public Guid Clip { get; set; }
    [EngineProperty] public Guid MovingClip { get; set; }
    [EngineProperty] public bool Loop { get; set; } = true;
    [EngineProperty] public bool PlayOnStart { get; set; } = true;
    [EngineProperty(Minimum = 0, Maximum = 16, Step = 0.05)] public float Speed { get; set; } = 1;
    [EngineProperty(Minimum = 0, Step = 0.05)] public float BlendSeconds { get; set; } = 0.2f;
    public bool Playing { get; private set; }
    public double Time { get; private set; }
    public double Duration => _current?.Value.Duration ?? 0;
    public Guid ActiveClip { get; private set; }
    public event Action<string>? Cue;
    public event Action? Finished;

    private sealed class Binding(Transform transform)
    {
        public readonly Transform Transform = transform;
        public readonly Transform3 Rest = transform.Local;
        public Transform3 Pose, Previous;
        public bool Animated;
    }

    private readonly Dictionary<int, Binding> _nodes = [];
    private readonly List<SkinInstance> _skins = [];
    private AssetLease<ModelAnimation>? _current;
    private double _fade, _remaining;

    public override void Start()
    {
        if (Model == Guid.Empty) _nodes.Add(0, new(Node.Transform));
        else
        {
            var assets = Node.Scene.Assets ?? throw new InvalidOperationException("Animation requires a project.");
            var transforms = new Dictionary<int, GameObject>();
            var visible = new List<MeshFilter>();
            foreach (var item in Node.Scene.Nodes)
            {
                if (!Owned(item)) continue;
                int element = item.Transform.ModelElement;
                if (element >= 0)
                {
                    transforms.Add(element, item);
                    _nodes.Add(element, new(item.Transform));
                }
                if (item.Get<MeshFilter>() is { Shape: Primitive.Imported } mesh) visible.Add(mesh);
            }
            SkinInstance.Bind(assets, Model, transforms, visible, _skins);
        }
        if (PlayOnStart && Clip != Guid.Empty) Play(Clip);
        ApplySkin();
    }

    private bool Owned(GameObject item)
    {
        for (GameObject? current = item; current != null; current = current.Parent)
        {
            if (current == Node) return true;
            if (current.Get<AnimationPlayer>() is { Model: var model } && model != Guid.Empty) return false;
        }
        return false;
    }

    public void Play(Guid clip, float blendSeconds = 0)
    {
        if (blendSeconds < 0 || !float.IsFinite(blendSeconds)) throw new ArgumentOutOfRangeException(nameof(blendSeconds));
        var assets = Node.Scene.Assets ?? throw new InvalidOperationException("Animation requires a playing project.");
        var next = assets.AcquireAnimation(clip);
        _remaining = _fade = _current == null ? 0 : blendSeconds;
        foreach (var binding in _nodes.Values) binding.Previous = binding.Transform.Local;
        _current?.Dispose();
        _current = next;
        ActiveClip = clip;
        Time = 0;
        Playing = true;
        Pose();
    }

    public void Pause(bool paused) => Playing = !paused && _current != null;
    public void Seek(double seconds)
    {
        if (!double.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        Time = Math.Clamp(seconds, 0, Duration);
        _remaining = 0;
        Pose();
        ApplySkin();
    }

    public override void Update(in FrameTime time)
    {
        if (!Playing || _current == null) return;
        if (MovingClip != Guid.Empty && Clip != Guid.Empty && Node.Get<CharacterMotor>() is { } motor)
        {
            var clip = (motor.Velocity with { Y = 0 }).LengthSquared() > 0.01f ? MovingClip : Clip;
            if (clip != ActiveClip) Play(clip, BlendSeconds);
        }
        if (Speed is < 0 or > 16 || !float.IsFinite(Speed)) throw new InvalidDataException("Invalid animation speed.");
        var current = _current;
        var data = current.Value;
        double start = Time;
        double end = Time + time.DeltaSeconds * Speed;
        bool done = end >= data.Duration && (!Loop || data.Duration <= 0);
        Time = done ? data.Duration : end % data.Duration;
        _remaining = Math.Max(0, _remaining - time.DeltaSeconds);
        Playing = !done;
        Pose();
        if (Cue != null)
        {
            // Coalesce repeated cycles during a long frame. Callbacks may replace the clip.
            foreach (var cue in data.Events)
            {
                double at = cue.Time - data.Start;
                if ((at > start && at <= end) || (Loop && end >= data.Duration && at <= end - data.Duration))
                    Cue?.Invoke(cue.Name);
                if (_current != current || !IsAlive) return;
            }
        }
        if (done) Finished?.Invoke();
    }

    private void Pose()
    {
        if (_current == null) return;
        foreach (var binding in _nodes.Values) binding.Pose = binding.Rest;
        foreach (var track in _current.Value.Tracks)
        {
            if (track.Keys.Length == 0 || track.Type == TrackType.Property ||
                !_nodes.TryGetValue(track.Element, out var binding)) continue;
            var v = ModelAnimation.Sample(track, Time + _current.Value.Start);
            binding.Animated = true;
            binding.Pose = track.Type switch
            {
                TrackType.Position => binding.Pose with { Position = new(v.X, v.Y, v.Z) },
                TrackType.Scale => binding.Pose with { Scale = new(v.X, v.Y, v.Z) },
                _ => binding.Pose with { Rotation = Quaternion.Normalize(new(v.X, v.Y, v.Z, v.W)) },
            };
        }
        float blend = _remaining > 0 ? (float)(1 - _remaining / _fade) : 1;
        foreach (var b in _nodes.Values)
        {
            if (!b.Animated || !b.Transform.IsAlive) continue;
            var target = b.Pose;
            b.Transform.Local = blend >= 1 ? target :
                new(Vector3.Lerp(b.Previous.Position, target.Position, blend),
                    Quaternion.Slerp(b.Previous.Rotation, target.Rotation, blend),
                    Vector3.Lerp(b.Previous.Scale, target.Scale, blend));
        }
    }

    internal void ApplySkin()
    {
        foreach (var skin in _skins) skin.Update();
    }

    public override void Stop()
    {
        Playing = false;
        _current?.Dispose();
        _current = null;
        ActiveClip = default;
        foreach (var skin in _skins) skin.Dispose();
        _skins.Clear();
        _nodes.Clear();
    }
}
