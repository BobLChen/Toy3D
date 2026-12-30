using System.Numerics;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

public sealed partial class Cloth
{
    /// <summary>Fractional extension before tearing. Zero disables automatic tears.</summary>
    [EngineProperty(Minimum = 0, Maximum = 10, Step = 0.01)] public float TearStrain { get; set; }
    [EngineProperty(Minimum = 1, Maximum = 32)] public int TearsPerStep { get; set; } = 4;
    public int TornEdges { get; private set; }

    private Matrix4x4 _restPose;
    private bool[] _cut = [];
    // At a crack tip the four surrounding quads can reference different copies of a neighbor.
    // Each contributes up to three direct neighbors and two two-cell bending constraints.
    private const int Direct = 4 * 3, NeighborStride = Direct + 4 * 2;
    private int[] _neighbors = [];
    private TearWork? _tearWork;

    private sealed class TearWork(int size)
    {
        public readonly int[] Parent = new int[size], Assigned = new int[size], Corners = new int[size], Source = new int[size];
        public readonly bool[] Used = new bool[size];

        public int Root(int i)
        {
            while (Parent[i] != i) i = Parent[i] = Parent[Parent[i]];
            return i;
        }

        public void Union(int a, int b) => Parent[Root(a)] = Root(b);
    }

    // Two interior seams per cell, numbered by the cell on the right (vertical) or below (horizontal).
    private int Seam(int x, int y, bool vertical) => 2 * (y * Columns + x) + (vertical ? 0 : 1);
    private bool Open(int seam) => _cut.Length != 0 && _cut[seam];

    private bool Separate(int seam)
    {
        if (_cut.Length == 0) _cut = new bool[Columns * Rows * 2];
        if (_cut[seam]) return false;
        _cut[seam] = true;
        TornEdges++;
        return true;
    }

    /// <summary>Open a straight segment along interior cell boundaries. Grid coordinates include both endpoints.</summary>
    public int Cut(int x0, int y0, int x1, int y1)
    {
        if (_surface != null) throw new InvalidOperationException("Use CutSurface for an imported mesh.");
        if (_positions.Length == 0 || Columns != _width - 1 || Rows != _height - 1 || _pins != Pins)
            throw new InvalidOperationException("Initialize or reset the cloth before cutting.");
        if ((uint)x0 > Columns || (uint)x1 > Columns || (uint)y0 > Rows || (uint)y1 > Rows)
            throw new ArgumentOutOfRangeException(nameof(x0), "Endpoints must lie on the cloth grid.");
        bool vertical = x0 == x1;
        if (vertical == (y0 == y1) || (vertical ? x0 == 0 || x0 == Columns : y0 == 0 || y0 == Rows))
            throw new ArgumentException("Select a nonempty horizontal or vertical interior seam.");
        int previous = TornEdges;
        if (vertical)
            for (int y = Math.Min(y0, y1); y < Math.Max(y0, y1); y++) Separate(Seam(x0, y, true));
        else
            for (int x = Math.Min(x0, x1); x < Math.Max(x0, x1); x++) Separate(Seam(x, y0, false));
        if (TornEdges != previous) { RebuildTornMesh(); Upload(); }
        return TornEdges - previous;
    }

    private static void Candidate(Span<(int Edge, float Load)> entries, ref int length, int edge, float load)
    {
        int at = length;
        while (at > 0 && entries[at - 1].Load < load) at--;
        if (at == entries.Length) return;
        length = Math.Min(length + 1, entries.Length);
        for (int i = length - 1; i > at; --i) entries[i] = entries[i - 1];
        entries[at] = (edge, load);
    }

    private void Tear()
    {
        float limit = 1 + TearStrain;
        float dx = Vector3.TransformNormal(Vector3.UnitX / Columns, _restPose).LengthSquared() * limit * limit;
        float dy = Vector3.TransformNormal(Vector3.UnitY / Rows, _restPose).LengthSquared() * limit * limit;
        if (dx < 1e-12f || dy < 1e-12f) return;
        Span<(int Edge, float Load)> broken = stackalloc (int, float)[TearsPerStep];
        int count = 0;
        for (int y = 0; y < Rows; y++)
        for (int x = 0; x < Columns; x++)
        {
            int i = 6 * (y * Columns + x);
            if (x > 0 && !Open(Seam(x, y, true)))
            {
                float ratio = Math.Max(Horizontal(i), Horizontal(i - 6)) / dx;
                if (ratio > 1) Candidate(broken, ref count, Seam(x, y, true), ratio);
            }
            if (y > 0 && !Open(Seam(x, y, false)))
            {
                float ratio = Math.Max(Vertical(i), Vertical(i - 6 * Columns)) / dy;
                if (ratio > 1) Candidate(broken, ref count, Seam(x, y, false), ratio);
            }
        }
        if (count == 0) return;
        for (int i = 0; i < count; i++) Separate(broken[i].Edge);
        RebuildTornMesh();

        float Squared(int a, int b) => Vector3.DistanceSquared(_positions[_indices[a]], _positions[_indices[b]]);
        float Horizontal(int i) => Math.Max(Squared(i, i + 2), Squared(i + 1, i + 5));
        float Vertical(int i) => Math.Max(Squared(i, i + 1), Squared(i + 2, i + 5));
    }

