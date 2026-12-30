using System.Numerics;

namespace Toy3D.Rendering;

/// <summary>Procedural geometry for the lighthouse, gallery, keeper's cottage and timber fence.</summary>
internal static class BeaconMesh
{
    internal readonly record struct Point(Vector4 Position, Vector4 Normal, Vector4 Color);

    public static Point[] Generate()
    {
        List<Point> mesh = [];
        Vector3 ivory = new(0.88f, 0.8f, 0.65f), brick = new(0.66f, 0.055f, 0.024f);
        Vector3 iron = new(0.04f, 0.055f, 0.062f), glass = new(0.018f, 0.059f, 0.074f);
        Vector3 wood = new(0.22f, 0.122f, 0.06f);
        Vector3 origin = default;
        Round(-2, 0.65f, 2.45f, 2.27f, iron);
        Round(0.65f, 11.8f, 2.12f, 1.36f, ivory);
        Round(3.8f, 6.3f, 1.935f, 1.765f, brick);
        Round(9.3f, 11.8f, 1.56f, 1.39f, brick);
        Round(11.8f, 12.05f, 1.51f, 2.15f, iron);
        Round(12.05f, 12.27f, 2.15f, 2.15f, iron, cap: true);
        Round(12.27f, 12.82f, 1.12f, 1.12f, brick);
        Round(12.82f, 14.3f, 1.07f, 1.07f, new(6, 3.6f, 1.2f), 16);
        Round(14.3f, 14.55f, 1.35f, 1.35f, iron, cap: true);
        Round(14.55f, 15.52f, 1.35f, 0.09f, brick);
        Round(15.5f, 16.32f, 0.07f, 0.04f, iron, 8);
        Round(13.07f, 13.15f, 2.1f, 2.1f, iron);
        Round(12.72f, 12.76f, 2.09f, 2.09f, iron);
        for (int i = 0; i < 16; i++)
        {
            var axis = Radial(i, 16);
            Box(axis * 2.065f + Vector3.UnitY * 12.67f, new(0.06f, 0.83f, 0.06f), iron);
            Box(axis * 1.064f + Vector3.UnitY * 13.53f, new(0.082f, 1.61f, 0.082f), iron);
        }
        for (int i = 0; i < 4; i++)
        {
            float y = 1.4f + 2.65f * i, z = 2.11f - y * 0.068f;
            Box(new(0, y, z), new(0.69f, 1.18f, 0.26f), iron);
            Box(new(0, y, z + 0.14f), new(0.43f, 0.92f, 0.05f), glass);
            Box(new(0, y - 0.6f, z), new(0.94f, 0.12f, 0.41f), ivory);
        }
        origin = new(-3.95f, 0, 0.9f);
        Box(new(0, 0.98f, 0), new(4.6f, 3.1f, 4.4f), ivory);
        for (int side = -1; side <= 1; side += 2)
        {
            for (int i = 0; i < 15; i++)
                Box(new(0, 2.53f + i * 0.085f, side * (2.46f - i * 0.171f)), new(5, 0.17f, 0.26f), brick * (1 - i % 2 * 0.12f));
            Box(new(1.4f * side, 1.32f, 2.22f), new(0.84f, 1.18f, 0.08f), glass);
            Box(new(1.4f * side, 1.32f, 2.29f), new(0.08f, 1.18f, 0.04f), ivory);
        }
        Box(new(0, 0.98f, 2.21f), new(1.06f, 2.1f, 0.12f), brick);
        Box(new(-1.6f, 3.55f, 0.7f), new(0.58f, 1.48f, 0.59f), ivory);
        Box(new(-1.6f, 4.26f, 0.7f), new(0.72f, 0.18f, 0.72f), iron);
        origin = default;
        for (int i = 0; i < 8; i++)
        {
            Box(new(4.6f, 0.38f, i * 1.2f - 4), new(0.1f, 1.4f, 0.1f), wood);
            if (i < 7) Box(new(4.6f, 0.78f, i * 1.2f - 3.4f), new(0.09f, 0.11f, 1.21f), wood);
        }
        return mesh.ToArray();

        static Vector3 Radial(int i, int count) => new(MathF.Cos(MathF.Tau * i / count), 0, MathF.Sin(MathF.Tau * i / count));

        void Triangle(Vector3 a, Vector3 b, Vector3 c, Vector3 tint)
        {
            Vector3 n = Vector3.Normalize(Vector3.Cross(b - a, c - a));
            foreach (var v in (ReadOnlySpan<Vector3>)[a, b, c])
                mesh.Add(new(new(v + origin, 1), new(n, 0), new(tint, tint == iron ? 0.65f : 0.02f)));
        }

        void Round(float y0, float y1, float r0, float r1, Vector3 tint, int count = 48, bool cap = false)
        {
            for (int i = 0; i < count; i++)
            {
                var u = Radial(i, count);
                var v = Radial(i + 1, count);
                var a = Vector3.UnitY * y0 + r0 * u;
                var b = Vector3.UnitY * y0 + r0 * v;
                var c = Vector3.UnitY * y1 + r1 * v;
                var d = Vector3.UnitY * y1 + r1 * u;
                Triangle(a, d, c, tint);
                Triangle(c, b, a, tint);
                if (cap) Triangle(Vector3.UnitY * y1, c, d, tint);
            }
        }

        void Box(Vector3 center, Vector3 scale, Vector3 tint)
        {
            ReadOnlySpan<Vector3> axes = [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ];
            for (int i = 0; i < 6; i++)
            {
                int sign = i < 3 ? 1 : -1;
                var p = center + axes[i % 3] * scale * (sign * 0.5f);
                var u = axes[(i + 1) % 3] * scale * (sign * 0.5f);
                var v = axes[(i + 2) % 3] * scale * 0.5f;
                Triangle(p - u - v, p + u - v, p + u + v, tint);
                Triangle(p - u - v, p + u + v, p - u + v, tint);
            }
        }
    }
}
