using System.Numerics;

namespace Toy3D.Scenes;

/// <summary>Directed connections between independent grids or disconnected islands. Simulation thread only.</summary>
public sealed class NavigationMap
{
    private readonly record struct Edge(NavigationLink Link, NavigationGrid From, NavigationGrid To,
        Vector3 Start, Vector3 End, LinkMotion Motion, float Price);
    private readonly List<(NavigationGrid Grid, int Revision)> _surfaces = [];
    private readonly List<Edge> _edges = [];
    private readonly List<Vector3> _segment = [];
    private readonly List<int> _chain = [];
    private readonly PriorityQueue<int, float> _queue = new();
    private readonly Dictionary<(int, int), float> _lengths = [];
    private int[] _parents = [];
    private float[] _costs = [];

    public int Revision { get; private set; }
    public int Connections => _edges.Count;
    public int Surfaces => _surfaces.Count;

    internal void Sync(List<ScriptComponent> active, double fixedDelta = 0)
    {
        int areas = 0, edges = 0;
        bool changed = false;
        foreach (var component in active)
        {
            if (component is not NavigationGrid grid) continue;
            if (fixedDelta > 0) grid.Refresh(fixedDelta);
            var entry = (grid, grid.Revision);
            if (areas == _surfaces.Count) { _surfaces.Add(entry); changed = true; }
            else if (_surfaces[areas] != entry) { _surfaces[areas] = entry; changed = true; }
            areas++;
        }
        if (areas != _surfaces.Count)
        {
            _surfaces.RemoveRange(areas, _surfaces.Count - areas);
            changed = true;
        }
        foreach (var component in active)
        {
            if (component is not NavigationLink link || link.Landing is not { IsAlive: true, ActiveInHierarchy: true } end) continue;
            link.Validate();
            var from = Surface(link.Node.World.Translation, link.FromSurface, out var a);
            var to = Surface(end.World.Translation, link.ToSurface, out var b);
            if (from == null || to == null || ((a - b) with { Y = 0 }).LengthSquared() < 1e-6f) continue;
            float price = Vector3.Distance(a, b) * link.Cost;
            Include(new(link, from, to, a, b, link.Motion, price));
            if (link.Bidirectional) Include(new(link, to, from, b, a, link.Motion, price));
        }
        if (edges != _edges.Count)
        {
            _edges.RemoveRange(edges, _edges.Count - edges);
            changed = true;
        }
        if (!changed) return;
        _lengths.Clear();
        Revision++;

        void Include(Edge edge)
        {
            if (edges == _edges.Count) { _edges.Add(edge); changed = true; }
            else if (_edges[edges] != edge) { _edges[edges] = edge; changed = true; }
            edges++;
        }
    }

    private NavigationGrid? Surface(Vector3 point, GameObject? requested, out Vector3 floor)
    {
        NavigationGrid? best = null;
        float distance = float.PositiveInfinity;
        floor = default;
        foreach (var (grid, _) in _surfaces)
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

    /// <summary>Without a motor, return the authored topology. A motor additionally filters each link by physical reach.</summary>
    public bool FindPath(Vector3 start, Vector3 goal, List<Vector3> points, List<NavigationCrossing> crossings,
        CharacterMotor? motor = null, float fixedStep = 1f / 60)
    {
        points.Clear();
        crossings.Clear();
        if (!float.IsFinite(start.LengthSquared() + goal.LengthSquared()) || At(start) is not { } source) return false;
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
        _queue.Enqueue(root, 0);
        _costs[root] = 0;
        float best = float.PositiveInfinity;
        int target = -1;
        while (_queue.TryDequeue(out int at, out float cost))
        {
            if (cost >= best) break;
            if (cost > _costs[at]) continue;
            var grid = at == root ? source : _edges[at].To;
            var origin = at == root ? start : _edges[at].End;
            if (grid.TryFloor(goal, out _) && grid.FindPath(origin, goal, _segment))
            {
                float total = cost + Distance(origin, goal);
                if (total < best) { target = at; best = total; }
            }
            for (int i = 0; i < root; ++i)
            {
                var edge = _edges[i];
                if (edge.From != grid || cost + edge.Price >= Math.Min(_costs[i], best)) continue;
                if (at == root || !_lengths.TryGetValue((at, i), out float distance))
                {
                    distance = grid.FindPath(origin, edge.Start, _segment) ? Distance(origin, edge.Start) : float.PositiveInfinity;
                    if (at != root && _lengths.Count < 65536) _lengths[(at, i)] = distance;
                }
                float next = cost + distance + edge.Price;
                if (next >= Math.Min(_costs[i], best)) continue;
                if (motor != null && !Crossing(edge, 0).CanTraverse(motor, fixedStep, out _)) continue;
                _parents[i] = at;
                _costs[i] = next;
                _queue.Enqueue(i, next);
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
