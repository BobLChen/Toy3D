using System.Numerics;
using Toy3D.Core;
using Toy3D.Core.Reflection;
using Plan = Toy3D.Scenes.Behavior<Toy3D.Scenes.NavigationAgent>;

namespace Toy3D.Scenes;

public enum NavigationMode { Grid, Polygons }

/// <summary>Stacked walkable surfaces over XZ. Samples PhysX colliders and inflates obstacles by agent clearance.</summary>
[EngineType("NavigationGrid")]
public sealed partial class NavigationGrid : ScriptComponent
{
    [EngineProperty] public NavigationMode Mode { get; set; }
    [EngineProperty(Minimum = 2, Maximum = 256)] public int Columns { get; set; } = 40;
    [EngineProperty(Minimum = 2, Maximum = 256)] public int Rows { get; set; } = 40;
    [EngineProperty(Minimum = 1, Maximum = 8)] public int Levels { get; set; } = 1;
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
    public int PolygonCount => _mesh?.Count ?? 0;
    public ReadOnlySpan<NavigationEdge> Edges => _mesh == null ? [] : _mesh.Edges;
    private PolygonNavigation? _mesh;
    private Vector3 _first;
    private int _area;
    private bool _uniform;
    private float[] _heights = [];

    // Each search reuses pages in encounter order. The lookup is sparse: traversing
    // a different part of a large map does not retain another set of pages.
    private const int PageSize = 128;
    private readonly record struct Visit(float Cost, int ParentPlusOne);
    private sealed class SearchPage(int size)
    {
        public readonly Visit[] Cells = new Visit[size];
        public int Index;
    }

    private SearchPage?[] _lookup = [];
    private readonly List<SearchPage> _pages = [];
    private int _used;
    private readonly PriorityQueue<int, float> _open = new();
    private double _elapsed;

    public override void Start() => Bake();
    public override void Stop()
    {
        _mesh = null;
        _heights = [];
        ReleaseSearch();
        Walkable = 0;
        ClearBake();
    }

    private void ReleaseSearch()
    {
        _lookup = [];
        _pages.Clear();
        _pages.TrimExcess();
        _used = 0;
        _open.Clear();
        _open.TrimExcess();
    }

    private ref Visit Record(int index)
    {
        int block = index / PageSize;
        var page = _lookup[block];
        if (page == null)
        {
            if (_used == _pages.Count)
            {
                page = new SearchPage(Math.Min(PageSize, _heights.Length));
                _pages.Add(page);
            }
            else
            {
                page = _pages[_used];
                Array.Clear(page.Cells);
            }
            _used++;
            page.Index = block;
            _lookup[block] = page;
        }
        return ref page.Cells[index % PageSize];
    }

