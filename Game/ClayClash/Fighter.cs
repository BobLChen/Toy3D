using System.Numerics;

namespace ClayClash;

internal readonly record struct Pad(Vector2 Move, bool Punch = false, bool Grab = false, bool Block = false, bool Dash = false);
internal enum Move { Idle, WindUp, Strike, Reach, Throw, Held, Dash, Stunned }

// Feet, torso and ear tips have different inertia. The shader uses reciprocal width
// for the vertical stretch to keep the volume of the clay approximately constant.
internal sealed class Fighter(int index)
{
    public readonly int Index = index;
    public Vector2 Position, Velocity, Face, Lean, Look;
    public float Height, Lift, Stretch, Ear, Stride, Walk, Guard, Brace, Hurt;
    public float Time, Lock, Power, Cooldown, GuardAge, GuardLock, Stamina;
    public int Health, Wins;
    public Move Action;
    public bool Right, Connected, Fallen;
    private Vector2 _leanSpeed;
    internal float Grip, Wind, Dodge;
    private float _stretchSpeed, _earSpeed, _gripSpeed;
    internal Pad Previous;
    internal float Charge => Action == Move.WindUp ? Math.Min(1, Time / .64f) : 0;
    internal bool Dodging => Action == Move.Dash && Time < .145f;
    internal float Punch => Action != Move.Strike ? 0 :
        MathF.Sin(MathF.PI * Math.Clamp(Time / (.29f + Power * .12f), 0, 1));
    internal float Reach => Action switch
    {
        Move.Reach => MathF.Sin(MathF.PI * Math.Clamp(Time / .34f, 0, 1)),
        Move.Throw => 1,
        _ => 0
    };

    internal void Reset(bool showcase)
    {
        Position = new((Index * 2 - 1) * (showcase ? 1.57f : 1.96f), 0);
        Face = showcase ? Vector2.Normalize(new((1 - Index * 2) * .62f, 1)) : new(1 - Index * 2, 0);
        Look = Face;
        Grip = Wind = Dodge = _gripSpeed = 0;
        Velocity = Lean = _leanSpeed = Vector2.Zero;
        Height = Lift = _stretchSpeed = _earSpeed = Guard = GuardLock = Brace = Walk = Ear = Hurt = Cooldown = 0;
        Stretch = Stamina = 1;
        Health = 100;
        Stride = Index * 2;
        Power = Lock = Time = 0;
        Action = Move.Idle;
        Right = Index == 0;
        Connected = Fallen = false;
        Previous = default;
    }

    internal void Begin(Move action, float duration = 0)
    {
        Action = action;
        Time = 0;
        Lock = duration;
        Connected = false;
        Brace = 0;
        if (action != Move.Strike) Power = 0;
    }

    internal void Impulse(Vector2 direction, float squash)
    {
        _leanSpeed += direction;
        _stretchSpeed -= squash;
        _earSpeed += squash * .94f - direction.X * .7f;
    }

    internal void Control(Pad input, Fighter other, Arena arena)
    {
        var old = Previous;
        Previous = input;
        Vector2 stick = input.Move.LengthSquared() > 1 ? Vector2.Normalize(input.Move) : input.Move;
        if (Action is Move.Held or Move.Throw or Move.Stunned) return;
        Vector2 to = other.Position - Position;
        if (Action is Move.Idle or Move.WindUp && to.LengthSquared() > .0001f)
        {
            var aim = Vector2.Normalize(to);
            Face = Vector2.Dot(Face, aim) < -.8f ? aim : Vector2.Normalize(Vector2.Lerp(Face, aim, .23f));
        }
        if (Action == Move.Idle)
        {
            if (input.Dash && !old.Dash && Cooldown <= 0)
            {
                Begin(Move.Dash, .215f);
                Cooldown = 1.12f;
                Velocity = (stick.LengthSquared() > .05f ? Vector2.Normalize(stick) : Face) * 9.8f;
                Impulse(-Velocity * .45f, 4.7f);
                arena.Pop(Cue.Dash, this);
            }
            else if (input.Grab && !old.Grab)
            {
                Begin(Move.Reach, .46f);
                Velocity += Face * 2.55f;
                Impulse(Face * 2.5f, 2.4f);
                arena.Pop(Cue.Swing, this);
            }
            else if (input.Block && GuardLock <= 0)
            {
                GuardAge = Brace == 0 ? 0 : GuardAge + Arena.Step;
                Brace = 1;
            }
            else
            {
                Brace = 0;
                if (input.Punch)
                {
                    Right = !Right;
                    Begin(Move.WindUp);
                    Impulse(-Face * 1.4f, 2.2f);
                }
            }
        }
        if (Action == Move.WindUp && (!input.Punch || Time >= .86f))
        {
            float power = Charge;
            Begin(Move.Strike, .37f + power * .18f);
            Power = power;
            Velocity += Face * (1.9f + power * 3);
            Impulse(Face * (3 + power * 4), -3 - power * 2);
            arena.Pop(Cue.Swing, this);
        }
        if (Action == Move.Dash) return;
        float speed = Action switch { Move.Idle => Brace > 0 ? 1.5f : 4.45f, Move.WindUp => 2.1f, _ => 1.05f };
        var oldVelocity = Velocity;
        Velocity = Vector2.Lerp(Velocity, stick * speed, (Action == Move.Idle ? 15f : 8f) * Arena.Step);
        _leanSpeed -= (Velocity - oldVelocity) * .8f;
    }

