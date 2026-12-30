using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

public sealed partial class Cloth
{
    [EngineProperty] public bool WeldSeams { get; set; } = true;
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float PinBand { get; set; } = 0.01f;
    public bool Imported => _surface != null;
    public Vector3 RestCenter => _surface?.Center ?? default;
    private Surface? _surface;

    // A, B and C are offsets into the triangle list. D and E are the matching corners
    // across edge AB, F is the other triangle's third corner. Only shared edges can tear.
    private readonly record struct Edge(int A, int B, int C, int D = -1, int E = -1, int F = -1, float SpanSquared = 0);

    private sealed class Surface(Guid id, AssetLease<MeshData> source, bool weld, float band) : IDisposable
    {
        public readonly List<Edge> Edges = [];
        public readonly HashSet<(int, int)> Neighbors = [];
        public Vector3[] Rest = [];
        public float CellSize;
        private Vector3 _min, _max;
        public Vector3 Center => (_min + _max) * 0.5f;
        private int[] _particles = [];
        private Vertex[] _draw = [];
        private uint[] _triangles = [];
        public bool Matches(Cloth owner, MeshFilter filter) => filter.Shape == Primitive.Imported &&
            filter.Mesh == id && owner.PinBand == band && owner.WeldSeams == weld;
        public bool Adjacent(int a, int b) => a == b || Neighbors.Contains(a < b ? (a, b) : (b, a));
        public void Dispose() => source.Dispose();

        public Vector3 Point(int corner) => source.Value.Vertices[source.Value.Indices[corner]].Position;

        public void Prepare(Matrix4x4 pose)
        {
            var mesh = source.Value;
            int count = mesh.Indices.Length;
            if (count > 8192 * 3 || mesh.Vertices.Length > 32768)
                throw new InvalidDataException("Cloth supports at most 8192 triangles and 32768 source vertices.");
            Rest = new Vector3[count];
            var unique = new Dictionary<Vector3, int>();
            var points = new int[count];
            _min = _max = Point(0);
            for (int i = 0; i < count; i++)
            {
                var point = Point(i);
                _min = Vector3.Min(point, _min);
                _max = Vector3.Max(point, _max);
                if (weld)
                {
                    unique.TryAdd(point, unique.Count);
                    points[i] = unique[point];
                }
                else points[i] = (int)mesh.Indices[i];
            }
            var segments = new Dictionary<(int, int), int>();
            for (int k = 0; k < count; k += 3)
            {
                var ab = Vector3.TransformNormal(Point(k + 1) - Point(k), pose);
                var ac = Vector3.TransformNormal(Point(k + 2) - Point(k), pose);
                float area = Vector3.Cross(ab, ac).LengthSquared();
                if (!(area > 1e-20f && float.IsFinite(area))) throw new InvalidDataException("Degenerate cloth triangle.");
                Add(k, k + 1, k + 2);
                Add(k + 1, k + 2, k);
                Add(k + 2, k, k + 1);
            }

            void Add(int a, int b, int c)
            {
                int x = points[a], y = points[b];
                var pair = x < y ? (x, y) : (y, x);
                if (segments.TryAdd(pair, Edges.Count)) { Edges.Add(new(a, b, c)); return; }
                int at = segments[pair];
                var edge = Edges[at];
                if (edge.D >= 0 || points[edge.A] != y || points[edge.B] != x)
                    throw new InvalidDataException("Expected consistent winding and at most two faces per cloth edge.");
                var across = Vector3.TransformNormal(Point(edge.C) - Point(c), pose);
                if (!(across.LengthSquared() > 1e-12f)) throw new InvalidDataException("Overlapping cloth triangles.");
                Edges[at] = edge with { D = b, E = a, F = c, SpanSquared = across.LengthSquared() };
            }
        }

