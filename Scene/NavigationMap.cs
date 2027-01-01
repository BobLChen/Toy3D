using System.Numerics;

namespace Toy3D.Scenes;

/// <summary>Directed connections between independent grids or disconnected islands. Simulation thread only.</summary>
public sealed class NavigationMap
{
    private readonly record struct Edge(NavigationLink? Link, NavigationGrid From, NavigationGrid To,
        Vector3 Start, Vector3 End, LinkMotion Motion, float Price);
    private readonly record struct Projection(Vector3 Position, GameObject? Requested, NavigationGrid? Grid, Vector3 Floor);
    private readonly List<(NavigationGrid Grid, int Revision, bool Current)> _surfaces = [];
    private readonly List<Projection> _projections = [];
    private readonly Dictionary<NavigationGrid, int> _outgoing = [];
    private int[] _next = [];
    private readonly List<Edge> _edges = [];
    private readonly List<Vector3> _segment = [];
    private readonly List<int> _chain = [];
    private readonly PriorityQueue<(int Index, float Cost), float> _queue = new();
    private float _minimumPrice;
    private readonly Dictionary<(int, int), float> _lengths = [];
    private int[] _parents = [];
    private float[] _costs = [];
    private int _manualEdges;
    private bool _syncIncomplete;

    public int Revision { get; private set; }
    public int Connections => _edges.Count;
    public int Surfaces => _surfaces.Count;

    internal void Sync(List<ScriptComponent> active, double fixedDelta = 0)
    {
        int areas = 0, edges = 0, endpoints = 0;
        // After an interrupted refresh, reconstruct both indices before reusing any projection.
        bool changed = _syncIncomplete;
        _syncIncomplete = true;
        foreach (var component in active)
        {
            if (component is not NavigationGrid grid) continue;
            if (fixedDelta > 0) grid.Refresh(fixedDelta);
            var entry = (grid, grid.Revision, grid.Current);
            if (areas == _surfaces.Count) { _surfaces.Add(entry); changed = true; }
            else if (_surfaces[areas] != entry) { _surfaces[areas] = entry; changed = true; }
            areas++;
        }
        if (areas != _surfaces.Count)
        {
            _surfaces.RemoveRange(areas, _surfaces.Count - areas);
            changed = true;
        }
        if (changed) _projections.Clear();
        foreach (var component in active)
        {
            if (component is not NavigationLink link || link.Landing is not { IsAlive: true, ActiveInHierarchy: true } end) continue;
            link.Validate();
            var from = Project(link.Node.World.Translation, link.FromSurface, out var a);
            var to = Project(end.World.Translation, link.ToSurface, out var b);
            if (from == null || to == null || ((a - b) with { Y = 0 }).LengthSquared() < 1e-6f) continue;
            float price = Vector3.Distance(a, b) * link.Cost;
            Include(new(link, from, to, a, b, link.Motion, price));
            if (link.Bidirectional) Include(new(link, to, from, b, a, link.Motion, price));
        }
        if (endpoints < _projections.Count) _projections.RemoveRange(endpoints, _projections.Count - endpoints);
        if (!changed && edges == _manualEdges)
        {
            _syncIncomplete = false;
            return;
        }
        _manualEdges = edges;
        IndexEdges(edges);
        foreach (var (grid, _, current) in _surfaces)
        foreach (ref readonly var jump in grid.GeneratedJumps)
        {
            // A one-way authored link also suppresses the generated return trip in the same lane.
            if (!current || Authored(grid, jump)) continue;
            float price = Vector3.Distance(jump.Start, jump.End) * 1.25f;
            Include(new(null, grid, grid, jump.Start, jump.End, LinkMotion.Jump, price));
            if (jump.Bidirectional) Include(new(null, grid, grid, jump.End, jump.Start, LinkMotion.Jump, price));
        }
        if (edges != _edges.Count) _edges.RemoveRange(edges, _edges.Count - edges);
        if (edges != _manualEdges) IndexEdges(edges);
        _lengths.Clear();
        _minimumPrice = 1;
        foreach (var edge in _edges)
            if (edge.Link != null) _minimumPrice = Math.Min(_minimumPrice, edge.Link.Cost);
        Revision++;
        _syncIncomplete = false;

        NavigationGrid? Project(Vector3 position, GameObject? requested, out Vector3 floor)
        {
            int index = endpoints++;
            if (index < _projections.Count)
            {
                var cached = _projections[index];
                if (cached.Position == position && cached.Requested == requested)
                {
                    floor = cached.Floor;
                    return cached.Grid;
                }
            }
            var grid = Surface(position, requested, out floor);
            var entry = new Projection(position, requested, grid, floor);
            if (index == _projections.Count) _projections.Add(entry);
            else _projections[index] = entry;
            return grid;
        }

        bool Authored(NavigationGrid grid, in NavigationJump jump)
        {
            for (int i = _outgoing.GetValueOrDefault(grid, -1); i >= 0; i = _next[i])
            {
                var edge = _edges[i];
                if (edge.To == grid && grid.NearJump(edge.Start, edge.End, jump.Start, jump.End))
                    return true;
            }
            return false;
        }

        void Include(Edge edge)
        {
            if (edges == _edges.Count) { _edges.Add(edge); changed = true; }
            else if (_edges[edges] != edge) { _edges[edges] = edge; changed = true; }
            edges++;
        }
    }

