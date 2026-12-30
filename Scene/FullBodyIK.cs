using System.Numerics;
using Toy3D.Core.Geometry;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

/// <summary>Drive a point under the nearest FullBodyIK root toward a world-space marker.</summary>
[EngineType("IKGoal")]
public sealed class IKGoal : PresentationScript
{
    [EngineProperty] public GameObject? Target { get; set; }
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float PositionWeight { get; set; } = 1;
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float RotationWeight { get; set; }
    [EngineProperty(Minimum = 0.01, Maximum = 100)] public float Priority { get; set; } = 1;

    public Transform3 MarkerPose()
    {
        var pose = FullBodyIK.Canonical(Transform3.FromMatrix(Node.World));
        return pose with { Scale = Vector3.One };
    }

    internal FullBodyIK? Root()
    {
        for (GameObject? joint = Node; joint != null; joint = joint.Parent)
            if (joint.Get<FullBodyIK>() is { } root) return root;
        return null;
    }

    internal void Validate()
    {
        if (!(PositionWeight is >= 0 and <= 1 && RotationWeight is >= 0 and <= 1 && Priority is >= 0.01f and <= 100))
            throw new InvalidDataException("Invalid IK goal weight or priority.");
        if (Target != null && (!Target.IsAlive || Target.Scene != Node.Scene ||
            Root() is { } root && SceneWorld.IsDescendant(Target, root.Node)))
            throw new InvalidDataException("Place the IK goal outside the driven hierarchy in the same scene.");
    }
}

/// <summary>Optional joint mobility, rotation cone about the animated pose, and initial local bend in degrees.</summary>
[EngineType("IKJoint")]
public sealed class IKJoint : PresentationScript
{
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float Mobility { get; set; } = 1;
    [EngineProperty(Minimum = 0, Maximum = 180)] public float MaxAngle { get; set; } = 180;
    [EngineProperty] public Vector3 PreferredBend { get; set; }

    internal void Validate()
    {
        if (!(Mobility is >= 0 and <= 1 && MaxAngle is >= 0 and <= 180 && PreferredBend.LengthSquared() <= 180 * 180))
            throw new InvalidDataException("Invalid IK joint mobility, angle limit or preferred bend.");
    }
}

/// <summary>Simultaneous damped least squares on the union of all active chains. Changes rotations and optional root offset only.</summary>
[EngineType("FullBodyIK")]
public sealed partial class FullBodyIK : PresentationScript
{
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float Weight { get; set; } = 1;
    [EngineProperty(Minimum = 1, Maximum = 48)] public int Iterations { get; set; } = 16;
    [EngineProperty(Minimum = 0.001, Maximum = 1, Step = 0.001)] public float Damping { get; set; } = 0.04f;
    [EngineProperty(Minimum = 0.0001, Maximum = 0.1, Step = 0.0001)] public float Tolerance { get; set; } = 0.001f;
    [EngineProperty(Minimum = 0, Maximum = 10, Step = 0.01)] public float MaxRootShift { get; set; }
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float RootMobility { get; set; } = 0.25f;
    public int ActiveGoals => _goals.Count;
    public int JointCount => _bones.Count;
    public int IterationsUsed { get; private set; }
    public float PositionError { get; private set; }
    public float RotationError { get; private set; }
    public Vector3 RootShift { get; private set; }

    private const int MaxGoals = 16, MaxBones = 128;
    private sealed class Bone
    {
        public Transform Transform = null!;
        public int Parent, Mask;
        public float Limit, Mobility;
        public Vector3 Scale, Position, Preferred;
        public Quaternion Original, Local, World, Basis;
    }

    private readonly record struct Goal(int Tip, int Bit, Vector3 Position, Quaternion Rotation,
        bool Translate, bool Orient, float Priority);
    private readonly Dictionary<GameObject, int> _indices = [];
    private readonly List<Bone> _bones = [], _pool = [];
    private readonly List<Goal> _goals = [];
    private Transform3 _parent;
    private Vector3 _initial, _applied;
    private bool _solved;

    internal void Validate()
    {
        if (!(Weight is >= 0 and <= 1 && Iterations is >= 1 and <= 48 && Damping is >= 0.001f and <= 1 &&
            Tolerance is >= 0.0001f and <= 0.1f && MaxRootShift is >= 0 and <= 10 && RootMobility is >= 0 and <= 1))
            throw new InvalidDataException("Invalid full-body IK settings.");
    }

