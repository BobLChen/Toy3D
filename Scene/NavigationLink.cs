using System.Numerics;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

public enum LinkMotion { Jump, Walk }

/// <summary>The owner and landing marker lie on the two floors. Optional explicit surfaces disambiguate overlaps.</summary>
[EngineType("NavigationLink")]
public sealed class NavigationLink : ScriptComponent
{
    [EngineProperty] public GameObject? Landing { get; set; }
    [EngineProperty] public GameObject? FromSurface { get; set; }
    [EngineProperty] public GameObject? ToSurface { get; set; }
    [EngineProperty] public LinkMotion Motion { get; set; }
    [EngineProperty] public bool Bidirectional { get; set; } = true;
    [EngineProperty(Minimum = 0.01, Maximum = 100)] public float Cost { get; set; } = 1;

    internal void Validate()
    {
        if (!Enum.IsDefined(Motion) || !(Cost is >= 0.01f and <= 100) || Landing == Node)
            throw new InvalidDataException("Invalid navigation link.");
        if (Invalid(Landing) || Invalid(FromSurface) || Invalid(ToSurface))
            throw new InvalidDataException("Navigation link references a different scene.");
        bool Invalid(GameObject? marker) => marker != null && (!marker.IsAlive || marker.Scene != Node.Scene);
    }
}

public readonly record struct NavigationCrossing(NavigationLink? Link, int StartIndex, NavigationGrid Destination,
    Vector3 Start, Vector3 End, LinkMotion Motion)
{
    public bool Generated => Link == null;

    // Use the same semi-implicit gravity step as CharacterMotor. Test the route before committing to a jump.
    internal bool CanTraverse(CharacterMotor motor, float dt, out int steps)
    {
        steps = 0;
        if (!(dt > 0 && motor.Speed > 0 && float.IsFinite(dt))) return false;
        var flat = (End - Start) with { Y = 0 };
        float length = flat.Length();
        if (!(length > 0.001f && length < 10000)) return false;
        var scene = motor.Node.Scene;
        var own = motor.Node.Get<Collider>();
        float gravity = -scene.Settings.Gravity.Y;
        float launch = 0;
        if (Motion == LinkMotion.Jump)
        {
            if (gravity <= 0 || motor.JumpHeight <= 0) return false;
            launch = MathF.Sqrt(2 * gravity * motor.JumpHeight);
            float v = launch - gravity * dt * 0.5f;
            float discriminant = v * v - 2 * gravity * (End.Y - Start.Y);
            if (!(v > 0 && discriminant >= 0)) return false;
            steps = (int)MathF.Floor((v + MathF.Sqrt(discriminant)) / (gravity * dt));
            if (steps < 2 || steps > 1024 || length > steps * (dt * motor.Speed)) return false;
        }
        else
        {
            if (Math.Abs(End.Y - Start.Y) > motor.StepHeight) return false;
            steps = (int)MathF.Ceiling(length / (dt * motor.Speed));
            if (steps < 1 || steps > 1024) return false;
        }

        var shape = QueryShape.Capsule(motor.Radius - 0.01f, motor.Height - 0.02f);
        Vector3 center = Start + Vector3.UnitY * (motor.Height / 2);
        Vector3 step = flat / steps;
        float slope = MathF.Cos(float.DegreesToRadians(motor.SlopeLimit));
        for (int i = 1; i <= steps; i++)
        {
            if (Blocked(step, center)) return false;
            center += step;
            if (Motion == LinkMotion.Walk)
            {
                var down = scene.Physics.RaycastAll(center, -Vector3.UnitY,
                    motor.Height / 2 + motor.StepHeight + 0.02f, motor.Layers, false, own);
                if (down.IsEmpty || down[0].Normal.Y < slope) return false;
                center.Y = down[0].Point.Y + motor.Height / 2;
                continue;
            }
            launch -= gravity * dt;
            Vector3 rise = new(0, launch * dt, 0);
            if (Blocked(rise, center)) return false;
            center += rise;
        }
        var ground = scene.Physics.RaycastAll(center, -Vector3.UnitY,
            motor.Height / 2 + Math.Abs(launch) * dt + gravity * dt * dt + 0.05f, motor.Layers, false, own);
        return !ground.IsEmpty && ground[0].Normal.Y >= slope && Math.Abs(ground[0].Point.Y - End.Y) < 0.05f;

        bool Blocked(Vector3 movement, Vector3 origin)
        {
            if (movement.LengthSquared() < 1e-12f) return false;
            foreach (var hit in scene.Physics.Sweep(shape, origin, movement, motor.Layers, false, own))
                if (Vector3.Dot(hit.Normal, movement) < -1e-7f) return true;
            return false;
        }
    }
}
