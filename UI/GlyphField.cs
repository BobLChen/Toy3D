using System.Numerics;
using System.Runtime.InteropServices;
using static Toy3D.UI.FontAtlas;

namespace Toy3D.UI;

/// <summary>Corner-colored pseudo-distances in RGB, true signed Euclidean distance in alpha.</summary>
internal sealed class GlyphField
{
    private readonly record struct Edge(Vector2 A, Vector2 B, Vector2 Unit, float Length, int Channels);

    private readonly List<TrueType.Point> _points = [];
    private readonly List<Edge> _edges = [];

    internal byte[]? Build(TrueType font, int glyph, out Box plane)
    {
        try
        {
            font.Outline(glyph, _points);
            if (_points.Count == 0) { plane = default; return null; }
            return Rasterize(_points, _edges, (float)Em / font.Units, out plane);
        }
        finally
        {
            // Do not retain exceptional outlines for the lifetime of the atlas.
            _points.Clear();
            _edges.Clear();
            if (_points.Capacity > 512) _points.TrimExcess();
            if (_edges.Capacity > 1024) _edges.TrimExcess();
        }
    }

    private static byte[] Rasterize(List<TrueType.Point> points, List<Edge> edges, float scale, out Box plane)
    {
        Vector2 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        var axes = new Vector2(scale, -scale);
        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i].P * axes;
            if (!float.IsFinite(p.LengthSquared()) || Math.Max(Math.Abs(p.X), Math.Abs(p.Y)) > 512)
                throw new InvalidDataException("Glyph coordinates outside the supported em range.");
            min = Vector2.Min(min, p);
            max = Vector2.Max(max, p);
            points[i] = points[i] with { P = p };
        }
        var origin = new Vector2(MathF.Floor(min.X), MathF.Floor(min.Y)) - new Vector2(Spread + 1);
        int w = (int)MathF.Ceiling(max.X - origin.X) + Spread + 1;
        int h = (int)MathF.Ceiling(max.Y - origin.Y) + Spread + 1;
        if (w > 256 || h > 256) throw new InvalidDataException("Oversized glyph.");
        plane = new(origin.X, origin.Y, w, h);
        var span = CollectionsMarshal.AsSpan(points);
        for (int start = 0, i = 0; i < span.Length; i++)
        {
            if (!span[i].End) continue;
            Contour(span[start..(i + 1)], edges);
            start = i + 1;
        }
        if ((long)w * h * edges.Count > 32_000_000) throw new InvalidDataException("Excessive glyph complexity.");
        var segments = CollectionsMarshal.AsSpan(edges);
        byte[] field = new byte[w * h * 4];
        if (segments.Length == 0) return field;
        for (int y = 0; y < h; y++)
        {
            var row = field.AsSpan(4 * y * w, 4 * w);
            if (Vector.IsHardwareAccelerated)
            {
                for (int x = 0; x < w; x += Vector<float>.Count)
                    SampleGroup(segments, origin + new Vector2(x + 0.5f, y + 0.5f), row[(4 * x)..]);
            }
            else
            {
                for (int x = 0; x < w; x++)
                    Sample(segments, origin + new Vector2(x + 0.5f, y + 0.5f), row.Slice(4 * x, 4));
            }
        }
        return field;
    }

    private static void Contour(ReadOnlySpan<TrueType.Point> points, List<Edge> edges)
    {
        int first = edges.Count;
        var a = points[0];
        var b = points[^1];
        var start = a.OnCurve ? a.P : b.OnCurve ? b.P : (a.P + b.P) / 2;
        Vector2 from = start;
        int stop = points.Length - (!a.OnCurve && b.OnCurve ? 1 : 0);
        for (int i = a.OnCurve ? 1 : 0; i < stop; i++)
        {
            var cur = points[i];
            if (cur.OnCurve)
            {
                Line(edges, from, cur.P);
                from = cur.P;
                continue;
            }
            // Consecutive off-curve controls imply an on-curve midpoint.
            var next = i + 1 < stop ? points[i + 1] : new TrueType.Point(start, true, false);
            Vector2 end = next.OnCurve ? next.P : (cur.P + next.P) / 2;
            Curve(edges, from, cur.P, end);
            from = end;
            if (next.OnCurve) i++;
        }
        Line(edges, from, start);
        if (edges.Count - first < 2) return;
        int corner = -1, count = 0;
        for (int i = first; i < edges.Count; i++)
        {
            if (!Sharp(i)) continue;
            if (corner < 0) corner = i;
            count++;
        }
        if (count < 2) return;
        int group = 0;
        for (int n = 0; n < edges.Count - first; n++)
        {
            int i = first + (corner - first + n) % (edges.Count - first);
            if (n != 0 && Sharp(i)) group++;
            // Each edge belongs to two channels. Distinct neighbors also across the closing seam.
            int color = group == count - 1 && count % 2 != 0 ? 6 : group % 2 == 0 ? 3 : 5;
            edges[i] = edges[i] with { Channels = color };
        }

        bool Sharp(int i) => Vector2.Dot(edges[i].Unit, edges[i == first ? edges.Count - 1 : i - 1].Unit) < 0.90f;
    }

    private static void Curve(List<Edge> edges, Vector2 a, Vector2 control, Vector2 b)
    {
        // Subdivide until the maximum midpoint deviation is below 1/16 of an atlas texel.
        if ((a - 2 * control + b).LengthSquared() <= 0.0625f) { Line(edges, a, b); return; }
        var ac = (a + control) / 2;
        var cb = (control + b) / 2;
        var middle = (ac + cb) / 2;
        Curve(edges, a, ac, middle);
        Curve(edges, middle, cb, b);
    }

    private static void Line(List<Edge> edges, Vector2 a, Vector2 b)
    {
        float length = Vector2.Distance(a, b);
        if (length < 0.0001f) return;
        if (edges.Count >= 16384) throw new InvalidDataException("Glyph subdivision limit exceeded.");
        edges.Add(new(a, b, (b - a) / length, length, 7));
    }

    private struct Nearest()
    {
        public float Squared = float.PositiveInfinity;
        public float Signed;

        public void Include(float distance, float side)
        {
            if (distance > Squared + 0.0001f ||
                (Math.Abs(distance - Squared) <= 0.0001f && Math.Abs(side) <= Math.Abs(Signed))) return;
            Squared = distance;
            Signed = side;
        }
    }

    private static void Sample(ReadOnlySpan<Edge> edges, Vector2 p, Span<byte> pixel)
    {
        var r = new Nearest();
        var g = new Nearest();
        var b = new Nearest();
        int winding = 0;
        foreach (ref readonly var edge in edges)
        {
            var d = p - edge.A;
            float side = edge.Unit.X * d.Y - edge.Unit.Y * d.X;
            if (p.Y >= edge.A.Y && p.Y < edge.B.Y && side > 0) winding++;
            if (p.Y >= edge.B.Y && p.Y < edge.A.Y && side < 0) winding--;
            float along = Vector2.Dot(d, edge.Unit);
            float outside = along - Math.Clamp(along, 0, edge.Length);
            float distance = outside * outside + side * side;
            if ((edge.Channels & 1) != 0) r.Include(distance, side);
            if ((edge.Channels & 2) != 0) g.Include(distance, side);
            if ((edge.Channels & 4) != 0) b.Include(distance, side);
        }
        Write(pixel, r.Signed, g.Signed, b.Signed, Math.Min(r.Squared, Math.Min(g.Squared, b.Squared)), winding);
    }

    private struct NearestGroup()
    {
        public Vector<float> Squared = new(float.PositiveInfinity);
        public Vector<float> Signed;

        public void Include(Vector<float> distance, Vector<float> side)
        {
            var epsilon = new Vector<float>(0.0001f);
            var keep = Vector.GreaterThan(distance, Squared + epsilon) |
                (Vector.LessThanOrEqual(Vector.Abs(distance - Squared), epsilon) &
                 Vector.LessThanOrEqual(Vector.Abs(side), Vector.Abs(Signed)));
            Squared = Vector.ConditionalSelect(keep, Squared, distance);
            Signed = Vector.ConditionalSelect(keep, Signed, side);
        }
    }

    // Sample adjacent texels together. Each lane visits contours in the scalar
    // order, including the signed-distance tie break at a shared corner.
    private static void SampleGroup(ReadOnlySpan<Edge> edges, Vector2 p, Span<byte> pixels)
    {
        var r = new NearestGroup();
        var g = new NearestGroup();
        var b = new NearestGroup();
        var winding = Vector<int>.Zero;
        var x = new Vector<float>(p.X) + Vector<float>.Indices;
        foreach (ref readonly var edge in edges)
        {
            var dx = x - new Vector<float>(edge.A.X);
            float dy = p.Y - edge.A.Y;
            var side = new Vector<float>(edge.Unit.X * dy) - dx * edge.Unit.Y;
            // True comparison lanes contain -1.
            if (p.Y >= edge.A.Y && p.Y < edge.B.Y) winding -= Vector.GreaterThan(side, Vector<float>.Zero);
            if (p.Y >= edge.B.Y && p.Y < edge.A.Y) winding += Vector.LessThan(side, Vector<float>.Zero);
            var along = dx * edge.Unit.X + new Vector<float>(dy * edge.Unit.Y);
            var outside = along - Vector.Clamp(along, Vector<float>.Zero, new Vector<float>(edge.Length));
            var distance = outside * outside + side * side;
            if ((edge.Channels & 1) != 0) r.Include(distance, side);
            if ((edge.Channels & 2) != 0) g.Include(distance, side);
            if ((edge.Channels & 4) != 0) b.Include(distance, side);
        }
        var squared = Vector.Min(r.Squared, Vector.Min(g.Squared, b.Squared));
        int count = Math.Min(pixels.Length / 4, Vector<float>.Count);
        for (int i = 0; i < count; i++)
            Write(pixels.Slice(i * 4, 4), r.Signed[i], g.Signed[i], b.Signed[i], squared[i], winding[i]);
    }

    private static void Write(Span<byte> pixel, float r, float g, float b, float squared, int winding)
    {
        float sdf = MathF.Sqrt(squared) * (winding == 0 ? -1 : 1);
        float median = Math.Max(Math.Min(r, g), Math.Min(Math.Max(r, g), b));
        // Overlaps, degenerate corners and distant extensions must agree with the winding test.
        if (median * sdf < 0 || Math.Abs(median - sdf) > 1 || Math.Abs(sdf) >= Spread)
            r = g = b = sdf;
        pixel[0] = Encode(r);
        pixel[1] = Encode(g);
        pixel[2] = Encode(b);
        pixel[3] = Encode(sdf);

        static byte Encode(float distance) =>
            (byte)Math.Clamp((int)MathF.Round(127.5f + distance * (127.5f / Spread)), 0, 255);
    }
}
