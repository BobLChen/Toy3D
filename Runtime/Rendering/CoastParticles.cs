using System.Numerics;

namespace Toy3D.Rendering;

/// <summary>CPU sparks and continuous ribbons. The GPU bins each pair of endpoints like the simulated rain and spray.</summary>
internal sealed class CoastParticles
{
    internal const int SparkCount = 24, Segments = 8;
    internal const int VertexBase = 5120, FlipbookBase = 8192, FlowBase = 24576;
    private readonly Vector4[] _points = new Vector4[SparkCount * Segments * 2];

    public ReadOnlySpan<Vector4> Animate(float seconds, Vector2 wind, Vector3 origin)
    {
        for (int i = 0; i < SparkCount; i++)
        {
            float phase = i * 2.399963f;
            float t = (seconds * 0.59f + phase) % 1;
            var current = Point(t);
            for (int k = 0; k < Segments; k++)
            {
                var previous = Point(MathF.Max(0, t - 0.027f * (k + 1)));
                int j = 2 * (i * Segments + k);
                _points[j] = new(current, t);
                _points[j + 1] = new(previous, 1 - (float)k / Segments);
                current = previous;
            }

            Vector3 Point(float age)
            {
                var start = new Vector3(-15.55f, 9.72f, -17.3f) - origin;
                float a = phase + age * 6;
                var horizontal = new Vector2(MathF.Cos(a), MathF.Sin(a)) * (0.05f + age * 0.49f) +
                    wind * (age * age * 1.45f);
                return start + new Vector3(horizontal.X, 2.9f * age - age * age, horizontal.Y);
            }
        }
        return _points;
    }

    public static Vector4[] BakeAtlas(int seed)
    {
        var values = new Vector4[FlowBase + 4096 - FlipbookBase];
        // 16 animation frames, each 32x32. RGB is scatter and A is coverage.
        for (int frame = 0; frame < 16; frame++)
        for (int y = 0; y < 32; y++)
        for (int x = 0; x < 32; x++)
        {
            float t = frame / 15f;
            var v = new Vector2(x - 15.5f, y - 15.5f) / 16;
            float angle = MathF.Atan2(v.Y, v.X);
            float edge = 0.6f + 0.12f * MathF.Sin(6 * angle + t * 5) + 0.07f * MathF.Cos(11 * angle - 6 * t);
            float coverage = Math.Clamp(3 * (edge * (0.41f + 0.84f * t) - v.Length()), 0, 1);
            float breakup = CoastTerrain.Hash(x, y, seed + frame / 4) / (float)uint.MaxValue;
            values[frame * 1024 + y * 32 + x] = new(0.76f, 0.9f, 1,
                coverage * (0.4f + 0.6f * breakup) * (1 - t * t));
        }
        for (int y = 0; y < 64; y++)
        for (int x = 0; x < 64; x++)
        {
            float u = x * MathF.Tau / 64, v = y * MathF.Tau / 64;
            var curl = new Vector2(MathF.Cos(v * 3) * MathF.Sin(u * 2), -2f / 3 * MathF.Cos(u * 2) * MathF.Sin(v * 3));
            values[FlowBase - FlipbookBase + y * 64 + x] = new(curl, 0, 0);
        }
        return values;
    }
}
