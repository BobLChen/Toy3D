using System.Numerics;

namespace Toy3D.Scenes;

public sealed partial class NavigationAgent
{
    private readonly List<NavigationCrossing> _crossings = [];
    private NavigationCrossing _flight;
    private int _remaining;
    public IReadOnlyList<NavigationCrossing> Crossings => _crossings;
    public bool Traversing { get; private set; }
    public int CompletedLinks { get; private set; }

    private void ResetCrossing()
    {
        Traversing = false;
        _flight = default;
        _remaining = 0;
        _crossings.Clear();
    }

    private void BeginCrossing(CharacterMotor motor, float dt)
    {
        if (!motor.Grounded) return;
        _flight = _crossings[0];
        if ((_flight.Link is { } marker && (!marker.IsAlive || !marker.Enabled || !marker.Node.ActiveInHierarchy)) ||
            _revision != Node.Scene.Navigation.Revision ||
            !_flight.CanTraverse(motor, dt, out _remaining))
        {
            ResetCrossing();
            _path.Clear();
            _repath = 0;
            State = AgentState.Blocked;
            return;
        }
        Traversing = true;
        motor.JumpRequested = _flight.Motion == LinkMotion.Jump;
        Steer(motor, dt);
    }

    private bool AdvanceCrossing(CharacterMotor motor, float dt)
    {
        bool jumping = _flight.Motion == LinkMotion.Jump;
        if ((jumping && !motor.Grounded && _remaining >= -4) || (!jumping && _remaining > 0))
        {
            Steer(motor, dt);
            return true;
        }
        var center = motor.Node.World.Translation;
        var error = center - _flight.End - Vector3.UnitY * (motor.Height / 2);
        if (motor.Grounded && error.Length() < Math.Max(0.1f, motor.StepHeight))
        {
            _grid = _flight.Destination;
            CompletedLinks++;
        }
        else _grid = null;
        _path.Clear();
        ResetCrossing();
        _repath = 0;
        return false;
    }

    private void Steer(CharacterMotor motor, float dt)
    {
        var delta = _flight.End - motor.Node.World.Translation;
        float distance = Math.Max(1, _remaining--) * motor.Speed * dt;
        var axis = new Vector2(delta.X, -delta.Z);
        motor.Intent = axis / Math.Max(0.0001f, Math.Max(distance, axis.Length()));
    }
}
