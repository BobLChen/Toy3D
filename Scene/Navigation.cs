using System.Numerics;
using Toy3D.Core;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

/// <summary>Single walkable layer over XZ. Samples PhysX colliders and inflates obstacles by agent clearance.</summary>
[EngineType("NavigationGrid")]
public sealed class NavigationGrid : ScriptComponent
{
    [EngineProperty(Minimum = 2, Maximum = 256)] public int Columns { get; set; } = 40;
    [EngineProperty(Minimum = 2, Maximum = 256)] public int Rows { get; set; } = 40;
    [EngineProperty(Minimum = 0.1)] public float CellSize { get; set; } = 0.5f;
    [EngineProperty(Minimum = 0.05)] public float Radius { get; set; } = 0.35f;
    [EngineProperty(Minimum = 0.1)] public float Clearance { get; set; } = 1.8f;
    [EngineProperty(Minimum = 0)] public float MaxStep { get; set; } = 0.28f;
    [EngineProperty(Minimum = 0, Maximum = 85)] public float MaxSlope { get; set; } = 45;
    [EngineProperty] public int GroundLayers { get; set; } = 1;
    [EngineProperty] public int ObstacleLayers { get; set; } = 2;
    [EngineProperty(Minimum = 0)] public float RebuildSeconds { get; set; }
    public int Revision { get; private set; }
    public int Walkable { get; private set; }
    private Vector3 _first;
    private float[] _heights = [], _cost = [];
    private int[] _parent = [];
    private readonly PriorityQueue<int, float> _open = new();
    private double _elapsed;

    public override void Start() => Bake();
    public override void Stop()
    {
        _heights = _cost = [];
        _parent = [];
        _open.Clear();
        Walkable = 0;
    }

    public override void FixedUpdate(in FrameTime time)
    {
        if (RebuildSeconds > 0 && (_elapsed += time.FixedDeltaSeconds) >= RebuildSeconds) Bake();
    }

    public void Bake()
    {
        if (Columns is < 2 or > 256 || Rows is < 2 or > 256 || !(CellSize >= 0.1f && Radius >= 0.05f &&
            Clearance >= 2 * Radius && MaxStep >= 0 && MaxSlope is >= 0 and <= 85 && RebuildSeconds >= 0 &&
            float.IsFinite(CellSize + Clearance + MaxStep + RebuildSeconds))) throw new InvalidDataException("Invalid navigation grid.");
        int length = Rows * Columns;
        if (_heights.Length != length)
        {
            _heights = new float[length];
            _cost = new float[length];
            _parent = new int[length];
        }
        _elapsed = Walkable = 0;
        _first = Node.World.Translation - new Vector3(Columns - 1, 0, Rows - 1) * (CellSize / 2);
        var shape = QueryShape.Capsule(Radius, Clearance);
        var physics = Node.Scene.Physics;
        float slope = MathF.Cos(float.DegreesToRadians(MaxSlope));
        for (int i = 0; i < length; i++)
        {
            _heights[i] = float.NaN;
            var point = _first + new Vector3(i % Columns * CellSize, 100, i / Columns * CellSize);
            var hits = physics.RaycastAll(point, -Vector3.UnitY, 200, GroundLayers, false);
            if (hits.IsEmpty || hits[0].Normal.Y < slope) continue;
            var floor = hits[0].Point;
            if (!physics.Overlap(shape, floor + Vector3.UnitY * (Clearance / 2 + 0.01f), ObstacleLayers, false).IsEmpty)
                continue;
            _heights[i] = floor.Y;
            Walkable++;
        }
        Revision++;
    }

    public bool FindPath(Vector3 start, Vector3 goal, List<Vector3> result)
    {
        result.Clear();
        if (_heights.Length == 0 || Columns * (long)Rows != _heights.Length ||
            !float.IsFinite(start.LengthSquared() + goal.LengthSquared())) return false;
        int from = Cell(start), to = Cell(goal);
        if (from < 0 || to < 0) return false;
        Array.Fill(_cost, float.PositiveInfinity);
        _open.Clear();
        _open.Enqueue(from, 0);
        _cost[from] = 0;
        _parent[from] = -1;
        while (_open.TryDequeue(out int at, out _))
        {
            if (at == to)
            {
                for (int i = to; i >= 0; i = _parent[i]) result.Add(Point(i));
                result.Reverse();
                return true;
            }
            int x = at % Columns, z = at / Columns;
            for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
            {
                if ((dx == 0 && dz == 0) || (uint)(x + dx) >= Columns || (uint)(z + dz) >= Rows) continue;
                int next = at + dx + dz * Columns;
                if (!Pass(at, next)) continue;
                if (dx != 0 && dz != 0 && (!Pass(at, at + dx) || !Pass(at, at + dz * Columns))) continue;
                float cost = _cost[at] + Vector3.Distance(Point(at), Point(next));
                if (cost >= _cost[next]) continue;
                _cost[next] = cost;
                _parent[next] = at;
                _open.Enqueue(next, cost + Vector3.Distance(Point(next), Point(to)));
            }
        }
        return false;
    }

