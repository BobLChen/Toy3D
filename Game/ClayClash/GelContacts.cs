using System.Numerics;
using static ClayClash.Part;

namespace ClayClash;

// Indices 0..14 are red, 15..29 are blue. Each patch can form one
// independent joint with another patch, including on the same fighter.
internal sealed class GelContacts
{
    internal struct Bond(int a, int b, float rest)
    {
        internal readonly int A = a, B = b;
        internal readonly float Rest = rest;
        internal float Strength = 1;
        internal readonly bool Cross => A / GelBody.Size != B / GelBody.Size;
    }

    private const int N = GelBody.Size;
    private readonly Bond[] _bonds = new Bond[N];
    private readonly float[] _cooldown = new float[2 * N];
    private readonly GelBody[] _bodies;
    private uint _touching;
    private int _count;
    private float _soundDelay, _stepDelay;
    internal ReadOnlySpan<Bond> Active => _bonds.AsSpan(0, _count);

    internal GelContacts(Fighter a, Fighter b) => _bodies = [a.Body, b.Body];

    internal void Reset()
    {
        _count = 0;
        _touching = 0;
        _soundDelay = _stepDelay = 0;
        Array.Clear(_cooldown);
    }

    internal ref GelPoint Point(int id) => ref _bodies[id / N][(Part)(id % N)];
    private static float Radius(int id) => GelBody.Radius((Part)(id % N));
    private static uint Pair(int a, int b) => (1u << a) | (1u << b);

    private void Join(int a, int b)
    {
        _touching |= Pair(a, b);
        _bonds[_count++] = new(a, b, .88f * (Radius(a) + Radius(b)));
    }

    private void Release(int i)
    {
        var link = _bonds[i];
        _touching &= ~Pair(link.A, link.B);
        _cooldown[link.A] = _cooldown[link.B] = .136f;
        _bonds[i] = _bonds[--_count];
    }

    // A confirmed strike or throw drives the fist to the nearest patch
    // of the defender. An empty swing cannot make a remote connection.
    internal void Grip(Fighter f, Part hand)
    {
        int a = f.Index * N + (int)hand, b = -1;
        // A successful grab can peel a palm from the fighter's own
        // body. A palm already on the opponent keeps its original hold.
        for (int i = 0; i < _count; i++)
        {
            if (_bonds[i].A != a && _bonds[i].B != a) continue;
            if (_bonds[i].Cross) return;
            Release(i);
            break;
        }
        ref var fist = ref Point(a);
        float best = float.MaxValue;
        for (int j = (1 - f.Index) * N; j < (2 - f.Index) * N; j++)
        {
            if ((_touching & (1u << j)) != 0) continue;
            float distance = Vector3.Distance(fist.Position, Point(j).Position) - Radius(j);
            if (distance < best) { best = distance; b = j; }
        }
        if (b < 0) return;
        fist.Planted = false;
        ref var hit = ref Point(b);
        var d = hit.Position - fist.Position;
        if (d.LengthSquared() > .0001f)
        {
            Vector3 n = Vector3.Normalize(d);
            fist.Position += n * Math.Max(0, best - Radius(a));
            hit.Velocity += n * (3.4f + f.Power * 5);
            fist.Velocity -= n * 1.7f;
        }
        Join(a, b);
    }

    internal void Detect(bool opponents)
    {
        for (int i = 0; i < 2 * N; i++)
        {
            _cooldown[i] = Math.Max(0, _cooldown[i] - Arena.Step);
            if ((_touching & (1u << i)) != 0 || _cooldown[i] > 0) continue;
            ref var p = ref Point(i);
            float closest = 1;
            int nearest = -1;
            for (int j = i + 1; j < 2 * N; j++)
            {
                bool self = i / N == j / N;
                if (!self && !opponents) break;
                if ((_touching & (1u << j)) != 0 || _cooldown[j] > 0) continue;
                ref var q = ref Point(j);
                float r = Radius(i) + Radius(j) + (self ? -.044f : .042f);
                float d = Vector3.DistanceSquared(p.Position, q.Position);
                if (d >= r * r * closest) continue;
                // Shared anatomy and deliberate resting poses should never
                // weld themselves shut. A flung arm or folded leg can stick.
                if (self && (GelBody.Neighbours((Part)(i % N), (Part)(j % N)) ||
                    Vector3.DistanceSquared(p.Target, q.Target) < r * r)) continue;
                closest = d / (r * r);
                nearest = j;
            }
            if (nearest >= 0) Join(i, nearest);
        }
    }

