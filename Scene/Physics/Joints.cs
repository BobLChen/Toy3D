using System.Numerics;
using Toy3D.Core.Reflection;
using static Toy3D.Scenes.PhysX;

namespace Toy3D.Scenes;

public enum JointKind { Fixed, Ball, Hinge, Slider, Distance }

/// <summary>Local anchor frames, X axis for hinges and sliders. A null target anchors to world space.</summary>
[EngineType("Joint")]
public sealed class Joint : Component
{
    [EngineProperty] public JointKind Kind { get; set; }
    [EngineProperty] public GameObject? Connected { get; set; }
    [EngineProperty] public Vector3 Anchor { get; set; }
    [EngineProperty] public Vector3 ConnectedAnchor { get; set; }
    [EngineProperty] public Quaternion Frame { get; set; } = Quaternion.Identity;
    [EngineProperty] public Quaternion ConnectedFrame { get; set; } = Quaternion.Identity;
    [EngineProperty] public bool CollideConnected { get; set; }
    [EngineProperty] public bool Limits { get; set; }
    [EngineProperty] public float Minimum { get; set; }
    [EngineProperty] public float Maximum { get; set; } = 1;
    [EngineProperty(Minimum = 0)] public float Stiffness { get; set; }
    [EngineProperty(Minimum = 0)] public float Damping { get; set; }
    [EngineProperty] public float MotorDegreesPerSecond { get; set; }
    [EngineProperty(Minimum = 0)] public float MotorTorque { get; set; }
    [EngineProperty(Minimum = 0)] public float BreakForce { get; set; }
    [EngineProperty(Minimum = 0)] public float BreakTorque { get; set; }
    public bool Broken { get; internal set; }
    public event Action? Broke;
    public void Repair() => Broken = false;
    internal void Notify() => Broke?.Invoke();

    internal JointData Describe()
    {
        const float radians = MathF.PI / 180;
        if (Connected == Node || Connected != null && (!Connected.IsAlive || Connected.Scene != Node.Scene) ||
            !Enum.IsDefined(Kind) || !float.IsFinite(Anchor.LengthSquared() + ConnectedAnchor.LengthSquared() +
                Frame.LengthSquared() + ConnectedFrame.LengthSquared() + Minimum * Minimum + Maximum * Maximum +
                Stiffness + Damping + MotorTorque + BreakForce + BreakTorque + MathF.Abs(MotorDegreesPerSecond)) ||
            Frame.LengthSquared() < 1e-8f || ConnectedFrame.LengthSquared() < 1e-8f ||
            Stiffness < 0 || Damping < 0 || MotorTorque < 0 || BreakForce < 0 || BreakTorque < 0 ||
            Kind == JointKind.Distance && (Minimum < 0 || Minimum > Maximum) ||
            Limits && Kind == JointKind.Hinge && (Minimum <= -360 || Maximum >= 360 || Minimum >= Maximum) ||
            Limits && Kind == JointKind.Slider && Minimum >= Maximum)
            throw new InvalidDataException($"Invalid joint on '{Node.Name}'.");
        float scale = Kind == JointKind.Hinge ? radians : 1;
        return new(new(Anchor, Quaternion.Normalize(Frame)), new(ConnectedAnchor, Quaternion.Normalize(ConnectedFrame)),
            Kind, (Limits ? 1u : 0) | (CollideConnected ? 2u : 0), Minimum * scale, Maximum * scale, Stiffness, Damping,
            MotorDegreesPerSecond * radians, MotorTorque, BreakForce, BreakTorque);
    }
}

public sealed partial class PhysicsWorld
{
    private readonly record struct Link(Actor First, Actor? Second, JointData Data, nint Handle);
    private readonly Dictionary<Joint, Link> _links = [];
    private readonly List<Joint> _broken = [];
    public int JointCount => _links.Count;

    private void Detach(Joint joint)
    {
        if (_links.Remove(joint, out var link))
        {
            pxDisconnect(_native!, link.Handle);
            pxWake(link.First.Handle);
            if (link.Second?.Definition.Motion == Motion.Dynamic) pxWake(link.Second.Handle);
        }
    }

    private void SyncJoints()
    {
        foreach (var (joint, link) in _links)
            if (!joint.IsAlive || !joint.Enabled || joint.Broken || joint.Connected != link.Second?.Collider.Node)
                Detach(joint);
        foreach (var actor in _dynamic)
        {
            if (actor.Collider.Node.Get<Joint>() is not { Enabled: true, Broken: false } joint) continue;
            var data = joint.Describe();
            Actor? other = null;
            if (joint.Connected != null && (joint.Connected.Get<Collider>() is not { } target ||
                !_actors.TryGetValue(target, out other))) continue;
            if (_links.TryGetValue(joint, out var previous))
            {
                if (previous.Data == data && previous.Second == other) continue;
                Detach(joint);
            }
            nint handle = pxConnect(_native!, actor.Handle, other?.Handle ?? 0, data);
            if (handle == 0) throw new InvalidOperationException($"Cannot create joint on '{joint.Node.Name}'.");
            _links.Add(joint, new(actor, other, data, handle));
            pxWake(actor.Handle);
        }
    }

    private void ReadJoints()
    {
        foreach (var (joint, link) in _links)
        {
            if (pxBroken(link.Handle) == 0) continue;
            Detach(joint);
            joint.Broken = true;
            _broken.Add(joint);
        }
        foreach (var joint in _broken)
            if (joint.IsAlive) joint.Notify();
        _broken.Clear();
    }
}
