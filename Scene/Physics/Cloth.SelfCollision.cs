using System.Numerics;

namespace Toy3D.Scenes;

public sealed partial class Cloth
{
    private readonly record struct Cell(int X, int Y, int Z);
    private Cell[] _cells = [];
    private int[] _next = [], _heads = [];
    // Upper bound for a dense contact grid in cells. Zero keeps only sparse buckets.
    internal int DenseContactLimit { get; set; } = 1 << 18;
    internal int DenseContactCells { get; private set; }
    private float _spacing;
    public int SelfContacts { get; private set; }
    public int SelfCandidates { get; private set; }
    public float LayerSpacing => Math.Min(SelfDistance, 0.45f * _spacing);

    /// <summary>Place a free particle in world space and clear its Verlet velocity.</summary>
    public void SetParticlePosition(int index, Vector3 position)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_positions.Length);
        if (!float.IsFinite(position.LengthSquared())) throw new ArgumentOutOfRangeException(nameof(position));
        if (_pinned[index]) throw new InvalidOperationException("Move a pinned particle with the cloth transform.");
        _positions[index] = _previous[index] = position;
        _dirty = true;
    }

    private void ClearContacts()
    {
        SelfContacts = SelfCandidates = 0;
        _cells = [];
        _next = _heads = [];
        DenseContactCells = 0;
    }

    private void SeparateLayers()
    {
        if (_next.Length != _positions.Length)
        {
            _next = new int[_positions.Length];
            _cells = new Cell[_positions.Length];
            // Both layouts use the same bucket heads. Changing the extent while the
            // fabric moves cannot grow the workspace until the topology changes.
            _heads = new int[BitOperations.RoundUpToPowerOf2(3u * (uint)_positions.Length)];
        }
        float distance = LayerSpacing;
        var margin = new Vector3(distance);
        float inverse = 1 / (_surface?.CellSize ?? _spacing);
        var origin = _positions[0];

        // Rebuild only if the first projection moved particles. Each bucket is an intrusive
        // list of indices. A vertex occurs once even when a face spans several buckets.
        for (int pass = 0; pass < Math.Min(Iterations, 3); pass++)
        {
            var lower = _positions[0];
            var upper = lower;
            foreach (var p in _positions)
            {
                lower = Vector3.Min(lower, p);
                upper = Vector3.Max(upper, p);
            }
            var start = Bucket(lower);
            var stop = Bucket(upper);
            int width = stop.X - start.X + 1, height = stop.Y - start.Y + 1, depth = stop.Z - start.Z + 1;
            // Check volume before multiplying the third dimension. Teleports can span millions of cells.
            int limit = Math.Min(DenseContactLimit, _heads.Length);
            bool dense = (long)width * height <= limit / depth;
            DenseContactCells = dense ? width * height * depth : 0;
            Array.Clear(_heads, 0, dense ? DenseContactCells : _heads.Length);
            for (int i = 0; i < _positions.Length; i++)
            {
                var c = Bucket(_positions[i]);
                int id;
                if (dense) id = ((c.Z - start.Z) * height + c.Y - start.Y) * width + c.X - start.X;
                else
                {
                    _cells[i] = c;
                    id = c.GetHashCode() & (_heads.Length - 1);
                }
                _next[i] = _heads[id] - 1;
                _heads[id] = i + 1;
            }
            int contacts = SelfContacts;
            for (int k = 0; k < _indices.Length; k += 3)
            {
                int j = pass == 1 ? _indices.Length - 3 - k : k;
                int a = (int)_indices[j], b = (int)_indices[j + 1], c = (int)_indices[j + 2];
                var min = Vector3.Min(_positions[a], Vector3.Min(_positions[b], _positions[c])) - margin;
                var max = Vector3.Max(_positions[a], Vector3.Max(_positions[b], _positions[c])) + margin;
                var lo = Bucket(min);
                var hi = Bucket(max);
                // A stretched or teleported vertex must not turn a query into an unbounded grid walk.
                if (hi.X - lo.X > 8 || hi.Y - lo.Y > 8 || hi.Z - lo.Z > 8)
                {
                    for (int i = 0; i < _positions.Length; i++) Resolve(i, a, b, c, min, max, distance);
                    continue;
                }
                if (dense)
                {
                    int x0 = Math.Max(lo.X, start.X), x1 = Math.Min(hi.X, stop.X);
                    for (int z = Math.Max(lo.Z, start.Z); z <= Math.Min(hi.Z, stop.Z); z++)
                    for (int y = Math.Max(lo.Y, start.Y); y <= Math.Min(hi.Y, stop.Y); y++)
                    {
                        int row = ((z - start.Z) * height + y - start.Y) * width - start.X;
                        for (int x = x0; x <= x1; x++)
                        for (int i = _heads[row + x] - 1; i >= 0; i = _next[i])
                            Resolve(i, a, b, c, min, max, distance);
                    }
                }
                else
                {
                    for (int z = lo.Z; z <= hi.Z; z++)
                    for (int y = lo.Y; y <= hi.Y; y++)
                    for (int x = lo.X; x <= hi.X; x++)
                    {
                        var cell = new Cell(x, y, z);
                        int head = _heads[cell.GetHashCode() & (_heads.Length - 1)] - 1;
                        for (int i = head; i >= 0; i = _next[i])
                            if (_cells[i] == cell) Resolve(i, a, b, c, min, max, distance);
                    }
                }
            }
            if (SelfContacts == contacts) break;
        }

        Cell Bucket(Vector3 point)
        {
            var v = (point - origin) * inverse;
            return new(Index(v.X), Index(v.Y), Index(v.Z));
        }
        static int Index(float v) => (int)Math.Clamp(MathF.Floor(v), -1e8f, 1e8f);
    }

    private void Resolve(int index, int a, int b, int c, Vector3 min, Vector3 max, float spacing)
    {
        var p = _positions[index];
        if (Vector3.Clamp(p, min, max) != p || Adjacent(index, a) || Adjacent(index, b) || Adjacent(index, c)) return;
        SelfCandidates++;
        var x = _positions[a];
        var ab = _positions[b] - x;
        var ac = _positions[c] - x;
        var normal = Vector3.Cross(ab, ac);
        float area = normal.LengthSquared();
        if (area < 1e-24f) return;
        var ap = p - x;
        float u = Vector3.Dot(Vector3.Cross(ap, ac), normal) / area;
        float v = Vector3.Dot(Vector3.Cross(ab, ap), normal) / area;
        var bary = new Vector3(1 - u - v, u, v);
        bool inside = bary.X >= 0 && bary.Y >= 0 && bary.Z >= 0;
        if (!inside)
        {
            // The nearest point of an exterior projection is on one of the three segments.
            float t = Segment(ap, ab);
            float s = Segment(ap, ac);
            float r = Segment(ap - ab, ac - ab);
            float d1 = (ap - t * ab).LengthSquared();
            float d2 = (ap - s * ac).LengthSquared();
            float d3 = (ap - ab - r * (ac - ab)).LengthSquared();
            bary = d1 <= d2 && d1 <= d3 ? new(1 - t, t, 0) :
                d2 <= d3 ? new(1 - s, 0, s) : new(0, 1 - r, r);
        }
        var delta = ap - bary.Y * ab - bary.Z * ac;
        float squared = delta.LengthSquared();
        if (!(squared < spacing * spacing)) return;
        float gap = MathF.Sqrt(squared);
        Vector3 direction;
        if (inside || gap < 1e-7f)
        {
            // Preserve the side from the previous step when the vertex has just crossed the face.
            var prior = _previous[index] - _previous[a];
            var before = Vector3.Cross(_previous[b] - _previous[a], _previous[c] - _previous[a]);
            float side = Vector3.Dot(prior, before);
            if (side == 0) side = Vector3.Dot(delta, normal);
            direction = normal * MathF.CopySign(1 / MathF.Sqrt(area), side);
            gap = Vector3.Dot(delta, direction);
        }
        else direction = delta / gap;
        float weight = _pinned[index] ? 0 : 1;
        var free = new Vector3(_pinned[a] ? 0 : bary.X, _pinned[b] ? 0 : bary.Y, _pinned[c] ? 0 : bary.Z);
        float mass = weight + free.LengthSquared();
        if (mass < 1e-5f) return;
        var correction = direction * ((spacing - gap) / mass);
        _positions[index] += weight * correction;
        _positions[a] -= free.X * correction;
        _positions[b] -= free.Y * correction;
        _positions[c] -= free.Z * correction;
        SelfContacts++;

        static float Segment(Vector3 p, Vector3 d) => Math.Clamp(Vector3.Dot(p, d) / d.LengthSquared(), 0, 1);
    }

    private bool Adjacent(int i, int j) => _surface != null ? _surface.Adjacent(i, j) : TornEdges != 0
        ? i == j || _neighbors.AsSpan(i * NeighborStride, Direct).Contains(j)
        : Math.Abs(i / _width - j / _width) <= 1 && Math.Abs(i % _width - j % _width) <= 1;
}
