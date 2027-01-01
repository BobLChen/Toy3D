using System.Numerics;
using System.Runtime.CompilerServices;
using Toy3D.Assets;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

public sealed partial class AnimationPlayer
{
    [EngineProperty] public bool MotionMatching { get; set; }
    [EngineProperty(Minimum = -1)] public int MotionRoot { get; set; } = -1;
    [EngineProperty(Minimum = 0, Maximum = 2, Step = 0.01)] public float PoseWeight { get; set; } = 0.25f;

    /// <summary>Optional desired input half a second ahead. Defaults to the current input.</summary>
    public Vector2? FutureInput { get; set; }
    public int IndexedPoses => _motion?.Count ?? 0;
    public long MotionBytes => _motion?.Bytes ?? 0;
    public int MotionSearches => _motion?.Searches ?? 0;
    public int MotionTransitions => _motion?.Changes ?? 0;
    public double MotionCost => _motion?.Cost ?? 0;
    public int MotionClipIndex => _motion?.Selected ?? -1;
    /// <summary>Unpenalized costs at the last search. Request a new span after each search.</summary>
    public ReadOnlySpan<double> MotionScores(int clip) => _motion == null ? [] : _motion.Scores(clip);
    private MotionIndex? _motion;

    private void SelectMotion(Vector2 input, bool start, double? elapsed)
    {
        Vector2 future = FutureInput ?? input;
        if (!float.IsFinite(input.Y) || !float.IsFinite(future.X) || !float.IsFinite(future.Y))
            throw new ArgumentOutOfRangeException(nameof(input));
        var assets = Node.Scene.Assets ?? throw new InvalidOperationException("Motion matching requires a playing project.");
        bool rebuild = _motion == null || !_motion.Matches(this, assets.Catalog);
        var index = rebuild ? new MotionIndex(this, assets) : _motion!;
        if (start || rebuild || index.Due(elapsed))
        {
            var choice = index.Search(this, input, future, start || rebuild);
            if (choice.Clip >= 0)
            {
                SelectClips(BlendClips[choice.Clip], default, default, 0, 0, rebuild);
                if (!start) CapturePose(Playing && elapsed.HasValue ? BlendSeconds : 0);
                Time = choice.Time;
                index.Select(choice.Clip);
            }
            _motion = index;
        }
        CurrentParameter = input.X;
        CurrentParameterY = input.Y;
    }

    /// <summary>Index local joint poses and trajectory windows, retaining no clip leases.</summary>
    private sealed class MotionIndex
    {
        private readonly record struct Joint(Vector3 Position, Quaternion Rotation, Vector3 Linear = default, Vector3 Angular = default)
        {
            public Joint MovingFrom(in Joint before, float hz)
            {
                Quaternion delta = Rotation * Quaternion.Conjugate(before.Rotation);
                var angular = new Vector3(delta.X, delta.Y, delta.Z) * MathF.CopySign(2 * hz, delta.W);
                return this with { Linear = (Position - before.Position) * hz, Angular = angular };
            }

            public double Distance(in Joint other, float speed)
            {
                float dot = MathF.Min(1, MathF.Abs(Quaternion.Dot(Rotation, other.Rotation)));
                double pose = Vector3.DistanceSquared(Position, other.Position) + 4 * (1 - dot * dot);
                double velocity = Vector3.DistanceSquared(Linear, other.Linear * speed) +
                    Vector3.DistanceSquared(Angular, other.Angular * speed);
                return pose / (1 + pose) + velocity / (100 + velocity);
            }
        }

        private readonly record struct Path(Vector2 Near, Vector2 Far);
        private sealed record Clip(Path[] Paths, Joint[] Joints, double Step, int Frames)
        {
            public Path Min, Max;
            public double[]? Scores;
            public bool Scored;
        }
        private readonly AssetCatalog _catalog;
        private readonly Guid[] _ids;
        private readonly Vector2[] _points;
        private readonly float[] _thresholds;
        private readonly Binding[] _bindings;
        private readonly Joint[] _pose, _queryPose;
        private Vector2 _input, _future;
        private float _speed, _weight;
        private readonly Clip[] _clips;
        private readonly int _root;
        private readonly bool _loop;
        private readonly double _extent;
        private int _active = -1;
        private double _next;
        public readonly Binding? Root;
        public int Count { get; private set; }
        public int Selected => _active;
        public long Bytes { get; private set; }

        public ReadOnlySpan<double> Scores(int index)
        {
            var clip = _clips[index];
            if (clip.Scores == null)
            {
                clip.Scores = new double[clip.Frames];
                Bytes += sizeof(double) * clip.Frames;
            }
            if (!clip.Scored)
            {
                for (int f = 0; f < clip.Frames; f++)
                    clip.Scores[f] = Score(clip, f, TrajectoryCost(clip, f));
                clip.Scored = true;
            }
            return clip.Scores;
        }

