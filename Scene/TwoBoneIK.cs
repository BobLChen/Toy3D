using System.Numerics;
using Toy3D.Core.Geometry;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

/// <summary>Attach to the hand or foot. Its parent and grandparent are the two joints.
/// The target and optional bend hint are in world space. Use rigid, uniformly scaled parents.</summary>
[EngineType("TwoBoneIK")]
public sealed partial class TwoBoneIK : ScriptComponent
{
    [EngineProperty] public GameObject? Target { get; set; }
    [EngineProperty] public GameObject? Pole { get; set; }
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float Weight { get; set; } = 1;
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float RotationWeight { get; set; }
    private readonly JointRotation _upper = new(), _lower = new(), _tip = new();

    private sealed class JointRotation
    {
        private Transform? _node;
        private Quaternion _saved, _applied;

        public void Restore()
        {
            if (_node is { IsAlive: true } && _node.Rotation == _applied) _node.Rotation = _saved;
            _node = null;
        }

        public void Apply(GameObject node, Quaternion world, float weight)
        {
            _node = node.Transform;
            _saved = _node.Rotation;
            var rotation = node.Parent == null ? world : Quaternion.Inverse(Transform3.FromMatrix(node.Parent.World).Rotation) * world;
            _node.Rotation = _applied = Quaternion.Normalize(Quaternion.Slerp(_saved, rotation, weight));
        }
    }

    internal void Solve()
    {
        if (!GroundFoot || Weight == 0) ReleaseFoot();
        if (Node.Parent is not { Parent: { } root } middle) { ReleaseFoot(); return; }
        if (!(Weight is >= 0 and <= 1 && RotationWeight is >= 0 and <= 1))
            throw new InvalidDataException("Invalid IK weight.");
        if (Pole != null && (Pole.Scene != Node.Scene || SceneWorld.IsDescendant(Pole, root)))
            throw new InvalidDataException("IK pole must be outside the driven chain in the same scene.");
        Vector3 goal;
        Quaternion orientation;
        if (GroundFoot)
        {
            if (Weight == 0 || !FootTarget(root, middle, out goal, out orientation)) return;
        }
        else
        {
            if (Target is not { IsAlive: true } target) return;
            if (target.Scene != Node.Scene || SceneWorld.IsDescendant(target, root))
                throw new InvalidDataException("IK target must be outside the driven chain in the same scene.");
            var world = target.World;
            goal = world.Translation;
            orientation = RotationWeight > 0 ? Transform3.FromMatrix(world).Rotation : default;
        }
        if (Weight > 0)
        {
            var origin = root.World.Translation;
            var elbow = middle.World.Translation;
            var tip = Node.World.Translation;
            float a = Vector3.Distance(origin, elbow);
            float b = Vector3.Distance(elbow, tip);
            if (a <= 1e-6f || b <= 1e-6f) return;
            var to = goal - origin;
            float d = to.Length();
            var axis = d > 1e-6f ? to / d : (elbow - origin) / a;
            d = Math.Clamp(d, Math.Max(1e-6f, Math.Abs(a - b)), a + b);
            var hint = (Pole?.World.Translation ?? elbow) - origin;
            var bend = hint - Vector3.Dot(hint, axis) * axis;
            if (bend.LengthSquared() < 1e-10f) bend = Perpendicular(axis);
            float along = Math.Clamp(((a - b) * (a + b) + d * d) / (2 * d), -a, a);
            var delta = axis * along + Vector3.Normalize(bend) * MathF.Sqrt(Math.Max(0, a * a - along * along));
            var rotation = Align(elbow - origin, delta) * Transform3.FromMatrix(root.World).Rotation;
            _upper.Apply(root, rotation, Weight);
            elbow = middle.World.Translation;
            var next = origin + axis * d - elbow;
            if (next.LengthSquared() > 1e-12f)
            {
                rotation = Align(Node.World.Translation - elbow, next) * Transform3.FromMatrix(middle.World).Rotation;
                _lower.Apply(middle, rotation, Weight);
            }
        }
        if (RotationWeight > 0) _tip.Apply(Node, orientation, RotationWeight);
    }

    private static Vector3 Perpendicular(Vector3 axis) =>
        Vector3.Cross(axis, Math.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);

    private static Quaternion Align(Vector3 from, Vector3 to)
    {
        var a = Vector3.Normalize(from);
        var b = Vector3.Normalize(to);
        float dot = Math.Clamp(Vector3.Dot(a, b), -1, 1);
        if (dot < -0.999999f) return new(Vector3.Normalize(Perpendicular(a)), 0);
        return Quaternion.Normalize(new(Vector3.Cross(a, b), 1 + dot));
    }

    internal void Restore()
    {
        _tip.Restore();
        _lower.Restore();
        _upper.Restore();
    }

    public override void Stop()
    {
        Restore();
        ReleaseFoot();
    }
}