    private bool Pass(int a, int b) => Math.Abs(_heights[a] - _heights[b]) <= MaxStep;
    private Vector3 Point(int i) => new(_first.X + i % Columns * CellSize, _heights[i], _first.Z + i / Columns * CellSize);
    private int Cell(Vector3 position)
    {
        var v = (position - _first) / CellSize;
        int x = (int)MathF.Round(v.X), z = (int)MathF.Round(v.Z);
        int index = x + z * Columns;
        return (uint)x < Columns && (uint)z < Rows && float.IsFinite(_heights[index]) ? index : -1;
    }
}

public enum AgentState { Idle, Patrol, Chase, Search, Arrived, Blocked }

[EngineType("NavigationAgent")]
public sealed class NavigationAgent : ScriptComponent
{
    [EngineProperty] public GameObject? Target { get; set; }
    [EngineProperty] public Vector3 Destination { get; set; }
    [EngineProperty] public bool Patrol { get; set; }
    [EngineProperty(Minimum = 0)] public float SightRange { get; set; } = 10;
    [EngineProperty(Minimum = 0)] public float MemorySeconds { get; set; } = 2;
    [EngineProperty(Minimum = 0)] public float StopDistance { get; set; } = 0.6f;
    [EngineProperty(Minimum = 0.05)] public float RepathSeconds { get; set; } = 0.3f;
    public AgentState State { get; private set; }
    public IReadOnlyList<Vector3> Path => _path;
    private readonly List<Vector3> _path = [];
    private Vector3 _home, _lastSeen, _goal;
    private double _memory, _repath;
    private int _waypoint, _revision;
    private bool _returning, _found;
    private NavigationGrid? _grid;

    public override void Start()
    {
        _home = Node.World.Translation;
        _returning = false;
        _repath = _memory = 0;
        _grid = null;
    }

    public override void Stop()
    {
        if (Node.IsAlive && Node.Get<CharacterMotor>() is { } motor) motor.Intent = default;
        _path.Clear();
        State = AgentState.Idle;
    }

    public override void FixedUpdate(in FrameTime time)
    {
        if (Node.Get<CharacterMotor>() is not { Enabled: true, PlayerInput: false } motor) return;
        motor.Intent = default;
        if (_grid is not { IsAlive: true, Enabled: true } || !_grid.Node.ActiveInHierarchy)
        {
            _grid = Node.Scene.Nodes.Select(n => n.Get<NavigationGrid>()).FirstOrDefault(g => g is { Enabled: true } && g.Node.ActiveInHierarchy);
            _repath = 0;
        }
        if (_grid == null) { State = AgentState.Blocked; return; }
        if (!(RepathSeconds >= 0.05f && SightRange >= 0 && MemorySeconds >= 0 && StopDistance >= 0 &&
            float.IsFinite(RepathSeconds + SightRange + MemorySeconds + StopDistance + Destination.LengthSquared())))
            throw new InvalidDataException("Invalid navigation settings.");
        var position = Node.World.Translation;
        var goal = _returning && Patrol ? _home : Destination;
        State = AgentState.Patrol;
        if (Target is { IsAlive: true, ActiveInHierarchy: true })
        {
            var target = Target.World.Translation;
            var delta = target - position;
            float distance = delta.Length();
            if (distance <= SightRange && (distance < 1e-5f ||
                Node.Scene.Physics.RaycastAll(position, delta, distance, _grid.ObstacleLayers, false, Node.Get<Collider>()).IsEmpty))
            {
                _memory = MemorySeconds;
                goal = _lastSeen = target;
                State = AgentState.Chase;
            }
            else if ((_memory -= time.FixedDeltaSeconds) > 0)
            {
                goal = _lastSeen;
                State = AgentState.Search;
            }
        }
        if (Flat(goal - position).Length() <= StopDistance)
        {
            if (State == AgentState.Patrol && Patrol) _returning = !_returning;
            State = AgentState.Arrived;
            _repath = 0;
            return;
        }
        if ((_repath -= time.FixedDeltaSeconds) <= 0 || _revision != _grid.Revision ||
            Vector3.DistanceSquared(_goal, goal) > _grid.CellSize * _grid.CellSize)
        {
            _goal = goal;
            _revision = _grid.Revision;
            _repath = RepathSeconds;
            _found = _grid.FindPath(position, goal, _path);
            _waypoint = 1;
        }
        if (!_found) { State = AgentState.Blocked; return; }
        float stride = motor.Speed * (float)time.FixedDeltaSeconds;
        while (_waypoint < _path.Count && Flat(_path[_waypoint] - position).Length() < Math.Max(0.04f, stride))
            _waypoint++;
        var heading = Flat((_waypoint < _path.Count ? _path[_waypoint] : goal) - position);
        motor.Intent = heading / Math.Max(Math.Max(stride, 0.0001f), heading.Length());
        static Vector2 Flat(Vector3 v) => new(v.X, -v.Z);
    }
}
