using System.Numerics;

namespace ClayClash;

internal enum Mode { Menu, Solo, Duo, Demo }
internal enum Phase { Ready, Fighting, Break, Result }
internal enum Cue { Swing, Smack, Dash, Slam, Bell, Win, Parry, Land, Throw, Out, Peel }
internal enum Verdict { None, RingOut, Knockout, Time, Draw }
internal readonly record struct Burst(Cue Kind, Vector3 Point, int Side, float Start, float Strength);

internal sealed class Arena
{
    internal const float Step = 1f / 120, Size = 4.35f, Duration = 60;
    internal readonly Fighter A = new(0), B = new(1);
    internal readonly List<Burst> Effects = [];
    private readonly Brain _red = new(72), _blue = new(163);
    private float _debt, _freeze, _phaseTime;
    private float _bondTime;
    private Fighter? _striker;
    internal float Bond => (_striker == A ? 1 : -1) * Math.Clamp(_bondTime / .32f, 0, 1);
    internal int Difficulty = 1;
    internal Mode Mode { get; private set; }
    internal Phase Phase { get; private set; }
    internal bool Paused { get; private set; }
    internal float Clock { get; private set; }
    internal float Seconds { get; private set; }
    internal float Radius => Size - 2.08f * Math.Clamp(1 - Seconds / 15, 0, 1);
    internal float Shake { get; private set; }
    internal float PhaseTime => _phaseTime;
    internal int Round { get; private set; }
    internal Fighter? Winner { get; private set; }
    internal Verdict Reason { get; private set; }
    internal event Action<Cue>? Sound;

    internal Arena() => Start(Mode.Menu);

    internal void Start(Mode mode)
    {
        Mode = mode;
        A.Wins = B.Wins = Round = 0;
        Paused = false;
        _debt = 0;
        Next();
    }

    private void Next()
    {
        A.Reset(Mode == Mode.Menu);
        B.Reset(Mode == Mode.Menu);
        _red.Reset();
        _blue.Reset();
        Winner = null;
        Round++;
        Seconds = Duration;
        Shake = _phaseTime = _freeze = _bondTime = 0;
        Reason = Verdict.None;
        Effects.Clear();
        Phase = Phase.Ready;
    }

    internal void Pause(bool value)
    {
        if (Mode != Mode.Menu && Phase != Phase.Result) Paused = value;
    }

    internal void Advance(float delta, Pad a = default, Pad b = default)
    {
        if (Paused || !float.IsFinite(delta)) return;
        _debt += Math.Clamp(delta, 0, .125f);
        while (_debt >= Step)
        {
            _debt -= Step;
            Tick(a, b);
        }
    }

    private void Tick(Pad a, Pad b)
    {
        Clock += Step;
        Shake *= .89f;
        for (int i = Effects.Count - 1; i >= 0; i--)
            if (Clock - Effects[i].Start > 1.6f) Effects.RemoveAt(i);
        if (_freeze > 0) { _freeze -= Step; return; }
        _phaseTime += Step;
        PullApart();
        if (Mode == Mode.Menu)
        {
            A.Deform(Clock, false, true);
            B.Deform(Clock, false, true);
            return;
        }
        if (Phase == Phase.Ready && _phaseTime >= 2.15f)
        {
            Phase = Phase.Fighting;
            _phaseTime = 0;
            Sound?.Invoke(Cue.Bell);
        }
        if (Phase == Phase.Fighting)
        {
            Seconds = Math.Max(0, Seconds - Step);
            if (Mode == Mode.Demo) a = _red.Think(A, B, Radius, 1);
            if (Mode is Mode.Solo or Mode.Demo) b = _blue.Think(B, A, Radius, Difficulty);
            A.Control(a, B, this);
            B.Control(b, A, this);
            A.Integrate(this);
            B.Integrate(this);
            if (A.Action == Move.Throw || B.Action == Move.Throw)
            {
                if (A.Action == Move.Throw) Toss(A, B);
                else Toss(B, A);
            }
            else
            {
                Separate();
                Resolve();
            }
            Judge();
        }
        else if (Phase is Phase.Break or Phase.Result)
        {
            Settle(A);
            Settle(B);
            if (Phase == Phase.Break && _phaseTime >= 2.05f)
            {
                if (Winner?.Wins == 2) { Phase = Phase.Result; _phaseTime = 0; }
                else Next();
            }
        }
        Deform(A);
        Deform(B);
    }