    internal void Integrate(Arena arena)
    {
        const float dt = Arena.Step;
        Time += dt;
        GuardLock = Math.Max(0, GuardLock - dt);
        Cooldown = Math.Max(0, Cooldown - dt);
        Hurt = Math.Max(0, Hurt - dt * 3.15f);
        if (Brace == 0 && GuardLock == 0) Stamina = Math.Min(1, Stamina + dt * .34f);
        if (Action == Move.Held) return;
        if (Action == Move.Stunned || Fallen)
            Velocity *= 1 - dt * (Height > 0 ? 1.52f : 6.9f);
        else if (Action == Move.Throw) Velocity *= 1 - dt * 18;
        if (Lock > 0 && Time >= Lock && !Fallen) Begin(Move.Idle);
        Position += Velocity * dt;
        if (Height > 0 || Lift != 0 || Fallen)
        {
            Lift -= 28 * dt;
            Height += Lift * dt;
            if (!Fallen && Height <= 0)
            {
                Height = 0;
                float impact = -Lift;
                Lift = impact > 2.8f ? impact * .36f : 0;
                Impulse(-Velocity * .67f, Math.Min(10, impact * 1.9f));
                if (impact > 3.7f) arena.Pop(Cue.Land, this);
            }
        }
    }

    internal void Deform(float time, bool celebrate, bool showcase = false)
    {
        const float dt = Arena.Step;
        Guard += ((Action == Move.Idle ? Brace : 0) - Guard) * 22 * dt;
        Vector2 look = Face;
        if (!showcase && Face.Y > -.6f && Action is Move.Idle or Move.WindUp)
            look = Vector2.Normalize(Face + new Vector2(0, .40f));
        Look = Vector2.Dot(Look, look) < -.9f ? look : Vector2.Normalize(Vector2.Lerp(Look, look, .23f));
        Wind += (Charge - Wind) * (Charge > 0 ? 39 : 23) * dt;
        Dodge += ((Dodging ? 1 : 0) - Dodge) * 23 * dt;
        float lift = Action switch
        {
            Move.Throw => MathF.Sin(Time * 6.3f),
            Move.Held => -MathF.Sin(Time * 6.3f),
            _ => 0
        };
        _gripSpeed += ((lift - Grip) * 683 - 29 * _gripSpeed) * dt;
        Grip = Math.Clamp(Grip + _gripSpeed * dt, -1, 1);
        float speed = Velocity.Length();
        Walk += ((Action is Move.Idle or Move.WindUp ? Math.Min(1, speed / 3) : 0) - Walk) * 18 * dt;
        Stride = (Stride + speed * 4.35f * dt) % MathF.Tau;
        float bounce = time * 5.45f + Index * 1.8f;
        Vector2 target = Velocity * .043f - Face * Charge * .19f + Face * Punch * .2f;
        target += Face * (.034f * MathF.Sin(bounce));
        if (Action == Move.Stunned) target = -Velocity * .052f;
        _leanSpeed += ((target - Lean) * 174 - _leanSpeed * 11) * dt;
        Lean = Vector2.Clamp(Lean + _leanSpeed * dt, new(-.56f), new(.56f));
        float rest = 1 + .038f * MathF.Sin(bounce) - Charge * .205f - Guard * .145f;
        rest += Walk * .066f * MathF.Cos(Stride * 2);
        rest += Math.Clamp(Lift * .044f, -.17f, .24f);
        if (Action == Move.Dash) rest -= .26f;
        if (Action == Move.Held) rest += .13f;
        if (celebrate) rest += .13f * MathF.Sin(time * 12);
        _stretchSpeed += ((rest - Stretch) * 309 - 12 * _stretchSpeed) * dt;
        Stretch = Math.Clamp(Stretch + _stretchSpeed * dt, .60f, 1.37f);
        _earSpeed += ((-.09f * Velocity.X + .12f * MathF.Cos(bounce) - Ear) * 138 - 8 * _earSpeed) * dt;
        Ear = Math.Clamp(Ear + _earSpeed * dt, -.77f, .77f);
    }
}