    internal void Solve(List<ScriptComponent> scripts)
    {
        Validate();
        if (Weight == 0) return;
        foreach (var script in scripts)
        {
            if (script is not IKGoal { IsAlive: true, Enabled: true, Target: { IsAlive: true, ActiveInHierarchy: true } target } point ||
                !point.Node.ActiveInHierarchy || point.Root() != this) continue;
            point.Validate();
            if (point.PositionWeight == 0 && point.RotationWeight == 0) continue;
            if (_goals.Count == MaxGoals) throw new InvalidDataException($"A full-body rig supports {MaxGoals} goals.");
            if (_goals.Count == 0)
            {
                _initial = Node.Transform.Position;
                _parent = Node.Parent == null ? Transform3.Identity : Canonical(Transform3.FromMatrix(Node.Parent.World));
                Uniform(_parent.Scale);
            }
            int index = AddBone(point.Node);
            var tip = _bones[index];
            int bit = 1 << _goals.Count;
            for (int i = index; i >= 0; i = _bones[i].Parent) _bones[i].Mask |= bit;
            var world = target.World;
            var rotation = point.RotationWeight == 0 ? tip.World : Canonical(Transform3.FromMatrix(world)).Rotation;
            _goals.Add(new(index, bit, Vector3.Lerp(tip.Position, world.Translation, Weight * point.PositionWeight),
                Quaternion.Slerp(tip.World, rotation, Weight * point.RotationWeight),
                point.PositionWeight > 0, point.RotationWeight > 0, point.Priority));
        }
        if (_goals.Count == 0) return;
        Optimize();
        _applied = _initial + Vector3.Transform(RootShift, Quaternion.Conjugate(_parent.Rotation)) / _parent.Scale;
        if (!float.IsFinite(_applied.LengthSquared())) throw new InvalidDataException("Unrepresentable IK root.");
        foreach (var bone in _bones)
            if (!float.IsFinite(bone.Local.LengthSquared())) throw new InvalidDataException("Unrepresentable IK rotation.");
        foreach (var bone in _bones) bone.Transform.Rotation = bone.Local;
        Node.Transform.Position = _applied;
        _solved = true;
    }

    private int AddBone(GameObject node)
    {
        if (_indices.TryGetValue(node, out int known)) return known;
        int parent = node == Node ? -1 : AddBone(node.Parent!);
        int index = _bones.Count;
        if (index == MaxBones) throw new InvalidDataException($"A full-body rig supports {MaxBones} driven joints.");
        if (_pool.Count == index) _pool.Add(new());
        var joint = _pool[index];
        _bones.Add(joint);
        _indices.Add(node, index);
        joint.Transform = node.Transform;
        joint.Parent = parent;
        joint.Mask = 0;
        var local = node.Transform.Local;
        _ = local.Matrix;
        Uniform(local.Scale);
        var basis = Canonical(local with { Rotation = Quaternion.Identity });
        joint.Basis = basis.Rotation;
        joint.Scale = basis.Scale * (parent < 0 ? _parent.Scale : _bones[parent].Scale);
        joint.Original = local.Rotation;
        joint.Local = Quaternion.Normalize(local.Rotation);
        if (node.Get<IKJoint>() is { Enabled: true } limit)
        {
            limit.Validate();
            joint.Mobility = limit.MaxAngle == 0 ? 0 : limit.Mobility;
            joint.Limit = float.DegreesToRadians(limit.MaxAngle);
            joint.Preferred = limit.PreferredBend * (Weight * joint.Mobility * MathF.PI / 180);
        }
        else
        {
            joint.Mobility = 1;
            joint.Limit = MathF.PI;
            joint.Preferred = default;
        }
        Forward(joint);
        return index;
    }

    private static void Uniform(Vector3 scale)
    {
        scale = Vector3.Abs(scale);
        if (!(scale.X > 0 && Math.Abs(scale.X - scale.Y) < 1e-4f * scale.X && Math.Abs(scale.X - scale.Z) < 1e-4f * scale.X))
            throw new InvalidDataException($"Full-body IK requires uniform joint scale magnitudes, got {scale}.");
    }

    // Imported FBX roots can reflect an axis to change handedness. Keep that sign on X
    // so decomposing a moving frame never swaps the mirror axis and introduces a half turn.
    internal static Transform3 Canonical(Transform3 pose)
    {
        var s = pose.Scale;
        var turn = (s.Y < 0, s.Z < 0) switch
        {
            (true, true) => new Quaternion(1, 0, 0, 0),
            (false, true) => new Quaternion(0, 1, 0, 0),
            (true, false) => new Quaternion(0, 0, 1, 0),
            _ => Quaternion.Identity,
        };
        if ((s.Y < 0) != (s.Z < 0)) s.X = -s.X;
        return new(pose.Position, Quaternion.Normalize(pose.Rotation * turn), new(s.X, Math.Abs(s.Y), Math.Abs(s.Z)));
    }

    private void Forward(Bone joint)
    {
        var parent = joint.Parent < 0 ? null : _bones[joint.Parent];
        var q = parent?.World ?? _parent.Rotation;
        var scale = parent?.Scale ?? _parent.Scale;
        var offset = joint.Transform.Position * scale;
        joint.Position = (parent?.Position ?? (_parent.Position + RootShift)) + Vector3.Transform(offset, q);
        var relative = joint.Local * joint.Basis;
        if (scale.X < 0) relative = new(relative.X, -relative.Y, -relative.Z, relative.W);
        joint.World = Quaternion.Normalize(q * relative);
    }

    internal void Restore()
    {
        if (_solved && Node.IsAlive && Node.Transform.Position == _applied) Node.Transform.Position = _initial;
        foreach (var joint in _bones)
        {
            if (_solved && joint.Transform.IsAlive && joint.Transform.Rotation == joint.Local)
                joint.Transform.Rotation = joint.Original;
            joint.Transform = null!;
        }
        _bones.Clear();
        _indices.Clear();
        _goals.Clear();
        _solved = false;
        RootShift = default;
        IterationsUsed = 0;
        PositionError = RotationError = 0;
    }

    public override void Stop()
    {
        Restore();
        _pool.Clear();
        _normal = [];
        _rows = [];
        _residual = [];
        _columns = [];
    }
}