    public bool FindPath(Vector3 start, Vector3 goal, List<Vector3> result)
    {
        result.Clear();
        if (!Current || !float.IsFinite(start.LengthSquared() + goal.LengthSquared())) return false;
        int from = Cell(start), to = Cell(goal);
        if (to < 0) return false;
        if (Mode == NavigationMode.Polygons)
        {
            // A motor can round a waypoint one stride early and step into the conservative obstacle margin.
            float floor = from < 0 ? start.Y - Clearance * 0.5f : _heights[from];
            return _mesh != null && _mesh.Route(start with { Y = floor }, goal with { Y = _heights[to] }, result);
        }
        if (from < 0 || _jumps.Count > 0 && _islands[from] != _islands[to]) return false;
        if (from == to)
        {
            result.Add(Point(from));
            return true;
        }
        if (_uniform && from / _area == to / _area && _heights[from] == _heights[to])
        {
            if (TryFlatRoute(from, to, result)) return true;
            result.Clear();
        }
        if (_lookup.Length == 0) _lookup = new SearchPage?[(_heights.Length + PageSize - 1) / PageSize];
        for (int i = 0; i < _used; i++) _lookup[_pages[i].Index] = null;
        _used = 0;
        _open.Clear();
        _open.Enqueue(from, 0);
        Record(from) = new(0, from + 1);
        var target = Point(to);
        while (_open.TryDequeue(out int at, out float estimate))
        {
            if (at == to)
            {
                for (int i = to; i != from; i = Record(i).ParentPlusOne - 1) result.Add(Point(i));
                result.Add(Point(from));
                result.Reverse();
                return true;
            }
            var origin = Point(at);
            float previous = Record(at).Cost;
            if (estimate > previous + Estimate(origin, target)) continue;
            int cell = at % _area;
            int x = cell % Columns, z = cell / Columns;
            for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
            {
                if ((dx == 0 && dz == 0) || (uint)(x + dx) >= Columns || (uint)(z + dz) >= Rows) continue;
                for (int next = cell + dx + dz * Columns; next < _heights.Length; next += _area)
                {
                    if (!Pass(at, next)) continue;
                    if (dx != 0 && dz != 0 && (!Corner(at, next, cell + dx) || !Corner(at, next, cell + dz * Columns))) continue;
                    var point = new Vector3(_first.X + (x + dx) * CellSize, _heights[next], _first.Z + (z + dz) * CellSize);
                    float cost = previous + Vector3.Distance(origin, point);
                    ref var visit = ref Record(next);
                    if (cost >= (visit.ParentPlusOne == 0 ? float.PositiveInfinity : visit.Cost)) continue;
                    visit = new(cost, at + 1);
                    _open.Enqueue(next, cost + Estimate(point, target));
                }
            }
        }
        return false;
    }

    // Large world offsets can round neighboring coordinates to unequal intervals.
    // Only use the octile lower bound when the actual world-space steps agree.
    private bool UniformSteps(float first, int count)
    {
        float previous = first;
        for (int i = 1; i < count; i++)
        {
            float next = first + i * CellSize;
            if (next - previous != CellSize) return false;
            previous = next;
        }
        return true;
    }

    private float Estimate(Vector3 from, Vector3 to)
    {
        if (!_uniform) return Vector3.Distance(from, to);
        var d = Vector3.Abs(from - to);
        float horizontal = Math.Max(d.X, d.Z) + (float)(Math.Sqrt(2) - 1) * Math.Min(d.X, d.Z);
        return d.Y == 0 ? horizontal : MathF.Sqrt(horizontal * horizontal + d.Y * d.Y);
    }

    // A level run with the maximum possible diagonal count attains the lower bound.
    // A blocked corner, different deck or elevation change falls back to the full search.
    private bool TryFlatRoute(int from, int to, List<Vector3> result)
    {
        int dx = to % Columns - from % Columns, dz = to / Columns - from / Columns;
        int sx = Math.Sign(dx), sz = Math.Sign(dz) * Columns;
        int width = Math.Abs(dx), depth = Math.Abs(dz);
        int steps = Math.Max(width, depth);
        float y = _heights[from];
        int at = from;
        result.Add(Point(at));
        for (int i = 1; i <= steps; i++)
        {
            int next = from + (i * width + steps / 2) / steps * sx + (i * depth + steps / 2) / steps * sz;
            if (_heights[next] != y) return false;
            if (next - at == sx + sz && sx != 0 && sz != 0 &&
                (!Corner(at, next, at % _area + sx) || !Corner(at, next, at % _area + sz))) return false;
            result.Add(Point(next));
            at = next;
        }
        return true;
    }

    internal bool TryFloor(Vector3 position, out Vector3 floor)
    {
        floor = default;
        if (!Current || !float.IsFinite(position.LengthSquared())) return false;
        int at = Cell(position);
        if (at < 0 || position.Y < _heights[at] - MaxStep || position.Y > _heights[at] + Clearance + MaxStep) return false;
        floor = position with { Y = _heights[at] };
        return true;
    }

    private bool Corner(int from, int to, int cell)
    {
        for (int i = cell; i < _heights.Length; i += _area)
            if (Pass(from, i) && Pass(to, i)) return true;
        return false;
    }