        public void Pin(ClothPins pins, bool[] pinned)
        {
            if (pins == ClothPins.Free) return;
            var size = _max - _min;
            int up = size.Y > 1e-6f ? 1 : 2;
            int right = size.X > 1e-6f ? 0 : 2;
            int leftCorner = 0, rightCorner = 0;
            float left = float.MaxValue, rightmost = float.MaxValue;
            for (int i = 0; i < pinned.Length; i++)
            {
                float v = (_max[up] - Rest[i][up]) / Math.Max(1e-8f, size[up]);
                float u = (Rest[i][right] - _min[right]) / Math.Max(1e-8f, size[right]);
                if (pins == ClothPins.Top) pinned[i] = v <= band;
                if (pins == ClothPins.Left) pinned[i] = u <= band;
                if (u * u + v * v < left) { left = u * u + v * v; leftCorner = i; }
                if ((1 - u) * (1 - u) + v * v < rightmost) { rightmost = (1 - u) * (1 - u) + v * v; rightCorner = i; }
            }
            if (pins == ClothPins.Corners) pinned[leftCorner] = pinned[rightCorner] = true;
        }

        // Welding is a simulation decision only. UV splits, index ranges and material slots survive.
        public void Map(uint[] indices)
        {
            var lookup = new Dictionary<(uint, uint), uint>();
            var mesh = source.Value;
            _triangles = new uint[indices.Length];
            for (int i = 0; i < indices.Length; i++)
            {
                var key = (mesh.Indices[i], indices[i]);
                lookup.TryAdd(key, (uint)lookup.Count);
                _triangles[i] = lookup[key];
            }
            _draw = new Vertex[lookup.Count];
            _particles = new int[lookup.Count];
            foreach (var ((vertex, particle), index) in lookup)
            {
                _draw[index] = mesh.Vertices[vertex];
                _particles[index] = (int)particle;
            }
        }

        public MeshData Render(Vertex[] vertices)
        {
            for (int i = 0; i < _draw.Length; i++) _draw[i] = vertices[_particles[i]] with { UV = _draw[i].UV };
            return new(_draw, _triangles, source.Value.Parts, source.Value.Images);
        }
    }

    private void LoadSurface(MeshFilter filter)
    {
        var assets = Node.Scene.Assets ?? throw new InvalidOperationException("Imported cloth requires project assets.");
        try
        {
            var lease = assets.AcquireMesh(filter.Mesh);
            _surface = new(filter.Mesh, lease, WeldSeams, PinBand);
            if (filter.Submesh < -1 || filter.Submesh >= lease.Value.Parts.Length)
                throw new InvalidDataException("Invalid cloth submesh.");
            _surface.Prepare(_restPose);
            _cut = new bool[_surface.Edges.Count];
            _indices = new uint[lease.Value.Indices.Length];
            _positions = _previous = [];
            _pinned = [];
            _vertices = [];
            RebuildSurface();
            ClearContacts();
            Upload();
        }
        catch { Stop(); throw; }
    }

