using System.Numerics;
using System.Runtime.CompilerServices;

namespace Toy3D.Core.Geometry;

public readonly record struct Bounds
{
    public Vector3 Min { get; }
    public Vector3 Max { get; }
    public Vector3 Center => Min * 0.5f + Max * 0.5f;
    public Vector3 Extents => Max * 0.5f - Min * 0.5f;

    public Bounds(Vector3 min, Vector3 max)
    {
        if (!Transform3.Finite(min) || !Transform3.Finite(max) || min.X > max.X || min.Y > max.Y || min.Z > max.Z)
            throw new ArgumentException("Invalid bounds.");
        Min = min;
        Max = max;
    }

    public Bounds Include(Vector3 point) => new(Vector3.Min(Min, point), Vector3.Max(Max, point));

    public Bounds Transform(Matrix4x4 world)
    {
        var center = Vector3.Transform(Center, world);
        var e = Extents;
        var r = Vector3.Abs(new Vector3(world.M11, world.M12, world.M13)) * e.X +
            Vector3.Abs(new Vector3(world.M21, world.M22, world.M23)) * e.Y + Vector3.Abs(new Vector3(world.M31, world.M32, world.M33)) * e.Z;
        return new(center - r, center + r);
    }
}

public readonly record struct Ray3
{
    public Vector3 Origin { get; }
    public Vector3 Direction { get; }

    public Ray3(Vector3 origin, Vector3 direction)
    {
        if (!Transform3.Finite(origin) || !float.IsFinite(direction.LengthSquared()) || direction.LengthSquared() < 1e-20f)
            throw new ArgumentException("Invalid ray.");
        Origin = origin;
        Direction = Vector3.Normalize(direction);
    }

    public bool Intersect(Bounds box, out float distance)
    {
        distance = 0;
        float end = float.PositiveInfinity;
        for (int i = 0; i < 3; i++)
        {
            float d = Direction[i];
            if (d == 0)
            {
                if (Origin[i] < box.Min[i] || Origin[i] > box.Max[i]) return false;
                continue;
            }
            float a = (box.Min[i] - Origin[i]) / d, b = (box.Max[i] - Origin[i]) / d;
            distance = MathF.Max(distance, MathF.Min(a, b));
            end = MathF.Min(end, MathF.Max(a, b));
            if (end < distance) return false;
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public bool Intersect(Vector3 a, Vector3 b, Vector3 c, out float distance)
    {
        // Two-sided Möller–Trumbore intersection.
        distance = 0;
        var ab = b - a;
        var ac = c - a;
        var p = Vector3.Cross(Direction, ac);
        float det = Vector3.Dot(ab, p);
        if (MathF.Abs(det) <= 1e-7f * ab.Length() * ac.Length()) return false;
        var s = Origin - a;
        float u = Vector3.Dot(s, p) / det;
        if (u is < 0 or > 1) return false;
        var q = Vector3.Cross(s, ab);
        float v = Vector3.Dot(Direction, q) / det;
        if (v < 0 || u + v > 1) return false;
        distance = Vector3.Dot(ac, q) / det;
        return distance >= 0 && float.IsFinite(distance);
    }
}
