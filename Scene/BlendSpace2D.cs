using System.Numerics;

namespace Toy3D.Scenes;

public readonly record struct BlendTriangle(int A, int B, int C);
public readonly record struct BlendWeights(BlendTriangle Triangle, Vector3 Weights);

/// <summary>Build a Delaunay triangulation on edit. During playback, clamp outside samples to the closest edge.</summary>
public sealed class BlendSpace2D
{
    private readonly record struct Point(double X, double Y);
    private readonly Point[] _points;
    private readonly Vector2[] _input;
    private readonly BlendTriangle[] _triangles;
    private readonly Point _origin;
    private readonly double _extent;
    public ReadOnlySpan<BlendTriangle> Triangles => _triangles;

    public BlendSpace2D(ReadOnlySpan<Vector2> points)
    {
        if (points.Length is < 3 or > AnimationPlayer.MaxBlendClips)
            throw new InvalidDataException("A 2D blend space requires 3–32 points.");
        _input = points.ToArray();
        var min = points[0];
        var max = points[0];
        foreach (var p in points)
        {
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y)) throw new InvalidDataException("Invalid blend point.");
            min = Vector2.Min(min, p);
            max = Vector2.Max(max, p);
        }
        _origin = new(min.X, min.Y);
        _extent = Math.Max((double)max.X - min.X, (double)max.Y - min.Y);
        if (_extent == 0) throw new InvalidDataException("Blend points must be distinct.");
        int n = points.Length;
        _points = new Point[n + 3];
        for (int i = 0; i < n; i++)
        {
            _points[i] = Normalize(points[i]);
            for (int j = 0; j < i; j++)
                if (DistanceSquared(_points[i], _points[j]) < 1e-16)
                    throw new InvalidDataException("Blend points must be distinct.");
        }
        // Bowyer–Watson insertion. Keep the cavity boundary in deterministic input order.
        _points[n] = new(-65536, -32768);
        _points[n + 1] = new(65536, -32768);
        _points[n + 2] = new(0, 65536);
        var faces = new List<BlendTriangle> { new(n, n + 1, n + 2) };
        var edges = new List<(int A, int B)>();
        for (int i = 0; i < n; i++)
        {
            edges.Clear();
            for (int j = faces.Count - 1; j >= 0; j--)
            {
                var (a, b, c) = faces[j];
                if (!InCircle(_points[a], _points[b], _points[c], _points[i])) continue;
                faces.RemoveAt(j);
                Edge(a, b);
                Edge(b, c);
                Edge(c, a);
            }
            foreach (var (a, b) in edges)
                if (Cross(_points[a], _points[b], _points[i]) > 1e-14) faces.Add(new(a, b, i));
        }
        _triangles = faces.Where(t => t.A < n && t.B < n && t.C < n).ToArray();
        for (int i = 0; i < n; i++)
            if (!_triangles.Any(t => t.A == i || t.B == i || t.C == i))
                throw new InvalidDataException("Use non-collinear points with a stable two-dimensional extent.");

        void Edge(int a, int b)
        {
            if (!edges.Remove((b, a))) edges.Add((a, b));
        }
    }

    internal bool Matches(ReadOnlySpan<Vector2> points) => points.SequenceEqual(_input);
    private Point Normalize(Vector2 p) => new((p.X - _origin.X) / _extent, (p.Y - _origin.Y) / _extent);
    private static double DistanceSquared(Point a, Point b) => (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y);
    private static double Cross(Point a, Point b, Point c) =>
        (a.X - c.X) * (b.Y - c.Y) - (a.Y - c.Y) * (b.X - c.X);
    private static bool InCircle(Point a, Point b, Point c, Point p) =>
        DistanceSquared(a, p) * Cross(b, c, p) + DistanceSquared(b, p) * Cross(c, a, p) +
        DistanceSquared(c, p) * Cross(a, b, p) >= 0;

    public BlendWeights Sample(Vector2 input)
    {
        if (!float.IsFinite(input.X) || !float.IsFinite(input.Y)) throw new ArgumentOutOfRangeException(nameof(input));
        var p = Normalize(input);
        foreach (var face in _triangles)
        {
            var a = _points[face.A];
            var b = _points[face.B];
            var c = _points[face.C];
            double area = Cross(a, b, c);
            double x = Cross(b, c, p) / area, y = Cross(c, a, p) / area, z = 1 - x - y;
            if (x < -1e-10 || y < -1e-10 || z < -1e-10) continue;
            var weights = new Vector3((float)Math.Max(0, x), (float)Math.Max(0, y), (float)Math.Max(0, z));
            return new(face, weights / (weights.X + weights.Y + weights.Z));
        }

        double best = double.PositiveInfinity;
        BlendWeights result = default;
        foreach (var (a, b, c) in _triangles)
        {
            Edge(a, b);
            Edge(b, c);
            Edge(c, a);
        }
        return result;

        void Edge(int i, int j)
        {
            var a = _points[i];
            var b = _points[j];
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / DistanceSquared(a, b), 0, 1);
            double distance = DistanceSquared(p, new(a.X + dx * t, a.Y + dy * t));
            if (distance >= best) return;
            best = distance;
            result = new(new(i, j, j), new((float)(1 - t), (float)t, 0));
        }
    }
}