    private void IndexEdges(int count)
    {
        _outgoing.Clear();
        if (_next.Length < count) _next = new int[count];
        // Prepend in reverse so searches and equal-cost ties retain authored order.
        for (int i = count - 1; i >= 0; i--)
        {
            var from = _edges[i].From;
            _next[i] = _outgoing.GetValueOrDefault(from, -1);
            _outgoing[from] = i;
        }
    }

    private NavigationGrid? Surface(Vector3 point, GameObject? requested, out Vector3 floor)
    {
        NavigationGrid? best = null;
        float distance = float.PositiveInfinity;
        floor = default;
        foreach (var (grid, _, _) in _surfaces)
        {
            if (requested != null && grid.Node != requested || !grid.TryFloor(point, out var p)) continue;
            float error = Math.Abs(point.Y - p.Y);
            if (error >= distance) continue;
            best = grid;
            distance = error;
            floor = p;
        }
        return best;
    }

    internal NavigationGrid? At(Vector3 point) =>
        _surfaces.Count == 1 ? _surfaces[0].Grid : Surface(point, null, out _);

    /// <summary>Without a motor, return the authored and generated topology. A motor additionally filters each link by physical reach.</summary>
    public bool FindPath(Vector3 start, Vector3 goal, List<Vector3> points, List<NavigationCrossing> crossings,
        CharacterMotor? motor = null, float fixedStep = 1f / 60)
    {
        points.Clear();
        crossings.Clear();
        if (_syncIncomplete || !float.IsFinite(start.LengthSquared() + goal.LengthSquared()) || At(start) is not { } source) return false;
        if (motor != null)
        {
            if (motor.Node.Scene != source.Node.Scene) throw new ArgumentException("Expected a motor in this scene.", nameof(motor));
            motor.Validate();
        }
        if (_edges.Count == 0) return (_surfaces.Count == 1 || source.TryFloor(goal, out _)) && source.FindPath(start, goal, points);
        int root = _edges.Count;
        if (_costs.Length <= root)
        {
            _costs = new float[root + 1];
            _parents = new int[root + 1];
        }
        Array.Fill(_costs, float.PositiveInfinity, 0, root + 1);
        _queue.Clear();
        _queue.Enqueue((root, 0), 0);
        _costs[root] = 0;
        float best = float.PositiveInfinity;
        int target = -1;
        while (_queue.TryDequeue(out var entry, out float estimate))
        {
            if (estimate >= best) break;
            var (at, cost) = entry;
            if (cost > _costs[at]) continue;
            // Test an arc only when it could still improve the solution. Its physics is independent of the incoming path.
            if (at != root && motor != null && !Crossing(_edges[at], 0).CanTraverse(motor, fixedStep, out _)) continue;
            var grid = at == root ? source : _edges[at].To;
            var origin = at == root ? start : _edges[at].End;
            if (grid.TryFloor(goal, out _) && grid.FindPath(origin, goal, _segment))
            {
                float total = cost + Distance(origin, goal);
                if (total < best) { target = at; best = total; }
            }
            for (int i = _outgoing.GetValueOrDefault(grid, -1); i >= 0; i = _next[i])
            {
                var edge = _edges[i];
                if (cost + edge.Price + Vector3.Distance(origin, edge.Start) >= Math.Min(_costs[i], best)) continue;
                if (at == root || !_lengths.TryGetValue((at, i), out float distance))
                {
                    distance = grid.FindPath(origin, edge.Start, _segment) ? Distance(origin, edge.Start) : float.PositiveInfinity;
                    if (at != root && _lengths.Count < 65536) _lengths[(at, i)] = distance;
                }
                float next = cost + distance + edge.Price;
                if (next >= Math.Min(_costs[i], best)) continue;
                _parents[i] = at;
                _costs[i] = next;
                // A cheap authored link can beat ordinary Euclidean distance.
                _queue.Enqueue((i, next), next + _minimumPrice * Vector3.Distance(edge.End, goal));
            }
        }
        if (target < 0) return false;
        _chain.Clear();
        for (int i = target; i != root; i = _parents[i]) _chain.Add(i);
        var current = start;
        for (int i = _chain.Count - 1; i >= 0; --i)
        {
            var edge = _edges[_chain[i]];
            if (!Append(source, current, edge.Start)) return false;
            // Recast rounds heights to its voxel unit. Keep the actual PhysX floor at the link boundary.
            if (points.Count > 0 && Vector3.DistanceSquared(points[^1], edge.Start) <= 1e-5f) points[^1] = edge.Start;
            else points.Add(edge.Start);
            crossings.Add(Crossing(edge, points.Count - 1));
            points.Add(edge.End);
            current = edge.End;
            source = edge.To;
        }
        return Append(source, current, goal);

        static NavigationCrossing Crossing(Edge e, int index) => new(e.Link, index, e.To, e.Start, e.End, e.Motion);

        float Distance(Vector3 a, Vector3 b)
        {
            float sum = 0;
            foreach (var p in _segment)
            {
                sum += Vector3.Distance(a, p);
                a = p;
            }
            return sum + Vector3.Distance(a, b);
        }

        void Add(Vector3 p)
        {
            if (points.Count == 0 || Vector3.DistanceSquared(points[^1], p) > 1e-8f) points.Add(p);
        }

        bool Append(NavigationGrid area, Vector3 a, Vector3 b)
        {
            if (!area.FindPath(a, b, _segment)) { points.Clear(); crossings.Clear(); return false; }
            foreach (var p in _segment) Add(p);
            return true;
        }
    }
}
