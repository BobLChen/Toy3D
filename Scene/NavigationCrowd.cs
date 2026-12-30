using System.Numerics;

namespace Toy3D.Scenes;

/// <summary>Local velocity sampling after path planning. Every agent sees the same snapshot before movement.</summary>
internal sealed class NavigationCrowd
{
    private readonly record struct Agent(CharacterMotor Motor, Vector2 Position, float Y, Vector2 Velocity, float Horizon);
    private readonly List<Agent> _agents = [];
    private static readonly Vector2[] Directions = Enumerable.Range(0, 17).Select(i =>
    {
        float angle = ((i + 1) / 2) * MathF.PI / 16 * (i % 2 == 0 ? 1 : -1);
        return new Vector2(MathF.Cos(angle), MathF.Sin(angle));
    }).ToArray();

    public void Resolve(List<ScriptComponent> scripts)
    {
        float fastest = 0, horizon = 0, radiusMax = 0;
        _agents.Clear();
        foreach (var script in scripts)
        {
            if (script is not NavigationAgent { IsAlive: true, Enabled: true } agent || !agent.Node.ActiveInHierarchy ||
                agent.Node.Get<CharacterMotor>() is not { Enabled: true, PlayerInput: false } motor) continue;
            if (!(agent.PredictionSeconds is >= 0.1f and <= 3)) throw new InvalidDataException("Invalid avoidance horizon.");
            var p = agent.Node.World.Translation;
            _agents.Add(new(motor, new(p.X, -p.Z), p.Y, motor.Intent * motor.Speed,
                agent.Avoidance && !agent.Traversing ? agent.PredictionSeconds : 0));
            fastest = Math.Max(fastest, motor.Speed);
            horizon = Math.Max(horizon, agent.PredictionSeconds);
            radiusMax = Math.Max(radiusMax, motor.Radius);
        }
        if (_agents.Count < 2) { _agents.Clear(); return; }
        float reach = fastest * horizon + radiusMax;
        _agents.Sort(static (a, b) => a.Position.X.CompareTo(b.Position.X));
        int start = 0, end = 0;
        for (int i = 0; i < _agents.Count; i++)
        {
            var a = _agents[i];
            if (a.Horizon == 0 || a.Velocity.LengthSquared() < 1e-8f) continue;
            while (start < i && a.Position.X - _agents[start].Position.X > 2 * reach + 0.1f) start++;
            while (end < _agents.Count && _agents[end].Position.X - a.Position.X <= 2 * reach + 0.1f) end++;
            var best = a.Velocity;
            float score = float.PositiveInfinity;
            for (int choice = 0; choice <= Directions.Length; choice++)
            {
                var turn = choice < Directions.Length ? Directions[choice] : Vector2.Zero;
                var v = a.Velocity * turn.X + new Vector2(-a.Velocity.Y, a.Velocity.X) * turn.Y;
                float cost = 1 - turn.X + (turn.Y > 0 ? 0.015f : 0);
                if (cost >= score) continue;
                for (int j = start; j < end; j++)
                {
                    if (i == j) continue;
                    var b = _agents[j];
                    if (Math.Abs(a.Y - b.Y) >= (a.Motor.Height + b.Motor.Height) * 0.5f) continue;
                    float radius = a.Motor.Radius + b.Motor.Radius + 0.08f;
                    var delta = b.Position - a.Position;
                    var relative = v - b.Velocity;
                    float closing = Vector2.Dot(relative, delta);
                    if (closing <= 0) continue;
                    float t = Math.Min(a.Horizon, closing / relative.LengthSquared());
                    float distance = (delta - t * relative).Length();
                    if (distance < radius) cost += (1 - distance / radius) * 6 + (1 - t / a.Horizon) * 0.5f;
                    if (cost >= score) break;
                }
                if (cost < score) { score = cost; best = v; }
                if (score == 0) break;
            }
            a.Motor.Intent = best / a.Motor.Speed;
        }
        _agents.Clear();
    }

    public void Clear() => _agents.Clear();
}
