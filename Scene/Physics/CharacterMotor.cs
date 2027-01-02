using System.Numerics;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

/// <summary>Y-up capsule controller. Position is the capsule centre. Optional kinematic rigid body for contact response.</summary>
[EngineType("CharacterMotor")]
public sealed class CharacterMotor : ScriptComponent
{
    [EngineProperty] public bool PlayerInput { get; set; } = true;
    [EngineProperty(Minimum = 1, Maximum = InputActions.MaxPlayers)] public int InputPlayer { get; set; } = 1;
    [EngineProperty(Minimum = 0.05)] public float Radius { get; set; } = 0.35f;
    [EngineProperty(Minimum = 0.1)] public float Height { get; set; } = 1.8f;
    [EngineProperty(Minimum = 0)] public float Speed { get; set; } = 4;
    [EngineProperty(Minimum = 0)] public float JumpHeight { get; set; } = 1.2f;
    [EngineProperty(Minimum = 0, Maximum = 85)] public float SlopeLimit { get; set; } = 48;
    [EngineProperty(Minimum = 0)] public float StepHeight { get; set; } = 0.28f;
    [EngineProperty] public int Layers { get; set; } = -1;
    [EngineProperty] public bool FaceMovement { get; set; }
    public bool Grounded { get; private set; }
    public Vector3 Velocity { get; internal set; }
    public Vector2 Intent { get; set; }
    public bool JumpRequested { get; set; }
    internal (Vector2 Axis, bool Jump, bool Sprint)? RemoteInput;
    private float _vertical;
    internal float VerticalSpeed { get => _vertical; set => _vertical = value; }

    internal void Validate()
    {
        if (InputPlayer is < 1 or > InputActions.MaxPlayers || !(Radius >= 0.05f && Height >= Radius * 2 && Speed >= 0 && JumpHeight >= 0 && StepHeight >= 0 &&
            SlopeLimit is >= 0 and <= 85 && float.IsFinite(Height + Radius + Speed + JumpHeight + StepHeight)))
            throw new InvalidDataException("Invalid character dimensions or movement limits.");
    }

    public override void Stop()
    {
        _vertical = 0;
        Intent = default;
        Velocity = default;
        Grounded = JumpRequested = false;
    }

    internal void Move(float dt)
    {
        Validate();
        if (Node.Get<RigidBody>() is { IsKinematic: false, Enabled: true })
            throw new InvalidOperationException("Use a kinematic body for a character motor.");
        const float skin = 0.01f;
        var world = Node.Scene;
        var own = Node.Get<Collider>();
        var shape = QueryShape.Capsule(Radius - skin, Height - 2 * skin);
        var transform = Node.World;
        var origin = transform.Translation;
        var center = origin;
        var up = Vector3.UnitY;
        float slope = MathF.Cos(float.DegreesToRadians(SlopeLimit));
        float gravity = Math.Max(0, -world.Settings.Gravity.Y);
        var axis = RemoteInput?.Axis ?? (PlayerInput ? world.Input.MovementFor(InputPlayer) : Intent);
        if (!float.IsFinite(axis.LengthSquared())) throw new InvalidDataException("Non-finite movement.");
        if (axis.LengthSquared() > 1) axis = Vector2.Normalize(axis);
        float speed = (RemoteInput?.Sprint ?? (PlayerInput && world.Input.Held("Sprint", InputPlayer))) ? Speed * 1.6f : Speed;
        var horizontal = new Vector3(axis.X, 0, -axis.Y) * (speed * dt);
        var floor = default(PhysX.Hit);
        bool grazing = false;
        Grounded = _vertical <= 0 && world.Physics.SweepBlocking(shape, center, -up * (skin * 4),
            Layers, own, out floor, out grazing) && floor.Normal.Y >= slope;
        if (Grounded) _vertical = JumpRequested || (RemoteInput?.Jump ?? (PlayerInput && world.Input.Pressed("Jump", InputPlayer))) ?
            MathF.Sqrt(2 * gravity * JumpHeight) : 0;
        JumpRequested = false;
        _vertical -= gravity * dt;

        var remaining = horizontal;
        for (int i = 0; i < 4 && remaining.LengthSquared() > 1e-10f; i++)
        {
            float length = remaining.Length();
            var direction = remaining / length;
            if (!Cast(center, direction * (length + skin), out var wall)) { center += remaining; break; }
            if (i == 0 && Grounded && StepHeight > 0 && _vertical <= 0 && wall.Normal.Y < slope &&
                !Cast(center, up * (StepHeight + skin), out _) &&
                !Cast(center + up * StepHeight, remaining + direction * skin, out _) &&
                Ground(center + up * StepHeight + remaining, StepHeight + skin * 2, out var step))
            {
                center += remaining + up * (StepHeight + skin - step.Distance);
                break;
            }
            float advance = Math.Clamp(wall.Distance - skin, 0, length);
            center += direction * advance;
            remaining -= direction * advance;
            var normal = wall.Normal;
            if (normal.Y > 0 && normal.Y < slope) normal = Vector3.Normalize(normal with { Y = 0 });
            remaining -= normal * Math.Min(0, Vector3.Dot(normal, remaining));
        }

        float dy = _vertical * dt;
        float probe = Math.Abs(dy) + skin + (Grounded && dy <= 0 ? Math.Max(skin, StepHeight) : 0);
        // An unmoved capsule above the same floor already has the nearest
        // downward hit, unless a near-tangent surface could also block a longer probe.
        bool reuse = Grounded && !grazing && center == origin && dy <= 0 && floor.Distance <= probe;
        var hit = floor;
        Grounded = false;
        if ((reuse || Cast(center, up * MathF.CopySign(probe, dy > 0 ? 1 : -1), out hit)) &&
            (hit.Distance <= Math.Abs(dy) + skin || hit.Normal.Y >= slope))
        {
            Grounded = dy <= 0 && hit.Normal.Y >= slope;
            float offset = skin / Math.Max(Math.Abs(hit.Normal.Y), 0.1f);
            center.Y += MathF.CopySign(Math.Max(0, hit.Distance - offset), dy > 0 ? 1 : -1);
            _vertical = 0;
        }
        else center.Y += dy;
        Velocity = (center - origin) / dt;
        if (FaceMovement && horizontal.LengthSquared() > 1e-10f && Matrix4x4.Decompose(transform, out var scale, out _, out _))
        {
            transform = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationY(MathF.Atan2(-horizontal.X, -horizontal.Z));
            transform.Translation = center;
            world.SetWorld(Node, transform);
        }
        else if (center != origin) world.SetWorldPosition(Node, center);

        bool Ground(Vector3 start, float distance, out PhysX.Hit ground) =>
            Cast(start, -up * distance, out ground) && ground.Normal.Y >= slope;

        bool Cast(Vector3 start, Vector3 displacement, out PhysX.Hit contact) =>
            world.Physics.SweepBlocking(shape, start, displacement, Layers, own, out contact, out _);
    }
}