    private void Deform(Fighter f)
    {
        float tack = f.Tack;
        f.Deform(Clock, Winner == f);
        if (tack > .5f && f.Tack <= .5f && !f.Fallen && (f.Height > .15f || f.Dodge > .3f))
            Sound?.Invoke(Cue.Peel);
    }

    private void Settle(Fighter f)
    {
        if (f.Height < -6) return;
        f.Velocity *= .91f;
        if (f == Winner && Phase == Phase.Break && f.Height <= 0 && f.Lift == 0 && _phaseTime % .74f < .03f)
            f.Lift = 4.25f;
        f.Integrate(this);
    }

    private void Stick(Fighter hand)
    {
        _striker = hand;
        _bondTime = .32f;
    }

    private void PullApart()
    {
        if (_bondTime <= 0) return;
        var gap = B.Position - A.Position;
        float distance = gap.Length();
        _bondTime = Math.Max(0, _bondTime - Step * (distance > 2.9f ? 3 : 1));
        if (_bondTime <= 0 && distance > 1.92f) Sound?.Invoke(Cue.Peel);
        if (distance < 1.6f || Phase != Phase.Fighting || A.Fallen || B.Fallen ||
            A.Action == Move.Held || B.Action == Move.Held) return;
        // The ligament resists separation equally in both directions.
        var pull = gap / distance * (Step * 8 * Math.Min(1, distance - 1.6f) * Math.Abs(Bond));
        A.Velocity += pull;
        B.Velocity -= pull;
    }

    private void Separate()
    {
        Vector2 gap = B.Position - A.Position;
        float d = gap.Length();
        if (d >= 1.29f || Math.Abs(A.Height - B.Height) > 1.48f) return;
        Vector2 n = d > .0001f ? gap / d : Vector2.UnitX;
        float push = (1.29f - d) * .5f;
        A.Position -= n * push;
        B.Position += n * push;
        // Even a gentle shove joins the skins. Keep the bond alive while
        // pressed together and let either player stretch it by pulling away.
        if (A.Action == Move.Idle && B.Action == Move.Idle && A.Height == 0 && B.Height == 0)
        {
            if (_bondTime <= 0) _striker = A.Velocity.LengthSquared() >= B.Velocity.LengthSquared() ? A : B;
            _bondTime = .32f;
        }
        float speed = Vector2.Dot(A.Velocity - B.Velocity, n);
        if (speed <= 0) return;
        A.Velocity -= n * speed * .59f;
        B.Velocity += n * speed * .59f;
        if (speed > 2.3f)
        {
            A.Impulse(-n * speed * .45f, speed * .49f);
            B.Impulse(n * speed * .45f, speed * .49f);
        }
    }

    private static bool Touching(Fighter f, Fighter other)
    {
        if (f.Connected || other.Dodging || other.Height > 1.17f) return false;
        bool grab = f.Action == Move.Reach;
        if (!grab && f.Action != Move.Strike) return false;
        float t = grab ? f.Reach : f.Punch;
        if (t < .41f) return false;
        Vector2 gap = other.Position - f.Position;
        float forward = Vector2.Dot(gap, f.Face);
        float range = grab ? .93f + .83f * t : 1.05f + (.91f + .87f * f.Power) * t;
        return forward > 0 && forward < range && (gap - forward * f.Face).LengthSquared() < (grab ? .62f : .84f);
    }

    private void Resolve()
    {
        bool red = Touching(A, B), blue = Touching(B, A);
        if (red && blue)
        {
            // Simultaneous attacks never depend on seat order. A punch beats a grab.
            float pa = A.Action == Move.Strike ? A.Power : -1;
            float pb = B.Action == Move.Strike ? B.Power : -1;
            if (Math.Abs(pa - pb) < .16f)
            {
                Recoil(A, -A.Face, 4, .22f);
                Recoil(B, -B.Face, 4, .22f);
                Pop(Cue.Parry, A);
                return;
            }
            red = pa > pb;
            blue = !red;
        }
        if (red) Hit(A, B);
        if (blue) Hit(B, A);
    }