    // The connected fan of face corners at a vertex defines one particle. Breaking an edge
    // splits only disconnected fans. Existing particles and their velocities stay intact.
    private void RebuildSurface()
    {
        var surface = _surface!;
        int size = _indices.Length;
        var work = _tearWork ??= new(size);
        for (int i = 0; i < size; i++) work.Parent[i] = i;
        for (int i = 0; i < surface.Edges.Count; i++)
        {
            var e = surface.Edges[i];
            if (e.D < 0 || Open(i)) continue;
            work.Union(e.A, e.D);
            work.Union(e.B, e.E);
        }
        Array.Fill(work.Assigned, -1);
        Array.Clear(work.Used);
        int old = _positions.Length, count = old;
        for (int i = 0; i < size; i++)
        {
            int root = work.Root(i);
            if (work.Assigned[root] < 0)
            {
                int from = (int)_indices[i];
                if (old == 0 || work.Used[from])
                {
                    work.Source[count] = from;
                    surface.Rest[count] = surface.Point(i);
                    work.Assigned[root] = count++;
                }
                else { work.Assigned[root] = from; work.Used[from] = true; }
            }
            _indices[i] = (uint)work.Assigned[root];
        }
        if (old == 0 && count > 4096) throw new InvalidDataException("Expected at most 4096 cloth particles before tearing.");
        Array.Resize(ref _positions, count);
        Array.Resize(ref _previous, count);
        Array.Resize(ref _pinned, count);
        Array.Resize(ref _vertices, count);
        for (int i = old; i < count; i++)
        {
            if (old == 0) _positions[i] = _previous[i] = Vector3.Transform(surface.Rest[i], _restPose);
            else
            {
                int from = work.Source[i];
                _positions[i] = _positions[from];
                _previous[i] = _previous[from];
                _pinned[i] = _pinned[from];
            }
        }
        if (old == 0) surface.Pin(Pins, _pinned);
        surface.Map(_indices);
        surface.Neighbors.Clear();
        _links.Clear();
        _spacing = float.MaxValue;
        float edgeSum = 0;
        for (int i = 0; i < surface.Edges.Count; i++)
        {
            var e = surface.Edges[i];
            Join(e.A, e.B);
            if (e.D < 0) continue;
            if (Open(i)) Join(e.D, e.E);
            else Join(e.C, e.F, true);
        }
        // A short hem edge limits the safe separation, but should not force most faces
        // into a linear scan of all particles. Use the mean structural edge for hashing.
        surface.CellSize = edgeSum / surface.Neighbors.Count;
        if (_lambda.Length < _links.Count) _lambda = new float[_links.Count];
        _dirty = true;

        void Join(int start, int end, bool bend = false)
        {
            int a = (int)_indices[start], b = (int)_indices[end];
            var length = Vector3.TransformNormal(surface.Rest[a] - surface.Rest[b], _restPose).Length();
            if (length is not (> 1e-6f and <= 1e6f)) throw new InvalidDataException("Invalid cloth edge length.");
            if (!bend)
            {
                if (!surface.Neighbors.Add(a < b ? (a, b) : (b, a))) return;
                _spacing = Math.Min(_spacing, length);
                edgeSum += length;
            }
            if (!_pinned[a] || !_pinned[b]) _links.Add(new(a, b, length, bend));
        }
    }

    /// <summary>Open existing seams between faces whose rest-space centers are on different sides of a local plane.</summary>
    public int CutSurface(Vector3 normal, float distance)
    {
        if (_surface == null) throw new InvalidOperationException("Initialize an imported cloth before cutting.");
        float n = normal.LengthSquared();
        if (!(n > 1e-12f && float.IsFinite(n)) || !float.IsFinite(distance))
            throw new ArgumentException("Choose a finite cutting plane with a nonzero normal.");
        normal = Vector3.Normalize(normal);
        int before = TornEdges;
        for (int i = 0; i < _surface.Edges.Count; i++)
        {
            var e = _surface.Edges[i];
            if (e.D < 0 || Open(i)) continue;
            var sum = _surface.Point(e.A) + _surface.Point(e.B);
            if (Side(sum + _surface.Point(e.C)) != Side(sum + _surface.Point(e.F))) Separate(i);
        }
        if (TornEdges != before) { RebuildSurface(); Upload(); }
        return TornEdges - before;
        bool Side(Vector3 sum) => Vector3.Dot(normal, sum / 3) >= distance;
    }

    private void TearSurface()
    {
        Span<(int Edge, float Load)> broken = stackalloc (int, float)[TearsPerStep];
        int count = 0;
        float limit = (1 + TearStrain) * (1 + TearStrain);
        var edges = _surface!.Edges;
        for (int i = 0; i < edges.Count; i++)
        {
            var edge = edges[i];
            if (edge.D < 0 || Open(i)) continue;
            float ratio = Vector3.DistanceSquared(_positions[_indices[edge.C]], _positions[_indices[edge.F]]) / edge.SpanSquared;
            if (ratio > limit) Candidate(broken, ref count, i, ratio);
        }
        if (count == 0) return;
        for (int i = 0; i < count; i++) Separate(broken[i].Edge);
        RebuildSurface();
    }
}
