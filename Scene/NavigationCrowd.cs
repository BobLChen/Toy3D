using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Toy3D.Scenes;

/// <summary>Local velocity sampling after path planning. Every agent sees the same snapshot before movement.</summary>
internal sealed class NavigationCrowd
{
    private readonly record struct Agent(CharacterMotor Motor, Vector2 Position, float Y, Vector2 Velocity, float Horizon, float Speed, float Radius, float Height);
    private readonly record struct Neighbor(Vector2 Delta, Vector2 Velocity, float Radius);

    // Each actor occupies one horizontal cell in one size class. A fast
    // vehicle or a large capsule must not enlarge the grid for every walker.
    private sealed class Layer(double width)
    {
        public readonly double Width = width;
        public readonly Dictionary<(int X, int Z), int> Heads = [];
        public readonly List<int> Members = [];
        public float Speed, Radius;
        public Vector2 Velocity;
        public bool Mixed;

        public int Cell(double value) => int.CreateSaturating(Math.Floor(value / Width));

        public void Clear()
        {
            Heads.Clear();
            Members.Clear();
            Speed = Radius = 0;
            Mixed = false;
        }
    }

    private readonly Dictionary<int, Layer> _layers = [];
    private readonly List<int> _candidates = [];
    private readonly List<Neighbor> _neighbors = [];
    private int[] _next = [];
    private double _lead;
    private readonly List<Agent> _agents = [];
    private static readonly Vector2[] Directions = Enumerable.Range(0, 17).Select(i =>
    {
        float angle = ((i + 1) / 2) * MathF.PI / 16 * (i % 2 == 0 ? 1 : -1);
        return new Vector2(MathF.Cos(angle), MathF.Sin(angle));
    }).ToArray();

