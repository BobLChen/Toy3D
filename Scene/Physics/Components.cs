using System.Numerics;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

public enum ColliderShape { Box, Sphere, Capsule, TriangleMesh, ConvexHull }

/// <summary>Point and inward normal describe the first contact. Impulse sums normal impulses on this body in N·s.
/// Exits and triggers carry zero vectors.</summary>
public readonly record struct Collision(Collider Other, bool IsTrigger, Vector3 Point, Vector3 Normal, Vector3 Impulse = default);
public readonly record struct RaycastHit(Collider Collider, float Distance, Vector3 Point, Vector3 Normal);

/// <summary>A shape is static unless the same node has an enabled rigid body. Dimensions are in local metres.</summary>
[EngineType("Collider")]
public sealed class Collider : Component
{
    // The native shape matches these settings until an edit or removal.
    // Body properties, world pose and mesh revisions are checked independently.
    internal long SyncedAt;
    internal RigidBody? SyncedBody;
    internal int SourceIndex = -1;

    private void Change<T>(ref T current, T value)
    {
        if (EqualityComparer<T>.Default.Equals(current, value)) return;
        current = value;
        SyncedAt = 0;
    }

    [EngineProperty] public ColliderShape Shape { get; set => Change(ref field, value); }
    [EngineProperty] public Guid Mesh { get; set => Change(ref field, value); }
    [EngineProperty] public Vector3 Center { get; set => Change(ref field, value); }
    [EngineProperty] public Vector3 Size { get; set => Change(ref field, value); } = Vector3.One;
    [EngineProperty(Minimum = 0.001, Step = 0.05)] public float Radius { get; set => Change(ref field, value); } = 0.5f;
    [EngineProperty(Minimum = 0.001, Step = 0.05)] public float Height { get; set => Change(ref field, value); } = 2;
    [EngineProperty(Minimum = 0, Step = 0.05)] public float StaticFriction { get; set => Change(ref field, value); } = 0.6f;
    [EngineProperty(Minimum = 0, Step = 0.05)] public float DynamicFriction { get; set => Change(ref field, value); } = 0.5f;
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.05)] public float Restitution { get; set => Change(ref field, value); } = 0.1f;
    [EngineProperty] public bool IsTrigger
    {
        get;
        set
        {
            // A trigger that has just become solid must already be visible to queries
            // even though its native shape will be replaced on the next sync.
            if (field && !value) Node?.Scene?.Physics.IncludePendingSolids();
            Change(ref field, value);
        }
    }
    [EngineProperty(Minimum = 0, Maximum = 31)] public int Layer { get; set => Change(ref field, value); }
    [EngineProperty] public int CollisionMask { get; set => Change(ref field, value); } = -1;

    public event Action<Collision>? Entered;
    public event Action<Collision>? Exited;

    internal void Notify(bool enter, Collision collision)
    {
        if (enter) Entered?.Invoke(collision);
        else Exited?.Invoke(collision);
    }

    internal void Validate()
    {
        if (!Enum.IsDefined(Shape) || !float.IsFinite(Center.LengthSquared() + Size.LengthSquared()) ||
            !(Size.X > 0 && Size.Y > 0 && Size.Z > 0 && Radius >= 0.001f && Height >= 0.001f) ||
            !(StaticFriction >= 0 && DynamicFriction >= 0 && Restitution is >= 0 and <= 1) ||
            !float.IsFinite(Radius + Height + StaticFriction + DynamicFriction) || Layer is < 0 or > 31)
            throw new InvalidDataException($"Invalid collider dimensions, layer or material on '{Node.Name}'.");
    }
}

[EngineType("RigidBody")]
public sealed class RigidBody : Component
{
    internal bool NeedsSync;

    private void Change<T>(ref T current, T value) where T : struct, IEquatable<T>
    {
        if (!current.Equals(value)) NeedsSync = true;
        current = value;
    }

    internal bool RequiresSync(bool wake, bool apply) =>
        NeedsSync || wake && UseGravity || apply && Pending.Any;

    [EngineProperty(Minimum = 0.001, Step = 0.1)] public float Mass { get; set => Change(ref field, value); } = 1;
    [EngineProperty] public bool IsKinematic { get; set => Change(ref field, value); }
    [EngineProperty] public bool UseGravity { get; set => Change(ref field, value); } = true;
    [EngineProperty] public bool Continuous { get; set => Change(ref field, value); }
    [EngineProperty(Minimum = 0, Step = 0.01)] public float LinearDamping { get; set => Change(ref field, value); }
    [EngineProperty(Minimum = 0, Step = 0.01)] public float AngularDamping { get; set => Change(ref field, value); } = 0.05f;
    [EngineProperty] public Vector3 LinearVelocity { get; set => Change(ref field, value); }
    [EngineProperty] public Vector3 AngularVelocity { get; set => Change(ref field, value); }
    public bool IsSleeping { get; internal set; }
    internal PhysX.Forces Pending;

    public void AddForce(Vector3 newtons) => Accumulate(ref Pending.Force, newtons);
    public void AddImpulse(Vector3 newtonSeconds) => Accumulate(ref Pending.Impulse, newtonSeconds);
    public void AddTorque(Vector3 newtonMetres) => Accumulate(ref Pending.Torque, newtonMetres);
    public void AddAngularImpulse(Vector3 impulse) => Accumulate(ref Pending.AngularImpulse, impulse);

    internal Vector3? LocalMassCenter;
    public Vector3 CenterOfMass => Vector3.Transform(LocalMassCenter ?? Node.Get<Collider>()?.Center ?? default, Node.World);
    public Vector3 VelocityAt(Vector3 point) => LinearVelocity + Vector3.Cross(AngularVelocity, point - CenterOfMass);

    public void AddForceAt(Vector3 force, Vector3 worldPoint) => ApplyAt(force, worldPoint, false);
    public void AddImpulseAt(Vector3 impulse, Vector3 worldPoint) => ApplyAt(impulse, worldPoint, true);

    private void ApplyAt(Vector3 amount, Vector3 point, bool impulse)
    {
        var result = Pending;
        var spin = Vector3.Cross(point - CenterOfMass, amount);
        if (impulse)
        {
            Accumulate(ref result.Impulse, amount);
            Accumulate(ref result.AngularImpulse, spin);
        }
        else
        {
            Accumulate(ref result.Force, amount);
            Accumulate(ref result.Torque, spin);
        }
        Pending = result;
    }

    private void Accumulate(ref Vector3 total, Vector3 value)
    {
        if (!IsAlive || !Enabled || IsKinematic || !Node.ActiveInHierarchy || Node.Get<Collider>() is not { Enabled: true })
            throw new InvalidOperationException("Forces require an active dynamic body and collider.");
        if (!float.IsFinite((total + value).LengthSquared())) throw new ArgumentOutOfRangeException(nameof(value));
        total += value;
    }

    internal void Validate()
    {
        if (!(Mass >= 0.001f && LinearDamping >= 0 && AngularDamping >= 0) ||
            !float.IsFinite(Mass + LinearDamping + AngularDamping + LinearVelocity.LengthSquared() + AngularVelocity.LengthSquared()))
            throw new InvalidDataException($"Invalid mass, damping or velocity on '{Node.Name}'.");
    }

    internal void ResetSimulation()
    {
        LocalMassCenter = null;
        Pending = default;
        IsSleeping = false;
    }
}
