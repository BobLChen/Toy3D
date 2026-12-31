using System.Numerics;

namespace ClayClash;

// Decide in bursts, then commit to the same input a person can hold.
internal sealed class Brain(int seed)
{
    private readonly Random _dice = new(seed);
    private Pad _intent;
    private float _wait, _charge, _flank;
    internal void Reset() { _wait = _charge = _flank = 0; _intent = default; }

    internal Pad Think(Fighter me, Fighter rival, float radius, int level)
    {
        const float dt = Arena.Step;
        _wait -= dt;
        _charge -= dt;
        if (_wait > 0)
            return _intent with { Punch = _charge > 0, Dash = false, Grab = false };
        float Next() => _dice.NextSingle();
        _wait = .23f - level * .067f + Next() * .086f;
        var gap = rival.Position - me.Position;
        float range = gap.Length();
        var dir = range > .01f ? gap / range : me.Face;
        var side = new Vector2(-dir.Y, dir.X);
        if (Next() < .31f) _flank = Next() < .5f ? -1 : 1;
        float edge = radius - me.Position.Length();
        Vector2 center = -me.Position / Math.Max(.1f, me.Position.Length());
        Vector2 aim = dir * (range > 1.52f ? 1 : .17f) + side * _flank * .30f;
        if (edge < .93f) aim = center * .95f + dir * .34f;
        float roll = Next();
        if (me.Action == Move.WindUp && _charge > 0) return _intent = new(aim, Punch: true);
        if (me.Action != Move.Idle) return _intent = new(aim);
        if (rival.Action is Move.WindUp or Move.Strike && range < 2.72f && roll < .19f + .26f * level)
            return _intent = new(aim * .2f, Block: true);
        if (edge < .55f && me.Cooldown == 0 && level > 0)
            return _intent = new(center, Dash: true);
        if (range < 1.80f && (rival.Brace > 0 || roll < .2f + level * .053f))
            return _intent = new(aim, Grab: true);
        if (range < 2.36f && roll < .47f + .18f * level)
        {
            _charge = Next() < .37f + .08f * level || range > 2 ? .5f + Next() * .23f : .064f + .06f * Next();
            return _intent = new(aim, Punch: true);
        }
        if (range < 1.9f && roll > .80f) aim = edge > 1.35f ? side * _flank - dir * .56f : center;
        return _intent = new(aim, Dash: level > 0 && me.Cooldown <= 0 && range > 3.6f && roll < .21f);
    }
}
