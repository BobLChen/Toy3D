using System.Numerics;

namespace Toy3D.Rendering;

/// <summary>Bounded world-space trail. The unsnapped head follows the emitter between samples.</summary>
internal sealed class ParticleTrail
{
    private const int Capacity = CoastParticles.Segments + 1;
    private readonly Vector3[] _points = new Vector3[Capacity];
    private readonly float[] _time = new float[Capacity];
    private int _first, _count;
    public int Count => _count;

    public Vector3 Point(int index) => _points[At(index)];
    public float Time(int index) => _time[At(index)];
    private int At(int index) => (uint)index < _count ? (_first + index) % Capacity : throw new ArgumentOutOfRangeException(nameof(index));

    public void Reset() => _count = 0;

    public void Push(Vector3 position, float now, float lifetime)
    {
        if (!float.IsFinite(now) || !float.IsFinite(position.LengthSquared()) || !float.IsFinite(lifetime) || lifetime <= 0)
            throw new ArgumentException("Trail position, time and lifetime must be finite with a positive lifetime.");
        if (_count > 0 && (now < Time(0) || Vector3.DistanceSquared(position, Point(0)) > 9)) Reset();
        // Compare timestamps in the same representation used when seeding a full-length strip.
        float cutoff = now - lifetime;
        while (_count > 0 && Time(_count - 1) < cutoff) _count--;
        bool keep = _count == 1 || _count > 1 && (now - Time(1) >= lifetime / (Capacity - 1) ||
            Vector3.DistanceSquared(position, Point(1)) >= 0.12f * 0.12f);
        if (_count == 0 || keep && now > Time(0))
        {
            _first = (_first + Capacity - 1) % Capacity;
            _count = Math.Min(_count + 1, Capacity);
        }
        _points[_first] = position;
        _time[_first] = now;
    }
}