    internal Cue? Step(Arena arena)
    {
        Fighter a = arena.A, b = arena.B;
        bool fight = arena.Phase == Phase.Fighting;
        bool carry = a.Action == Move.Held || b.Action == Move.Held;
        bool supportA = a.Body.Supported, supportB = b.Body.Supported;
        a.Body.Predict(a, b, arena.Clock, arena.Winner == a);
        b.Body.Predict(b, a, arena.Clock, arena.Winner == b);
        if (fight) Detect(!a.Dodging && !b.Dodging && Vector2.DistanceSquared(a.Position, b.Position) < 16);
        Vector2 pull = default;
        bool snapped = fight && (supportA && !a.Body.Supported && (a.Height > .15f || a.Dodge > .3f) ||
            supportB && !b.Body.Supported && (b.Height > .15f || b.Dodge > .3f));
        _soundDelay -= Arena.Step;
        for (int i = _count - 1; i >= 0; i--)
        {
            ref var link = ref _bonds[i];
            ref var p = ref Point(link.A);
            ref var q = ref Point(link.B);
            var d = q.Position - p.Position;
            float gap = Math.Max(0, d.Length() - link.Rest);
            float load = Math.Max(0, Vector3.Distance(p.Target, q.Target) - link.Rest);
            // Only sustained tension peels adhesive. Resting or compressing
            // the patch preserves it and lets the pulled skin fuse again.
            float strain = Math.Max(gap, load * .48f) * (link.Cross ? .71f : 2.2f);
            if (carry && link.Cross) strain *= .48f;
            link.Strength = Math.Clamp(link.Strength + Arena.Step * (strain < .23f ? 6 : -12 * (strain - .23f)), 0, 1);
            if (!fight || link.Strength == 0 || strain > 1.66f)
            {
                snapped |= fight && link.Cross;
                Release(i);
                continue;
            }
            if (!link.Cross || carry || gap <= 0) continue;
            var n = new Vector2(d.X, d.Z) / d.Length();
            pull += n * ((link.A < N ? 1 : -1) * gap * 28 * link.Strength);
        }
        if (pull.LengthSquared() > 256) pull = Vector2.Normalize(pull) * 16;
        a.Velocity += pull * Arena.Step;
        b.Velocity -= pull * Arena.Step;

        for (int pass = 0; pass < 3; pass++)
        {
            foreach (var link in Active)
            {
                ref var p = ref Point(link.A);
                ref var q = ref Point(link.B);
                Vector3 d = q.Position - p.Position;
                float length = d.Length();
                if (length < .0001f) continue;
                float k = length < link.Rest ? .17f : .011f + .019f * link.Strength;
                Vector3 correction = d * (k * (length - link.Rest) / length);
                p.Position += correction;
                q.Position -= correction;
            }
            a.Body.Shape(a.Fallen);
            b.Body.Shape(b.Fallen);
        }
        a.Body.Finish(a, arena.Radius);
        b.Body.Finish(b, arena.Radius);
        _stepDelay -= Arena.Step;
        if (snapped && _soundDelay <= 0)
        {
            _soundDelay = .14f;
            return Cue.Peel;
        }
        if (fight && (a.Body.Landed || b.Body.Landed) && _stepDelay <= 0)
        {
            _stepDelay = .16f;
            return Cue.Footstep;
        }
        return null;
    }
}
