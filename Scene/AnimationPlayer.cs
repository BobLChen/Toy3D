using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Core.Geometry;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

[EngineType("AnimationPlayer")]
public sealed partial class AnimationPlayer : ScriptComponent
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
    public double Duration => _upper == null ? _current?.Value.Duration ?? 0 :
        _third == null ? double.Lerp(_current!.Value.Duration, _upper.Value.Duration, UpperWeight) :
        _current!.Value.Duration * PrimaryWeight + _upper.Value.Duration * UpperWeight + _third.Value.Duration * ThirdWeight;
    public Guid ActiveClip { get; private set; }
    internal TimelineTrack? TimelineOwner;
    public event Action<string>? Cue;
    public event Action? Finished;

    [Flags]
    private enum Channels { Position = 1, Rotation = 2, Scale = 4 }

    private sealed class Binding(Transform transform)
    {
        public readonly Transform Transform = transform;
        public readonly Transform3 Rest = transform.Local;
        public Transform3 Pose, Upper, Third, Previous;
        public Channels Current, Fading, Sampled;
        public bool Listed;
    }

    private readonly Dictionary<int, Binding> _nodes = [];
    private readonly List<Binding> _animated = [];
    private readonly List<SkinInstance> _skins = [];
    private readonly Dictionary<int, MorphChannel> _morphs = [];
    public IReadOnlyDictionary<int, MorphChannel> Morphs => _morphs;
    private AssetLease<ModelAnimation>? _current;
    private double _fade, _remaining;

    public override void Start()
    {
        SkinInstance.BindingPlan? plan = null;
        StartWithBindings(ref plan);
    }

    internal void StartWithBindings(ref SkinInstance.BindingPlan? plan)
    {
        if (Model == Guid.Empty) _nodes.Add(0, new(Node.Transform));
        else
        {
            var assets = Node.Scene.Assets ?? throw new InvalidOperationException("Animation requires a project.");
            var nodes = ModelNodes(out int elements);
            _nodes.EnsureCapacity(elements);
            var visible = new List<MeshFilter>();
            foreach (var item in nodes)
            {
                int element = item.Transform.ModelElement;
                if (element >= 0) _nodes.Add(element, new(item.Transform));
                if (item.Get<MeshFilter>() is { Shape: Primitive.Imported } mesh) visible.Add(mesh);
            }
            if (plan == null || !plan.Matches(assets, Model)) plan = new(assets, Model);
            plan.Bind(assets, id => _nodes.GetValueOrDefault(id)?.Transform.Node, visible, _skins, _morphs);
        }
        ValidateBlend();
        if (PlayOnStart && Node.Get<TimelineTrack>()?.Controls(AssetKind.Animation) != true)
        {
            if (BlendClips.Length != 0) PlayBlend();
            else if (Clip != Guid.Empty) Play(Clip);
        }
        ApplySkin();
    }

    private List<GameObject> ModelNodes(out int elements)
    {
        // A nested model owns its entire branch even when that player is disabled.
        var nodes = new List<GameObject>(Node.Children.Length + 1) { Node };
        elements = Node.Transform.ModelElement >= 0 ? 1 : 0;
        bool ordered = true;
        for (int i = 0; i < nodes.Count; i++)
            foreach (var child in nodes[i].Children)
            {
                if (child.Get<AnimationPlayer>() is { Model: var model } && model != Guid.Empty) continue;
                if (child.Transform.ModelElement >= 0) elements++;
                ordered &= GameObject.SceneOrder.Compare(nodes[^1], child) < 0;
                nodes.Add(child);
            }
        // Reparenting and interleaved branches can change the order of joint sums.
        if (!ordered) nodes.Sort(GameObject.SceneOrder);
        return nodes;
    }

    public void Play(Guid clip, float blendSeconds = 0)
    {
        if (blendSeconds < 0 || !float.IsFinite(blendSeconds)) throw new ArgumentOutOfRangeException(nameof(blendSeconds));
        var assets = Node.Scene.Assets ?? throw new InvalidOperationException("Animation requires a playing project.");
        var next = assets.AcquireAnimation(clip);
        TimelineOwner = null;
        CapturePose(_current == null ? 0 : blendSeconds, singleClip: true);
        ClearBlend();
        _current?.Dispose();
        _current = next;
        ActiveClip = clip;
        Time = 0;
        Playing = true;
        Pose();
    }

    private void CapturePose(float blendSeconds, bool singleClip = false)
    {
        _remaining = _fade = blendSeconds;
        // A fixed clip reveals every incoming track in the first Sample. A blend
        // tree can introduce more joints later, so it needs a full snapshot.
        if (singleClip)
            foreach (var binding in _animated) Capture(binding);
        else
            foreach (var binding in _nodes.Values) Capture(binding);
        foreach (var channel in _morphs.Values) channel.Previous = channel.Animated;

        static void Capture(Binding binding)
        {
            binding.Previous = binding.Transform.Local;
            binding.Fading |= binding.Current;
            binding.Current = default;
        }
    }

    public void Pause(bool paused) => Playing = !paused && _current != null;
    public void Seek(double seconds)
    {
        if (!double.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        Time = Math.Clamp(seconds, 0, Duration);
        _remaining = 0;
        Pose();
        _motion?.Observe(0);
        ApplySkin();
    }

    public override void Update(in FrameTime time)
    {
        if (!Playing || _current == null) return;
        if (Blending) SelectBlend(Input(), elapsed: time.DeltaSeconds);
        else if (MovingClip != Guid.Empty && Clip != Guid.Empty && Node.Get<CharacterMotor>() is { } motor)
        {
            var clip = (motor.Velocity with { Y = 0 }).LengthSquared() > 0.01f ? MovingClip : Clip;
            if (clip != ActiveClip) Play(clip, BlendSeconds);
        }
        if (Speed is < 0 or > 16 || !float.IsFinite(Speed)) throw new InvalidDataException("Invalid animation speed.");
        var current = _current;
        var data = ThirdWeight > Math.Max(UpperWeight, PrimaryWeight) ? _third!.Value :
            UpperWeight >= PrimaryWeight ? _upper!.Value : current.Value;
        double duration = Duration;
        double start = Time;
        double end = Time + time.DeltaSeconds * Speed;
        bool done = end >= duration && (!Loop || duration <= 0);
        Time = done ? duration : end % duration;
        _remaining = Math.Max(0, _remaining - time.DeltaSeconds);
        Playing = !done;
        Pose();
        _motion?.Observe(time.DeltaSeconds);
        if (Cue != null)
        {
            // Coalesce repeated cycles during a long frame. Callbacks may replace the clip.
            foreach (var cue in data.Events)
            {
                double at = data.Duration > 0 ? (cue.Time - data.Start) / data.Duration * duration : 0;
                if ((at > start && at <= end) || (Loop && end >= duration && at <= end - duration))
                    Cue?.Invoke(cue.Name);
                if (_current != current || !IsAlive) return;
            }
        }
        if (done) Finished?.Invoke();
    }

    private void Sample(ModelAnimation data, double t, int slot)
    {
        foreach (var track in data.Tracks)
        {
            if (track.Keys.Length == 0) continue;
            if (track.Type == TrackType.Property)
            {
                if (track.Property == "DeformPercent" && _morphs.TryGetValue(track.Element, out var channel))
                {
                    float value = ModelAnimation.Sample(track, t).X * 0.01f;
                    if (slot == 2) channel.Third = value;
                    else if (slot == 1) channel.Upper = value;
                    else channel.Target = value;
                }
                continue;
            }
            if (!_nodes.TryGetValue(track.Element, out var binding)) continue;
            if (!binding.Listed)
            {
                if (!binding.Transform.IsAlive) continue;
                if (!Blending) binding.Previous = binding.Transform.Local;
                _animated.Add(binding);
                binding.Listed = true;
                ResetSample(binding);
            }
            var v = ModelAnimation.Sample(track, t);
            binding.Sampled |= track.Type switch
            {
                TrackType.Position => Channels.Position, TrackType.Scale => Channels.Scale, _ => Channels.Rotation,
            };
            ref var pose = ref (slot == 2 ? ref binding.Third : ref slot == 1 ? ref binding.Upper : ref binding.Pose);
            pose = track.Type switch
            {
                TrackType.Position => pose with { Position = new(v.X, v.Y, v.Z) },
                TrackType.Scale => pose with { Scale = new(v.X, v.Y, v.Z) },
                _ => pose with { Rotation = Quaternion.Normalize(new(v.X, v.Y, v.Z, v.W)) },
            };
        }
    }

    private void ResetSample(Binding binding)
    {
        binding.Pose = binding.Rest;
        if (_upper != null) binding.Upper = binding.Rest;
        if (_third != null) binding.Third = binding.Rest;
        binding.Sampled = default;
    }

    private void Pose()
    {
        if (_current == null) return;
        foreach (var binding in _animated) ResetSample(binding);
        foreach (var channel in _morphs.Values) channel.Target = channel.Upper = channel.Third = channel.Default;
        double phase = Duration > 0 ? Time / Duration : 0;
        var first = _current.Value;
        Sample(first, first.Start + (_upper == null ? Time : phase * first.Duration), 0);
        if (_upper != null) Sample(_upper.Value, _upper.Value.Start + phase * _upper.Value.Duration, 1);
        if (_third != null) Sample(_third.Value, _third.Value.Start + phase * _third.Value.Duration, 2);
        float pair = _third == null ? UpperWeight : UpperWeight / (PrimaryWeight + UpperWeight);
        float blend = _remaining > 0 ? (float)(1 - _remaining / _fade) : 1;
        foreach (var channel in _morphs.Values)
            channel.Animated = float.Lerp(channel.Previous, float.Lerp(float.Lerp(channel.Target, channel.Upper, pair), channel.Third, ThirdWeight), blend);
        // A disappearing track must restore its channels once, even if no clip
        // samples it this frame. Retire only after that write or the end of a fade.
        bool retired = false;
        foreach (var b in _animated)
        {
            var mask = b.Current | b.Fading | b.Sampled;
            b.Current = b.Sampled;
            if (mask == 0 || !b.Transform.IsAlive)
            {
                b.Current = b.Fading = default;
                retired = true;
                continue;
            }
            var target = _upper == null ? b.Pose : Interpolate(b.Pose, b.Upper, pair);
            if (_third != null) target = Interpolate(target, b.Third, ThirdWeight);
            // Leave channels controlled by gameplay untouched. Restore a departing track only once.
            var now = b.Transform.Local;
            var position = (mask & Channels.Position) == 0 ? now.Position : Vector3.Lerp(b.Previous.Position, target.Position, blend);
            if (_motion?.Root == b) position = new(now.Position.X, position.Y, now.Position.Z);
            b.Transform.Local = new(
                position,
                (mask & Channels.Rotation) == 0 ? now.Rotation : Quaternion.Slerp(b.Previous.Rotation, target.Rotation, blend),
                (mask & Channels.Scale) == 0 ? now.Scale : Vector3.Lerp(b.Previous.Scale, target.Scale, blend));
            if (blend >= 1) b.Fading = default;
            if ((b.Current | b.Fading) == 0) retired = true;
        }
        if (retired) _animated.RemoveAll(static b =>
        {
            if ((b.Current | b.Fading) != 0) return false;
            b.Listed = false;
            return true;
        });
    }

    private static Transform3 Interpolate(Transform3 a, Transform3 b, float weight) =>
        new(Vector3.Lerp(a.Position, b.Position, weight), Quaternion.Slerp(a.Rotation, b.Rotation, weight),
            Vector3.Lerp(a.Scale, b.Scale, weight));

    public void ApplySkin()
    {
        foreach (var skin in _skins) skin.Update();
    }

    internal void ReleaseTimelinePose()
    {
        foreach (var b in _animated)
        {
            b.Listed = false;
            if (!b.Transform.IsAlive) continue;
            var mask = b.Current | b.Fading;
            if ((mask & Channels.Position) != 0) b.Transform.Position = b.Rest.Position;
            if ((mask & Channels.Rotation) != 0) b.Transform.Rotation = b.Rest.Rotation;
            if ((mask & Channels.Scale) != 0) b.Transform.Scale = b.Rest.Scale;
            b.Current = b.Fading = default;
        }
        _animated.Clear();
        foreach (var channel in _morphs.Values) channel.Animated = channel.Default;
        ReleaseClip();
        ApplySkin();
    }

    private void ReleaseClip()
    {
        TimelineOwner = null;
        Playing = false;
        ClearBlend();
        _current?.Dispose();
        _current = null;
        ActiveClip = default;
    }

    public override void Stop()
    {
        ReleaseClip();
        foreach (var skin in _skins) skin.Dispose();
        _skins.Clear();
        _animated.Clear();
        _nodes.Clear();
        _morphs.Clear();
    }
}
