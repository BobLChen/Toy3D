using System.Numerics;
using Toy3D.Core;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

/// <summary>Four raycast wheels on a dynamic chassis. X is lateral, Y is suspension travel, -Z is forward.</summary>
[EngineType("Vehicle")]
public sealed class Vehicle : ScriptComponent
{
    [EngineProperty] public bool PlayerInput { get; set; } = true;
    [EngineProperty(Minimum = 1, Maximum = InputActions.MaxPlayers)] public int InputPlayer { get; set; } = 1;
    [EngineProperty(Minimum = 0.1)] public float Track { get; set; } = 1.55f;
    [EngineProperty(Minimum = 0.1)] public float Wheelbase { get; set; } = 2.5f;
    [EngineProperty(Minimum = 0.01)] public float Radius { get; set; } = 0.33f;
    [EngineProperty(Minimum = 0.01)] public float RestLength { get; set; } = 0.48f;
    [EngineProperty(Minimum = 0)] public float Spring { get; set; } = 32000;
    [EngineProperty(Minimum = 0)] public float Damper { get; set; } = 4000;
    [EngineProperty(Minimum = 0)] public float Grip { get; set; } = 1.1f;
    [EngineProperty(Minimum = 0)] public float DriveForce { get; set; } = 7200;
    [EngineProperty(Minimum = 0)] public float BrakingForce { get; set; } = 12000;
    [EngineProperty(Minimum = 0, Maximum = 75)] public float MaxSteer { get; set; } = 32;
    [EngineProperty] public int GroundLayers { get; set; } = -1;
    public float Throttle { get; set; }
    public float Steering { get; set; }
    public float Brake { get; set; }
    public float Speed { get; private set; }
    public int GroundedWheels { get; private set; }
    public ReadOnlySpan<Matrix4x4> Wheels => _poses;
    private readonly Matrix4x4[] _poses = new Matrix4x4[4];
    private readonly float[] _angles = new float[4];

    public override void FixedUpdate(in FrameTime time)
    {
        if (Node.Get<RigidBody>() is not { Enabled: true, IsKinematic: false } body ||
            Node.Get<Collider>() is not { Enabled: true, IsTrigger: false } own)
            throw new InvalidOperationException("A vehicle needs a solid dynamic chassis.");
        if (PlayerInput)
        {
            Steering = Node.Scene.Input.Axis("Horizontal", InputPlayer);
            Throttle = Node.Scene.Input.Axis("Vertical", InputPlayer);
            Brake = Node.Scene.Input.Held("Jump", InputPlayer) ? 1 : 0;
        }
        if (!(Track >= 0.1f && Wheelbase >= 0.1f && Radius >= 0.01f && RestLength >= 0.01f && Spring >= 0 &&
            Damper >= 0 && Grip >= 0 && DriveForce >= 0 && BrakingForce >= 0 && MaxSteer is >= 0 and <= 75 &&
            float.IsFinite(Track + Wheelbase + Radius + RestLength + Spring + Damper + Grip + DriveForce +
                BrakingForce + MathF.Abs(Throttle) + MathF.Abs(Steering) + MathF.Abs(Brake))))
            throw new InvalidDataException("Invalid suspension, tyre or input.");
        float dt = (float)time.FixedDeltaSeconds;
        var world = Node.World;
        var up = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, world));
        var front = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, world));
        var right = Vector3.Normalize(Vector3.Cross(front, up));
        Speed = Vector3.Dot(body.LinearVelocity, front);
        GroundedWheels = 0;
        for (int i = 0; i < 4; i++)
        {
            float steer = i < 2 ? -float.DegreesToRadians(MaxSteer) * Math.Clamp(Steering, -1, 1) : 0;
            var direction = Vector3.Transform(front, Quaternion.CreateFromAxisAngle(up, steer));
            var origin = world.Translation + right * ((i % 2 - 0.5f) * Track) + front * ((0.5f - i / 2) * Wheelbase);
            float length = RestLength;
            var hits = Node.Scene.Physics.RaycastAll(origin, -up, RestLength + Radius, GroundLayers, false, own);
            if (!hits.IsEmpty && Vector3.Dot(hits[0].Normal, up) > 0.25f)
            {
                var hit = hits[0];
                length = Math.Clamp(hit.Distance - Radius, 0, RestLength);
                var other = hit.Collider.Node.Get<RigidBody>();
                var velocity = body.VelocityAt(hit.Point) - (other?.VelocityAt(hit.Point) ?? default);
                var lateral = Vector3.Normalize(Vector3.Cross(direction, hit.Normal));
                var tangent = Vector3.Cross(hit.Normal, lateral);
                float normalSpeed = Vector3.Dot(velocity, hit.Normal);
                float load = Math.Max(0, (RestLength - length) * Spring - normalSpeed * Damper);
                float v = Vector3.Dot(velocity, tangent);
                float brake = Math.Clamp(Brake, 0, 1) * BrakingForce / 4;
                float drive = (1 - Math.Clamp(Brake, 0, 1)) * Math.Clamp(Throttle, -1, 1) * DriveForce / 4;
                float stop = body.Mass * 0.25f / dt;
                var friction = tangent * (drive - Math.Clamp(v * stop, -brake, brake)) -
                    lateral * (Vector3.Dot(velocity, lateral) * stop * 0.7f);
                float traction = Grip * load;
                if (friction.LengthSquared() > traction * traction) friction = Vector3.Normalize(friction) * traction;
                var force = hit.Normal * load + friction;
                body.AddForceAt(force, hit.Point);
                if (other is { IsKinematic: false, Enabled: true }) other.AddForceAt(-force, hit.Point);
                _angles[i] = (_angles[i] - v * dt / Radius) % MathF.Tau;
                GroundedWheels++;
            }
            _poses[i] = Matrix4x4.CreateRotationX(_angles[i]) * Matrix4x4.CreateWorld(origin - up * length, direction, up);
        }
    }

    public override void Stop()
    {
        Array.Clear(_angles);
        Array.Clear(_poses);
        GroundedWheels = 0;
        Speed = 0;
    }
}

public enum WheelLocation { FrontLeft, FrontRight, RearLeft, RearRight }

[EngineType("VehicleWheel")]
public sealed class VehicleWheel : ScriptComponent
{
    [EngineProperty] public WheelLocation Wheel { get; set; }

    public override void Update(in FrameTime time)
    {
        for (var current = Node.Parent; current != null; current = current.Parent)
        {
            if (current.Get<Vehicle>() is not { Enabled: true } vehicle) continue;
            var pose = vehicle.Wheels[(int)Wheel];
            if (pose.M44 != 0 && Matrix4x4.Decompose(Node.World, out var scale, out _, out _))
                Node.Scene.SetWorld(Node, Matrix4x4.CreateScale(scale) * pose);
            return;
        }
    }
}