    public void Resolve(List<ScriptComponent> scripts)
    {
        float horizon = 0;
        _lead = double.PositiveInfinity;
        bool sameVelocity = true;
        _agents.Clear();
        foreach (var script in scripts)
        {
            if (script is not NavigationAgent { IsAlive: true, Enabled: true } agent || !agent.Node.ActiveInHierarchy ||
                agent.Node.Get<CharacterMotor>() is not { Enabled: true, PlayerInput: false } motor) continue;
            if (!(agent.PredictionSeconds is >= 0.1f and <= 3)) throw new InvalidDataException("Invalid avoidance horizon.");
            var p = agent.Node.World.Translation;
            var velocity = motor.Intent * motor.Speed;
            float speed = velocity.Length();
            if (!float.IsFinite(speed) || !float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z))
                throw new InvalidDataException("Non-finite agent position or velocity.");
            float prediction = agent.Avoidance && !agent.Traversing ? agent.PredictionSeconds : 0;
            if (sameVelocity && _agents.Count != 0 && velocity != _agents[0].Velocity) sameVelocity = false;
            _agents.Add(new(motor, new(p.X, -p.Z), p.Y, velocity, prediction, speed, motor.Radius, motor.Height));
            horizon = Math.Max(horizon, prediction);
            if (prediction > 0) _lead = Math.Min(_lead, prediction);
        }
        if (_agents.Count < 2 || horizon == 0 || sameVelocity) { _agents.Clear(); return; }
        _agents.Sort(static (a, b) => a.Position.X.CompareTo(b.Position.X));
        var agents = CollectionsMarshal.AsSpan(_agents);
        if (agents.Length > 32) Index(agents, horizon);
        for (int i = 0; i < agents.Length; i++)
        {
            ref readonly var a = ref agents[i];
            if (a.Horizon == 0 || a.Velocity.LengthSquared() < 1e-8f) continue;
            FindNeighbors(agents, i);
            var near = CollectionsMarshal.AsSpan(_neighbors);
            if (near.IsEmpty) continue;
            var best = a.Velocity;
            float score = float.PositiveInfinity;
            for (int choice = 0; choice <= Directions.Length; choice++)
            {
                var turn = choice < Directions.Length ? Directions[choice] : Vector2.Zero;
                var v = a.Velocity * turn.X + new Vector2(-a.Velocity.Y, a.Velocity.X) * turn.Y;
                float cost = 1 - turn.X + (turn.Y > 0 ? 0.015f : 0);
                if (cost >= score) continue;
                foreach (ref readonly var b in near)
                {
                    cost += Penalty(v - b.Velocity, b.Delta, b.Radius, a.Horizon);
                    if (cost >= score) break;
                }
                if (cost < score) { score = cost; best = v; }
                if (score == 0) break;
            }
            a.Motor.Intent = best / a.Motor.Speed;
        }
        _agents.Clear();
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Index(ReadOnlySpan<Agent> agents, float horizon)
    {
        if (_next.Length < agents.Length) _next = new int[Math.Max(agents.Length, _next.Length * 2)];
        foreach (var layer in _layers.Values) layer.Clear();
        for (int i = 0; i < agents.Length; i++)
        {
            ref readonly var a = ref agents[i];
            // Bucket actors by prediction radius, in factors of four.
            double extent = a.Radius + (double)a.Speed * horizon + .05;
            int level = (Math.ILogB(extent) & ~1) + 2;
            if (!_layers.TryGetValue(level, out var layer))
                _layers.Add(level, layer = new(Math.ScaleB(1, level)));
            // Index the predicted point at the shortest active horizon.
            var key = (layer.Cell(a.Position.X + a.Velocity.X * _lead),
                layer.Cell(a.Position.Y + a.Velocity.Y * _lead));
            ref int head = ref CollectionsMarshal.GetValueRefOrAddDefault(layer.Heads, key, out bool found);
            _next[i] = found ? head : -1;
            head = i;
            if (layer.Members.Count == 0) layer.Velocity = a.Velocity;
            else if (layer.Velocity != a.Velocity) layer.Mixed = true;
            layer.Members.Add(i);
            layer.Speed = Math.Max(layer.Speed, a.Speed);
            layer.Radius = Math.Max(layer.Radius, a.Radius);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void FindNeighbors(ReadOnlySpan<Agent> agents, int i)
    {
        ref readonly var a = ref agents[i];
        _candidates.Clear();
        _neighbors.Clear();
        if (agents.Length <= 32)
        {
            for (int j = 0; j < agents.Length; j++) Consider(agents, i, j);
        }
        else
        {
            foreach (var layer in _layers.Values)
            {
                if (layer.Members.Count == 0) continue;
                if (!layer.Mixed && layer.Velocity == a.Velocity) continue;
                Collect(agents, i, layer);
            }
            // Agents already on a clear course need no alternative turns.
            // Only sort and build a full neighborhood when steering is needed.
            if (_candidates.Count == 0 || !Obstructed(agents, a)) return;
            // Co-moving neighbors cannot obstruct the straight course but
            // may block a turn, so include them before scoring alternatives.
            foreach (var layer in _layers.Values)
                if (layer.Members.Count != 0 && !layer.Mixed && layer.Velocity == a.Velocity)
                    Collect(agents, i, layer);
            _candidates.Sort();
        }
        foreach (int j in _candidates)
        {
            ref readonly var b = ref agents[j];
            _neighbors.Add(new(b.Position - a.Position, b.Velocity, a.Radius + b.Radius + .08f));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Collect(ReadOnlySpan<Agent> agents, int i, Layer layer)
    {
        ref readonly var a = ref agents[i];
        // For a possible collision at t, distance to the indexed point is bounded
        // by a.Speed*t + b.Speed*abs(t-lead) plus both radii. This convex function
        // reaches its maximum at an endpoint, even for mixed prediction windows.
        double span = Math.Max(layer.Speed * _lead,
            (double)a.Speed * a.Horizon + layer.Speed * (a.Horizon - _lead));
        double d = a.Radius + (double)layer.Radius + .1 + span * 1.00001;
        long x0 = layer.Cell(a.Position.X - d), x1 = layer.Cell(a.Position.X + d);
        long z0 = layer.Cell(a.Position.Y - d), z1 = layer.Cell(a.Position.Y + d);
        // Bound work for fast queries against small cells. Use double
        // for the product so extreme coordinates cannot wrap around.
        if ((double)(x1 - x0 + 1) * (z1 - z0 + 1) >= layer.Members.Count)
        {
            foreach (int j in layer.Members) Consider(agents, i, j);
            return;
        }
        for (long z = z0; z <= z1; z++)
        for (long x = x0; x <= x1; x++)
        {
            if (!layer.Heads.TryGetValue(((int)x, (int)z), out int j)) continue;
            for (; j >= 0; j = _next[j]) Consider(agents, i, j);
        }
    }

    private bool Obstructed(ReadOnlySpan<Agent> agents, in Agent a)
    {
        foreach (int j in _candidates)
        {
            ref readonly var b = ref agents[j];
            if (Penalty(a.Velocity - b.Velocity, b.Position - a.Position, a.Radius + b.Radius + .08f, a.Horizon) > 0)
                return true;
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Penalty(Vector2 relative, Vector2 delta, float radius, float horizon)
    {
        float closing = Vector2.Dot(relative, delta);
        if (closing <= 0) return 0;
        float t = Math.Min(horizon, closing / relative.LengthSquared());
        float squared = (delta - t * relative).LengthSquared();
        if (squared > radius * radius) return 0;
        float distance = MathF.Sqrt(squared);
        return distance < radius ? (1 - distance / radius) * 6 + (1 - t / horizon) * .5f : 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Consider(ReadOnlySpan<Agent> agents, int i, int j)
    {
        if (i == j) return;
        ref readonly var a = ref agents[i];
        ref readonly var b = ref agents[j];
        float reach = (a.Speed + b.Speed) * a.Horizon + a.Radius + b.Radius + .1f;
        if (Vector2.DistanceSquared(a.Position, b.Position) > reach * reach ||
            Math.Abs(a.Y - b.Y) >= (a.Height + b.Height) * .5f) return;
        // A contact at t requires |delta + b.Velocity * t| <= radius + a.Speed * t.
        // Advance b to the horizon and bound both legs by the faster speed.
        // Subtract positions first so large world coordinates do not swallow motion.
        float travel = Math.Max(a.Speed, b.Speed) * a.Horizon;
        float bound = travel * 1.00001f + a.Radius + b.Radius + .1f;
        if ((b.Position - a.Position + b.Velocity * a.Horizon).LengthSquared() > bound * bound) return;
        _candidates.Add(j);
    }

    public void Clear()
    {
        _agents.Clear();
        _layers.Clear();
        _neighbors.Clear();
        _candidates.Clear();
        _next = [];
    }
}
