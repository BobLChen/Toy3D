using System.Numerics;

namespace Toy3D.Rendering;

/// <summary>CPU sparks and continuous ribbons. The GPU bins each pair of endpoints like the simulated rain and spray.</summary>
internal sealed class CoastParticles
{
    internal const int SparkCount = 24, MaxSparks = 128, Segments = 8, TileWords = 298;
    internal const int VertexBase = 5120, FlipbookBase = 8192, FlowBase = 24576;
    internal const int FieldBase = FlowBase + 4096;
    private readonly Vector4[] _points = new Vector4[MaxSparks * Segments * 2];
    private readonly ParticleTrail[] _trails = Enumerable.Range(0, MaxSparks).Select(_ => new ParticleTrail()).ToArray();
    private float _lastTime = float.NegativeInfinity;
    private Vector3 _previousEmitter;
    private int _count;

    public ReadOnlySpan<Vector4> Animate(float seconds, Vector2 wind, Vector3 origin) =>
        Animate(seconds, wind, origin, new(-15.55f, 9.72f, -17.3f), SparkCount, 0.36f);

    public ReadOnlySpan<Vector4> Animate(float seconds, Vector2 wind, Vector3 origin, Vector3 emitter, int count, float lifetime)
    {
        count = Math.Clamp(count, 0, MaxSparks);
        lifetime = Math.Clamp(lifetime, 0.04f, 1.5f);
        bool jump = Vector3.DistanceSquared(emitter, _previousEmitter) > 9;
        bool seek = seconds < _lastTime || seconds - _lastTime > lifetime;
        for (int i = 0; i < count; i++)
        {
            var trail = _trails[i];
            float phase = i * 2.399963f;
            float t = (seconds * 0.59f + i * 0.754877666f) % 1;
            float birth = seconds - t / 0.59f;
            bool restart = seek || i >= _count;
            if (restart || jump || trail.Count > 0 && trail.Time(0) < birth) trail.Reset();
            if (restart || !jump && trail.Count == 0)
            {
                for (int k = Segments; k > 0; k--)
                {
                    float age = t - 0.59f * lifetime * k / Segments;
                    if (age >= 0) trail.Push(Point(age), seconds - lifetime * k / Segments, lifetime);
                }
            }
            trail.Push(Point(t), seconds, lifetime);
            for (int k = 0; k < Segments; k++)
            {
                int j = 2 * (i * Segments + k);
                int a = Math.Min(k, trail.Count - 1), b = Math.Min(k + 1, trail.Count - 1);
                float width = Math.Clamp(1 - (seconds - trail.Time(a)) / lifetime, 0, 1);
                _points[j] = new(trail.Point(a) - origin, t);
                _points[j + 1] = new(trail.Point(b) - origin, k != 0 && a == b ? 0 : width);
            }

            Vector3 Point(float age)
            {
                float angle = phase + age * 6;
                var horizontal = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * (0.05f + age * 0.49f) +
                    wind * (age * age * 1.45f);
                return emitter + new Vector3(horizontal.X, 2.9f * age - age * age, horizontal.Y);
            }
        }
        _lastTime = seconds;
        _previousEmitter = emitter;
        _count = count;
        return _points.AsSpan(0, count * Segments * 2);
    }

    public static Vector4[] BakeField()
    {
        var values = new Vector4[4096];
        for (int z = 0; z < 16; z++)
        for (int y = 0; y < 16; y++)
        for (int x = 0; x < 16; x++)
        {
            float a = x * MathF.Tau / 16, b = y * MathF.Tau / 16, c = z * MathF.Tau / 16;
            // Each component is independent of its own axis, giving a divergence-free periodic field.
            values[x + 16 * y + 256 * z] = new(MathF.Cos(b) * MathF.Sin(c), MathF.Cos(c) * MathF.Sin(a),
                MathF.Cos(a) * MathF.Sin(b), 0);
        }
        return values;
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