    private bool Pass(int a, int b) => Math.Abs(_heights[a] - _heights[b]) <= MaxStep;
    private Vector3 Point(int i) => new(_first.X + i % Columns * CellSize, _heights[i], _first.Z + i % _area / Columns * CellSize);
    private int Cell(Vector3 position)
    {
        var v = (position - _first) / CellSize;
        int x = (int)MathF.Round(v.X), z = (int)MathF.Round(v.Z);
        if ((uint)x >= Columns || (uint)z >= Rows) return -1;
        int best = -1;
        float distance = float.PositiveInfinity;
        for (int i = x + z * Columns; i < _heights.Length; i += _area)
        {
            float gap = position.Y - _heights[i];
            if (Levels > 1 && (gap < -MaxStep || gap > Clearance + MaxStep)) continue;
            float error = Math.Abs(gap - Clearance / 2);
            if (error < distance) { distance = error; best = i; }
        }
        return best;
    }
}

public enum AgentState { Idle, Patrol, Chase, Search, Arrived, Blocked, Flee }

[EngineType("NavigationAgent")]
public sealed partial class NavigationAgent : ScriptComponent
{
    [EngineProperty] public GameObject? Target { get; set; }
    [EngineProperty] public Vector3 Destination { get; set; }
    [EngineProperty] public bool Avoidance { get; set; } = true;
    [EngineProperty(Minimum = 0.1, Maximum = 3)] public float PredictionSeconds { get; set; } = 0.7f;
    [EngineProperty] public bool Patrol { get; set; }
    [EngineProperty(Minimum = 0)] public float SightRange { get; set; } = 10;
    [EngineProperty(Minimum = 0, Maximum = 360)] public float SightDegrees { get; set; } = 360;
    [EngineProperty(Minimum = 0)] public float HearingRange { get; set; } = 12;
    [EngineProperty(Minimum = 0)] public float MemorySeconds { get; set; } = 2;
    [EngineProperty(Minimum = 0)] public float StopDistance { get; set; } = 0.6f;
    [EngineProperty(Minimum = 0.05)] public float RepathSeconds { get; set; } = 0.3f;
    public AgentState State { get; private set; }
    public bool CanSeeTarget { get; private set; }
    public Vector3 LastStimulus => _lastSeen;
    public Plan Planner
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            field?.Reset();
            field = value;
            _trace = [];
            _repath = 0;
        }
    } = DefaultPlan();
    public IReadOnlyList<Vector3> Path => _path;
    private readonly List<Vector3> _path = [];
    private Vector3 _home, _lastSeen, _goal, _request;
    private double _memory, _repath;
    private int _waypoint, _revision;
    private bool _returning, _found, _requested;
    private NavigationGrid? _grid;

    public override void Start()
    {
        ValidateTree();
        if (StepCount > 0) CompilePlan();
        Planner.Reset();
        CanSeeTarget = false;
        _home = Node.World.Translation;
        _returning = false;
        _repath = _memory = 0;
        _grid = null;
        ResetCrossing();
        CompletedLinks = 0;
    }

    public override void Stop()
    {
        if (Node.IsAlive && Node.Get<CharacterMotor>() is { } motor) motor.Intent = default;
        _path.Clear();
        ResetCrossing();
        Array.Clear(_trace);
        Planner.Reset();
        CanSeeTarget = false;
        State = AgentState.Idle;
    }

    public void Navigate(Vector3 position, AgentState mode = AgentState.Patrol)
    {
        if (!float.IsFinite(position.LengthSquared()) || mode is not (AgentState.Patrol or AgentState.Chase or AgentState.Search or AgentState.Flee))
            throw new ArgumentException("Invalid navigation request.");
        State = mode;
        _requested = true;
        _request = position;
    }

    public bool Hear(Vector3 position, float range)
    {
        if (!(range >= 0 && float.IsFinite(range + position.LengthSquared()))) throw new ArgumentOutOfRangeException(nameof(range));
        if (CanSeeTarget || !IsAlive || !Enabled || !Node.ActiveInHierarchy ||
            Vector3.Distance(Node.World.Translation, position) > Math.Min(HearingRange, range)) return false;
        _lastSeen = position;
        _memory = MemorySeconds;
        return true;
    }

    public override void FixedUpdate(in FrameTime time)
    {
        Array.Clear(_trace);
        if (Node.Get<CharacterMotor>() is not { Enabled: true, PlayerInput: false } motor) return;
        motor.Intent = default;
        float dt = (float)time.FixedDeltaSeconds;
        if (Traversing && AdvanceCrossing(motor, dt)) return;
        var map = Node.Scene.Navigation;
        if (_grid is not { IsAlive: true, Enabled: true } || !_grid.Node.ActiveInHierarchy || _revision != map.Revision)
        {
            _grid = map.At(Node.World.Translation);
            _repath = 0;
        }
        if (_grid == null) { State = AgentState.Blocked; _path.Clear(); ResetCrossing(); return; }
        if (!(SightDegrees is >= 0 and <= 360 && HearingRange >= 0 && float.IsFinite(HearingRange) &&
            RepathSeconds >= 0.05f && SightRange >= 0 && MemorySeconds >= 0 && StopDistance >= 0 &&
            float.IsFinite(RepathSeconds + SightRange + MemorySeconds + StopDistance + Destination.LengthSquared())))
            throw new InvalidDataException("Invalid navigation settings.");
        var position = Node.World.Translation;
        CanSeeTarget = false;
        _memory = Math.Max(0, _memory - time.FixedDeltaSeconds);
        if (Target is { IsAlive: true, ActiveInHierarchy: true })
        {
            var target = Target.World.Translation;
            var delta = target - position;
            float distance = delta.Length();
            var front = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, Node.World));
            bool facing = SightDegrees >= 360 || Vector3.Dot(front, delta) >= distance * MathF.Cos(float.DegreesToRadians(SightDegrees / 2));
            if (distance <= SightRange && facing)
            {
                CanSeeTarget = true;
                if (distance > 1e-5f)
                {
                    CanSeeTarget = !Node.Scene.Physics.Raycast(position, delta, distance, out var hit,
                        _grid.ObstacleLayers, false, Node.Get<Collider>()) || hit.Collider.Node == Target;
                }
                if (CanSeeTarget)
                {
                    _memory = MemorySeconds;
                    _lastSeen = target;
                }
            }
        }
        _requested = false;
        if (Planner.Tick(this, time.FixedDeltaSeconds) == BehaviorStatus.Failure || !_requested)
        {
            State = AgentState.Idle;
            _path.Clear();
            ResetCrossing();
            _repath = 0;
            return;
        }
        var goal = _request;
        if (Flat(goal - position).Length() <= StopDistance && Math.Abs(goal.Y - position.Y) <= motor.Height * 0.5f + _grid.MaxStep)
        {
            if (State == AgentState.Patrol && Patrol) _returning = !_returning;
            State = AgentState.Arrived;
            _repath = 0;
            return;
        }
        if ((_repath -= time.FixedDeltaSeconds) <= 0 || _revision != map.Revision ||
            Vector3.DistanceSquared(_goal, goal) > _grid.CellSize * _grid.CellSize)
        {
            _goal = goal;
            _revision = map.Revision;
            _repath = RepathSeconds;
            _found = map.FindPath(position, goal, _path, _crossings, motor, dt);
            _waypoint = _crossings.Count > 0 && _crossings[0].StartIndex == 0 ? 0 : 1;
        }
        if (!_found) { State = AgentState.Blocked; return; }
        float stride = motor.Speed * (float)time.FixedDeltaSeconds;
        int takeoff = _crossings.Count == 0 ? _path.Count : _crossings[0].StartIndex;
        while (_waypoint < takeoff && Flat(_path[_waypoint] - position).Length() < Math.Max(0.04f, stride))
            _waypoint++;
        if (_waypoint == takeoff && _crossings.Count > 0 && Flat(_crossings[0].Start - position).Length() < 0.01f)
        {
            BeginCrossing(motor, dt);
            return;
        }
        var heading = Flat((_waypoint < _path.Count ? _path[_waypoint] : goal) - position);
        motor.Intent = heading / Math.Max(Math.Max(stride, 0.0001f), heading.Length());
        static Vector2 Flat(Vector3 v) => new(v.X, -v.Z);
    }
}