    private void Hit(Fighter f, Fighter other)
    {
        f.Connected = true;
        if (f.Action == Move.Reach)
        {
            f.Begin(Move.Throw);
            other.Begin(Move.Held);
            other.Velocity = Vector2.Zero;
            other.Lift = 0;
            f.Impulse(-f.Face * 3.8f, 5);
            other.Impulse(f.Face * 3, -4);
            Pop(Cue.Throw, other);
            return;
        }
        Stick(f);
        float power = f.Power;
        if (other.Brace > 0)
        {
            bool perfect = other.GuardAge < .135f;
            other.Stamina = Math.Max(0, other.Stamina - (perfect ? .07f : .28f + power * .31f));
            other.Impulse(f.Face * 3.4f, 4);
            if (other.Stamina > 0)
            {
                other.Velocity += f.Face * (perfect ? .6f : 2 + power);
                Recoil(f, -f.Face, perfect ? 5.7f : 2.1f, perfect ? .46f : .17f);
                Pop(Cue.Parry, other);
                return;
            }
            other.GuardLock = 1.3f;
        }
        other.Health = Math.Max(0, other.Health - 10 - (int)(power * 16));
        // A fresh fighter absorbs a heavy blow. Exhausted fighters travel further.
        float force = (4.3f + 5.4f * power) * (1.12f - other.Health * .0055f);
        Recoil(other, f.Face, force, .22f + .17f * power);
        other.Lift = 2.32f + 2.95f * power;
        other.Hurt = 1;
        f.Impulse(-f.Face * 2.5f, 2);
        Pop(power > .66f ? Cue.Slam : Cue.Smack, other, power);
    }

    private static void Recoil(Fighter f, Vector2 dir, float force, float time)
    {
        f.Begin(Move.Stunned, time);
        f.Velocity = dir * force;
        f.Impulse(dir * Math.Min(11, force), Math.Min(12, 3 + force * .9f));
    }

    private void Toss(Fighter f, Fighter other)
    {
        float t = Math.Clamp(f.Time / .47f, 0, 1);
        other.Position = f.Position + f.Face * (.99f + .32f * t - .68f * MathF.Sin(t * MathF.PI));
        other.Height = 1.78f * MathF.Sin(t * MathF.PI * .83f);
        if (t < 1) return;
        Stick(f);
        other.Health = Math.Max(0, other.Health - 19);
        Recoil(other, f.Face, 9.55f - .028f * other.Health, .43f);
        other.Lift = -6.4f;
        other.Hurt = 1;
        f.Begin(Move.Stunned, .21f);
        f.Impulse(f.Face * 4.7f, 7);
        Pop(Cue.Slam, other, .82f);
    }

    private void Judge()
    {
        bool outA = A.Position.Length() > Radius + .12f, outB = B.Position.Length() > Radius + .12f;
        if (A.Action == Move.Held) outA = false;
        if (B.Action == Move.Held) outB = false;
        if (!outA && !outB && A.Health > 0 && B.Health > 0 && Seconds > 0) return;
        Reason = outA || outB ? Verdict.RingOut : A.Health == 0 || B.Health == 0 ? Verdict.Knockout : Verdict.Time;
        A.Fallen = outA;
        B.Fallen = outB;
        int comparison = Reason == Verdict.Time ? A.Health.CompareTo(B.Health) :
            (outB || B.Health <= 0 ? 1 : 0) - (outA || A.Health <= 0 ? 1 : 0);
        Winner = comparison == 0 ? null : comparison > 0 ? A : B;
        if (Winner == null) Reason = Verdict.Draw;
        else Winner.Wins++;
        Phase = Phase.Break;
        _phaseTime = 0;
        A.Begin(Move.Idle);
        B.Begin(Move.Idle);
        if (outA || outB) Pop(Cue.Out, outA ? A : B);
        Pop(Cue.Win, Winner ?? A);
    }

    internal void Pop(Cue cue, Fighter f, float power = 0)
    {
        Sound?.Invoke(cue);
        float y = cue is Cue.Land or Cue.Dash ? .07f : f.Height + f.Stretch * .89f;
        Effects.Add(new(cue, new(f.Position.X, y, f.Position.Y), f.Index, Clock, power));
        if (cue is Cue.Slam or Cue.Smack or Cue.Parry)
        {
            Shake = .048f + .087f * power;
            _freeze = .038f + power * .052f;
        }
        if (cue == Cue.Out) Shake = .18f;
    }
}
