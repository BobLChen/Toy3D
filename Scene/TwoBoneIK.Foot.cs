using System.Numerics;
using Toy3D.Core.Geometry;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

public sealed partial class TwoBoneIK
{
    [EngineProperty] public bool GroundFoot { get; set; }
    [EngineProperty] public int GroundLayers { get; set; } = -1;
    [EngineProperty(Minimum = 0, Maximum = 85)] public float SlopeLimit { get; set; } = 48;
    [EngineProperty(Minimum = 0, Maximum = 2, Step = 0.005)] public float SoleHeight { get; set; } = 0.06f;
    [EngineProperty] public Vector3 SoleUp { get; set; } = Vector3.UnitY;
    [EngineProperty(Minimum = 0.001, Maximum = 2, Step = 0.01)] public float StepUp { get; set; } = 0.22f;
    [EngineProperty(Minimum = 0.001, Maximum = 2, Step = 0.01)] public float PlantHeight { get; set; } = 0.08f;
    [EngineProperty(Minimum = 0, Maximum = 2, Step = 0.01)] public float ReleaseMargin { get; set; } = 0.06f;
    [EngineProperty(Minimum = 0, Maximum = 2, Step = 0.01)] public float LockRadius { get; set; } = 0.24f;

    public Collider? PlantedOn { get; private set; }
    public Vector3 ContactPoint { get; private set; }
    public Vector3 ContactNormal { get; private set; }
    private Vector3 _localPoint;

    public void ReleaseFoot()
    {
        PlantedOn = null;
        ContactPoint = ContactNormal = default;
    }

    // The animation was restored and sampled before this pass. Never feed the solved foot
    // back into the contact test, or the first plant would prevent every subsequent lift.
    private bool FootTarget(GameObject upper, GameObject lower, out Vector3 goal, out Quaternion orientation)
    {
        if (!(SoleHeight is >= 0 and <= 2 && StepUp is >= 0.001f and <= 2 && PlantHeight is >= 0.001f and <= 2 &&
            ReleaseMargin is >= 0 and <= 2 && LockRadius is >= 0 and <= 2 && SlopeLimit is >= 0 and <= 85 &&
            SoleUp.LengthSquared() > 1e-10f && float.IsFinite(SoleUp.LengthSquared())))
            throw new InvalidDataException("Invalid foot contact settings.");
        goal = default;
        orientation = default;
        var character = upper;
        for (var n = upper; n != null; n = n.Parent)
        {
            if (n.Get<AnimationPlayer>() != null) character = n;
            if (n.Get<CharacterMotor>() is not { Enabled: true } motor) continue;
            if (!motor.Grounded && Node.Scene.Physics.Steps != 0 && motor.Layers != 0) { ReleaseFoot(); return false; }
            character = n;
            break;
        }

        var animated = Node.World;
        var sole = animated.Translation - Vector3.UnitY * SoleHeight;
        float slope = MathF.Cos(float.DegreesToRadians(SlopeLimit));
        var support = PlantedOn;
        ReleaseFoot();
        bool locked = false;
        RaycastHit contact = default;
        if (LockRadius > 0 && support is { IsAlive: true, Enabled: true } && support.Node.ActiveInHierarchy)
        {
            var anchor = Vector3.Transform(_localPoint, support.Node.World);
            var offset = sole - anchor;
            locked = offset.X * offset.X + offset.Z * offset.Z <= LockRadius * LockRadius &&
                Probe(new(anchor.X, sole.Y, anchor.Z), PlantHeight + ReleaseMargin, out contact) &&
                contact.Collider == support && MathF.Abs(anchor.Y - contact.Point.Y) < 0.005f;
        }
        if (!locked && !Probe(sole, PlantHeight, out contact)) return false;

        goal = contact.Point + contact.Normal * SoleHeight;
        var hip = upper.World.Translation;
        var knee = lower.World.Translation;
        float a = Vector3.Distance(hip, knee);
        float b = Vector3.Distance(knee, animated.Translation);
        float reach = Vector3.Distance(hip, goal);
        if (Math.Min(a, b) < 1e-6f || reach > a + b + 1e-5f || reach < Math.Abs(a - b) - 1e-5f)
            return false;
        PlantedOn = contact.Collider;
        ContactPoint = contact.Point;
        ContactNormal = contact.Normal;
        if (!locked) _localPoint = Vector3.Transform(ContactPoint, Transform3.Inverse(PlantedOn.Node.World));
        if (RotationWeight > 0)
        {
            var rotation = Transform3.FromMatrix(animated).Rotation;
            orientation = Align(Vector3.Transform(SoleUp, rotation), ContactNormal) * rotation;
        }
        return true;

        bool Probe(Vector3 position, float down, out RaycastHit floor)
        {
            foreach (var hit in Node.Scene.Physics.RaycastAll(position + Vector3.UnitY * StepUp, -Vector3.UnitY,
                StepUp + down, GroundLayers, triggers: false))
            {
                if (SceneWorld.IsDescendant(hit.Collider.Node, character) || SceneWorld.IsDescendant(Node, hit.Collider.Node))
                    continue;
                if (hit.Normal.Y < slope) break;
                floor = hit;
                return true;
            }
            floor = default;
            return false;
        }
    }
}