        public int Searches { get; private set; }
        public int Changes { get; private set; }
        public double Cost { get; private set; }

        public MotionIndex(AnimationPlayer player, AssetManager assets)
        {
            _catalog = assets.Catalog;
            _root = player.MotionRoot;
            _loop = player.Loop;
            _ids = [.. player.BlendClips];
            _thresholds = [.. player.Thresholds];
            _points = [.. player.BlendPoints];
            if (player._nodes.Count is 0 or > 256) throw new InvalidDataException("Motion search requires 1–256 bound nodes.");
            if (_root >= 0 && !player._nodes.TryGetValue(_root, out Root))
                throw new InvalidDataException("Motion root is not bound to this model.");
            _bindings = new Binding[player._nodes.Count];
            _pose = new Joint[_bindings.Length];
            _queryPose = new Joint[_bindings.Length];
            Bytes = 2L * _pose.Length * Unsafe.SizeOf<Joint>();
            var elements = new Dictionary<int, int>();
            foreach (var (id, binding) in player._nodes)
            {
                _bindings[elements.Count] = binding;
                elements.Add(id, elements.Count);
            }
            _clips = new Clip[_ids.Length];
            Vector2 min = new(float.MaxValue), max = new(float.MinValue);
            for (int i = 0; i < _clips.Length; i++)
            {
                using var lease = assets.AcquireAnimation(_ids[i]);
                Vector2 target = _points.Length == 0 ? new(_thresholds[i], 0) : _points[i];
                var clip = Bake(lease.Value, target, elements);
                _clips[i] = clip;
                Bytes += (long)clip.Joints.Length * Unsafe.SizeOf<Joint>() + (clip.Paths.Length + 2) * Unsafe.SizeOf<Path>();
                clip.Min = clip.Max = clip.Paths[0];
                foreach (var path in clip.Paths)
                {
                    clip.Min = new(Vector2.Min(clip.Min.Near, path.Near), Vector2.Min(clip.Min.Far, path.Far));
                    clip.Max = new(Vector2.Max(clip.Max.Near, path.Near), Vector2.Max(clip.Max.Far, path.Far));
                }
                min = Vector2.Min(min, Vector2.Min(clip.Min.Near, clip.Min.Far));
                max = Vector2.Max(max, Vector2.Max(clip.Max.Near, clip.Max.Far));
            }
            _extent = Math.Max(0.001, Math.Max((double)max.X - min.X, (double)max.Y - min.Y));
            Observe(0);
        }

        public bool Matches(AnimationPlayer player, AssetCatalog assets) =>
            ReferenceEquals(_catalog, assets) && _root == player.MotionRoot && _loop == player.Loop &&
            _ids.AsSpan().SequenceEqual(player.BlendClips) && _thresholds.AsSpan().SequenceEqual(player.Thresholds) &&
            _points.AsSpan().SequenceEqual(player.BlendPoints);

        private Clip Bake(ModelAnimation data, Vector2 target, Dictionary<int, int> elements)
        {
            if (data.Duration is < 0.001 or > 600) throw new InvalidDataException("Motion clips must last 1 ms to 10 minutes.");
            int frames = (int)Math.Ceiling(data.Duration * 30);
            Count += frames;
            int width = _pose.Length;
            if (Count > 32768 || Count * width > 1048576)
                throw new InvalidDataException("Motion index exceeds 32768 poses or 1048576 joint samples.");
            var joints = new Joint[frames * width];
            double step = data.Duration / frames;
            var position = new ModelTrack?[width];
            var rotation = new ModelTrack?[width];
            foreach (var track in data.Tracks)
            {
                if (track.Keys.Length == 0 || !elements.TryGetValue(track.Element, out int slot)) continue;
                if (track.Type == TrackType.Position) position[slot] = track;
                if (track.Type == TrackType.Rotation) rotation[slot] = track;
            }
            int root = _root >= 0 ? elements[_root] : -1;
            var motion = root >= 0 ? position[root] : null;
            Path[] paths = motion == null ? [new(target, target)] : new Path[frames];
            for (int f = 0; f < frames; f++)
            {
                double t = data.Start + step * f;
                for (int j = 0; j < width; j++)
                {
                    var rest = _bindings[j].Rest;
                    var p = rest.Position;
                    var q = rest.Rotation;
                    if (position[j] is { } pos) p = Sample(pos, t);
                    if (rotation[j] is { } rot)
                    {
                        var v = ModelAnimation.Sample(rot, t);
                        q = Quaternion.Normalize(new(v.X, v.Y, v.Z, v.W));
                    }
                    if (j == root) p = new(0, p.Y, 0);
                    if (!float.IsFinite(p.LengthSquared()) || !float.IsFinite(q.LengthSquared()))
                        throw new InvalidDataException("Invalid motion pose.");
                    int index = f * width + j;
                    var joint = new Joint(p, q);
                    joints[index] = f == 0 ? joint : joint.MovingFrom(joints[index - width], (float)(1 / step));
                }
                if (motion != null)
                    paths[f] = new(Trajectory(motion, data, t, 0.2), Trajectory(motion, data, t, 0.5));
            }
            if (frames > 1)
                for (int j = 0; j < width; j++)
                    joints[j] = joints[j] with { Linear = joints[width + j].Linear, Angular = joints[width + j].Angular };
            return new(paths, joints, step, frames);
        }

