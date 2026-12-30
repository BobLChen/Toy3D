using System.Numerics;

namespace Toy3D.Scenes;

public sealed partial class Multiplayer
{
    private const int History = 120;
    private readonly record struct Input(ulong Sequence, Vector2 Axis, bool Jump, bool Sprint);
    private readonly Queue<Input> _inputs = new(History);
    private ulong _command, _predicted;
    private float _vertical;
    private bool _reconcile;

    public ulong LastAcknowledged { get; private set; }
    public int PendingCommands => _inputs.Count;
    public long ReplayedCommands { get; private set; }

    private void Remember(Input command)
    {
        if (_inputs.Count == History) _inputs.Dequeue();
        _inputs.Enqueue(command);
    }

    private void Acknowledge(ulong sequence, float vertical)
    {
        LastAcknowledged = sequence;
        _vertical = vertical;
        while (_inputs.TryPeek(out var item) && item.Sequence <= sequence) _inputs.Dequeue();
        _reconcile = true;
    }

    private void Predict(CharacterMotor motor, NetworkTransform local, float dt)
    {
        // Restore the acknowledged state once, even when several snapshots arrived in the same tick.
        if (_reconcile)
        {
            local.Node.Transform.Local = local.Target;
            motor.VerticalSpeed = _vertical;
            _predicted = LastAcknowledged;
            _reconcile = false;
        }
        var previous = motor.RemoteInput;
        try
        {
            foreach (var command in _inputs)
            {
                if (command.Sequence <= _predicted) continue;
                motor.RemoteInput = (command.Axis, command.Jump, command.Sprint);
                motor.Move(dt);
                if (command.Sequence != _command) ReplayedCommands++;
                _predicted = command.Sequence;
            }
        }
        finally { motor.RemoteInput = previous; }
    }
}