    // Each quad has four corners. A particle is shared only by corners still connected around
    // that grid point. A cut can split a group, but never merge two existing particles.
    private void RebuildTornMesh()
    {
        int size = Columns * Rows * 4;
        var work = _tearWork ??= new(size);
        var parent = work.Parent;
        for (int i = 0; i < size; i++) parent[i] = i;
        for (int y = 0; y < Rows; y++)
        for (int x = 0; x < Columns; x++)
        {
            int k = (y * Columns + x) * 4;
            if (x > 0 && !Open(Seam(x, y, true)))
            {
                work.Union(k, k - 3);
                work.Union(k + 2, k - 1);
            }
            if (y > 0 && !Open(Seam(x, y, false)))
            {
                work.Union(k, k - 4 * Columns + 2);
                work.Union(k + 1, k - 4 * Columns + 3);
            }
        }

        int old = _positions.Length, count = old;
        var assigned = work.Assigned;
        Array.Fill(assigned, -1);
        var used = work.Used;
        Array.Clear(used, 0, old);
        var source = work.Source;
        var corners = work.Corners;
        ReadOnlySpan<int> offsets = [0, 2, 1, 5];
        for (int i = 0; i < size; i++)
        {
            int root = work.Root(i);
            if (assigned[root] < 0)
            {
                int original = (int)_indices[i / 4 * 6 + offsets[i % 4]];
                if (used[original])
                {
                    source[count - old] = original;
                    assigned[root] = count++;
                }
                else
                {
                    assigned[root] = original;
                    used[original] = true;
                }
            }
            corners[i] = assigned[root];
        }
        Array.Resize(ref _positions, count);
        Array.Resize(ref _previous, count);
        Array.Resize(ref _vertices, count);
        Array.Resize(ref _pinned, count);
        for (int i = old; i < count; i++)
        {
            int origin = source[i - old];
            _positions[i] = _positions[origin];
            _previous[i] = _previous[origin];
            _vertices[i] = _vertices[origin];
            _pinned[i] = _pinned[origin];
        }

        if (_neighbors.Length < count * NeighborStride)
            _neighbors = new int[Math.Min(size, count + count / 2) * NeighborStride];
        Array.Fill(_neighbors, -1, 0, count * NeighborStride);
        if (count != old) _indices = new uint[Columns * Rows * 6];
        _links.Clear();
        for (int y = 0; y < Rows; y++)
        for (int x = 0; x < Columns; x++)
        {
            int k = (y * Columns + x) * 4;
            int a = corners[k], b = corners[k + 1], c = corners[k + 2], d = corners[k + 3];
            int i = k / 4 * 6;
            _indices[i] = (uint)a;
            _indices[i + 1] = _indices[i + 4] = (uint)c;
            _indices[i + 2] = _indices[i + 3] = (uint)b;
            _indices[i + 5] = (uint)d;
            Join(a, b); Join(c, d); Join(a, c); Join(b, d);
            Join(a, d); Join(b, c);
            if (x > 0 && !Open(Seam(x, y, true)))
            {
                Join(corners[k - 4], b, true);
                Join(corners[k - 2], d, true);
            }
            if (y > 0 && !Open(Seam(x, y, false)))
            {
                Join(corners[k - 4 * Columns], c, true);
                Join(corners[k - 4 * Columns + 1], d, true);
            }
        }
        if (_lambda.Length < _links.Count) Array.Resize(ref _lambda, _links.Count + _links.Count / 4);
        _dirty = true;

        void Join(int a, int b, bool bend = false)
        {
            if (!Neighbor(a, b, bend)) return;
            Neighbor(b, a, bend);
            if (_pinned[a] && _pinned[b]) return;
            var rest = Rest(_vertices[a].UV) - Rest(_vertices[b].UV);
            _links.Add(new(a, b, Vector3.TransformNormal(rest, _restPose).Length(), bend));
        }

        bool Neighbor(int a, int b, bool bend)
        {
            var row = _neighbors.AsSpan(a * NeighborStride, NeighborStride);
            row = bend ? row[Direct..] : row[..Direct];
            if (row.Contains(b)) return false;
            row[row.IndexOf(-1)] = b;
            return true;
        }
    }

    private void UpdateTriangleNormals()
    {
        for (int i = 0; i < _vertices.Length; i++) _vertices[i] = _vertices[i] with { Normal = default };
        for (int k = 0; k < _indices.Length; k += 3)
        {
            ref var a = ref _vertices[_indices[k]];
            ref var b = ref _vertices[_indices[k + 1]];
            ref var c = ref _vertices[_indices[k + 2]];
            var n = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
            a = a with { Normal = a.Normal + n };
            b = b with { Normal = b.Normal + n };
            c = c with { Normal = c.Normal + n };
        }
        for (int i = 0; i < _vertices.Length; i++)
        {
            var n = _vertices[i].Normal;
            _vertices[i] = _vertices[i] with { Normal = n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitZ };
        }
    }
}