        private static Vector3 Sample(ModelTrack track, double t)
        {
            var p = ModelAnimation.Sample(track, t);
            return new(p.X, p.Y, p.Z);
        }

        private Vector2 Trajectory(ModelTrack track, ModelAnimation data, double t, double horizon)
        {
            double end = t + horizon;
            Vector3 delta = default;
            if (end > data.End && _loop)
            {
                double cycles = Math.Floor((end - data.Start) / data.Duration);
                end -= cycles * data.Duration;
                delta = (Sample(track, data.End) - Sample(track, data.Start)) * (float)cycles;
            }
            delta += Sample(track, Math.Min(end, data.End)) - Sample(track, t);
            Vector2 speed = new Vector2(delta.X, -delta.Z) / (float)horizon;
            if (!float.IsFinite(speed.LengthSquared())) throw new InvalidDataException("Invalid motion trajectory.");
            return _points.Length == 0 ? new(speed.Length(), 0) : speed;
        }

        public void Observe(double delta)
        {
            for (int i = 0; i < _pose.Length; i++)
            {
                var binding = _bindings[i];
                var local = binding.Transform.Local;
                var p = binding == Root ? new Vector3(0, local.Position.Y, 0) : local.Position;
                var current = new Joint(p, local.Rotation);
                _pose[i] = delta > 1e-6 ? current.MovingFrom(_pose[i], (float)(1 / delta)) : current;
            }
        }

        public bool Due(double? elapsed) => elapsed == null || (_next -= elapsed.Value) <= 1e-9;

        public void Select(int clip)
        {
            _active = clip;
            Changes++;
        }

        public (int Clip, double Time) Search(AnimationPlayer player, Vector2 input, Vector2 future, bool restart)
        {
            _next = 0.1;
            Searches++;
            // Observe can change the live pose before the inspector requests costs.
            // Keep only this query's inputs until the next search.
            _pose.CopyTo(_queryPose, 0);
            _input = input;
            _future = future;
            _speed = player.Speed;
            _weight = player.PoseWeight;
            double transition = restart ? 0 : 0.0025;
            // Keep playing unless another pose improves the score enough to pay for a transition.
            int selected = -1;
            double time = 0;
            double best = double.PositiveInfinity;
            if (!restart)
            {
                var playing = _clips[_active];
                int index = Math.Min((int)(player.Time / playing.Step), playing.Frames - 1);
                best = Score(playing, index, TrajectoryCost(playing, index));
            }
            for (int i = 0; i < _clips.Length; i++)
            {
                var clip = _clips[i];
                clip.Scored = false;
                bool active = !restart && i == _active;
                if (active && Root == null) continue;
                // Joint penalties are nonnegative. The distance to each trajectory
                // box is a lower bound for every frame in this clip.
                double lower = (Error(input, Vector2.Clamp(input, clip.Min.Near, clip.Max.Near)) +
                    Error(future, Vector2.Clamp(future, clip.Min.Far, clip.Max.Far))) * 0.5;
                if (lower + transition >= best) continue;
                for (int f = 0; f < clip.Frames; f++)
                {
                    if (active && Math.Abs(f * clip.Step - player.Time) < 0.1) continue;
                    double trajectory = clip.Paths.Length == 1 ? lower : TrajectoryCost(clip, f);
                    if (trajectory + transition >= best) continue;
                    double score = Score(clip, f, trajectory) + transition;
                    if (score >= best) continue;
                    best = score;
                    selected = i;
                    time = f * clip.Step;
                }
            }
            if (!double.IsFinite(best)) throw new InvalidDataException("Invalid pose or trajectory for motion search.");
            Cost = best;
            return (selected, time);
        }

        private double TrajectoryCost(Clip clip, int frame)
        {
            var path = clip.Paths[clip.Paths.Length == 1 ? 0 : frame];
            return (Error(_input, path.Near) + Error(_future, path.Far)) * 0.5;
        }

        private double Score(Clip clip, int frame, double trajectory)
        {
            if (_weight == 0) return trajectory;
            double pose = 0;
            int first = frame * _queryPose.Length;
            for (int i = 0; i < _queryPose.Length; i++)
                pose += _queryPose[i].Distance(clip.Joints[first + i], _speed);
            return trajectory + _weight * pose / _queryPose.Length;
        }

        private double Error(Vector2 desired, Vector2 sample)
        {
            double x = ((double)sample.X - desired.X) / _extent;
            double y = ((double)sample.Y - desired.Y) / _extent;
            return x * x + y * y;
        }
    }
}
