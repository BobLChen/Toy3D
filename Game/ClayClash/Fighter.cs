using System.Numerics;

namespace ClayClash;

internal readonly record struct Pad(Vector2 Move, bool Punch = false, bool Grab = false, bool Block = false, bool Dash = false);
internal enum Move { Idle, WindUp, Strike, Reach, Throw, Held, Dash, Stunned }

// The torso, head and planted foot have different inertia. Stretch drives
// joint flexion so a landing folds the knees instead of erasing the legs.
internal sealed class Fighter(int index)
{
    public readonly int Index = index;
    public Vector2 Position, Velocity, Face, Lean, Look;
    public float Height, Lift, Stretch, HeadTilt, Guard, Brace, Hurt;
    internal Vector2 Trail { get; private set; }
    internal float Tack { get; private set; }
    private Vector2 _previousCenter, _trailVelocity;
    private float _slump, _peeling;
    private float _stridePhase, _pace;
    internal float Stride => _pace * MathF.Sin(_stridePhase);
    // Same joint heights as pose() in clay.glsl, used by markers and hit sparks.
    private float Rise
    {
        get
        {
            float x = Math.Clamp((Stretch - .31f) / .49f, 0, 1);
            return x * x * (3 - 2 * x);
        }
    }
    internal float Shoulders => .443f + .942f * Rise + .355f * (Stretch - .76f);
    internal float Top => Shoulders + .699f + .42f * Rise + .116f * (Stretch - .76f);
    public float Time, Lock, Power, Cooldown, GuardAge, GuardLock, Stamina;
    public int Health, Wins;
    public Move Action;
    public bool Right, Connected, Fallen;
    private Vector2 _leanSpeed;
    internal float Grip, Wind, Dodge;
    private float _stretchSpeed, _tiltSpeed, _gripSpeed;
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
        Position = new((Index * 2 - 1) * (showcase ? 1.6f : 1.96f), 0);
        Face = showcase ? Vector2.Normalize(new((1 - Index * 2) * .425f, 1)) : new(1 - Index * 2, 0);
        Look = Face;
        Grip = Wind = Dodge = _gripSpeed = 0;
        Velocity = Lean = _leanSpeed = Vector2.Zero;
        Height = Lift = _stretchSpeed = _tiltSpeed = Guard = GuardAge = GuardLock = Brace = HeadTilt = Hurt = Cooldown = 0;
        _previousCenter = Position;
        Trail = _trailVelocity = Vector2.Zero;
        _peeling = _slump = _pace = 0;
        _stridePhase = Index * MathF.PI;
        Stretch = .81f - .08f * Index;
        Tack = Stamina = 1;
        Health = 100;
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
        _stretchSpeed -= squash * .84f;
        _tiltSpeed += squash * .68f - direction.X * .73f;
        if (squash > 5) _slump = Math.Min(1, _slump + squash * .069f);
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
        // The stuck patch pulls back before peeling off. It never locks the controls.
        if (!Fallen && Height <= 0) Velocity += Trail * (Tack * 9 * dt);
        Position += Velocity * dt;
        if (Height > 0 || Lift != 0 || Fallen)
        {
            Lift -= 28 * dt;
            Height += Lift * dt;
            if (!Fallen && Height <= 0)
            {
                Height = 0;
                float impact = -Lift;
                Lift = 0;
                _peeling = 0;
                Trail = _trailVelocity = Vector2.Zero;
                Tack = 1;
                Impulse(-Velocity * .67f, Math.Min(12, impact * 2.28f));
                if (impact > 3.7f) arena.Pop(Cue.Land, this);
            }
        }
    }

    private void Adhesion()
    {
        const float dt = Arena.Step;
        var displacement = Position - _previousCenter;
        _previousCenter = Position;
        if (Fallen || displacement.LengthSquared() > .25f)
        {
            Trail = _trailVelocity = Vector2.Zero;
            Tack = Fallen ? 0 : 1;
            return;
        }
        // While attached, the trailing edge stays on the same spot of the mat.
        // The ligament narrows under tension and peels free. Gravity pins it again
        // only once the centre has landed, so the same thread can't form mid-air.
        Trail -= displacement * Tack;
        float strain = MathF.Sqrt(Trail.LengthSquared() + Height * Height);
        if (_peeling <= 0 && (strain > 1.12f || Height > .84f)) _peeling = .24f;
        if (_peeling > 0 || (Height > 0 && Tack <= 0))
        {
            _peeling = Math.Max(0, _peeling - dt);
            Tack = Math.Max(0, Tack - 8.5f * dt);
        }
        else Tack = Math.Min(1, Tack + 12 * dt);
        // A small residue creeps back into the body after stopping.
        float spring = 356 - 340 * Tack;
        _trailVelocity += (-Trail * spring - _trailVelocity * (23 - 15 * Tack)) * dt;
        Trail += _trailVelocity * dt;
        if (Trail.LengthSquared() > 2.56f) Trail = Vector2.Normalize(Trail) * 1.6f;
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
        Adhesion();
        float motion = Math.Min(1, Velocity.Length() / 4.4f);
        bool walk = Height == 0 && !Fallen && Action is Move.Idle or Move.WindUp or Move.Reach;
        _pace += ((walk ? motion : 0) - _pace) * 17 * dt;
        _stridePhase = (_stridePhase + Velocity.Length() * 4.35f * dt) % MathF.Tau;
        float cycle = time * (Index == 0 ? 3.04f : 2.68f) + Index * 2.7f;
        float effort = .5f + .5f * MathF.Sin(cycle + .47f * MathF.Sin(cycle * .7f));
        float sway = MathF.Sin(cycle * 1.73f + Index);
        var across = new Vector2(-Face.Y, Face.X);
        Vector2 target = -Velocity * .047f - Face * Charge * .22f + Face * Punch * .23f;
        target += across * (.11f * sway) + Face * (.15f - .16f * effort);
        if (Action == Move.Stunned) target = -Velocity * .077f;
        if (Action == Move.Held) target = Vector2.Zero;
        _leanSpeed += ((target - Lean) * 116 - _leanSpeed * 9) * dt;
        Lean = Vector2.Clamp(Lean + _leanSpeed * dt, new(-.54f), new(.54f));

        // Trying to rise costs support. Once the gel starts to topple, its
        // weight spreads over the mat before the next effort can lift it.
        float support = Math.Min(1, Lean.Length() * 1.4f + .45f * Trail.Length());
        float rest = .635f + .31f * effort - .16f * support - .047f * motion;
        if (showcase) rest = .664f + .224f * effort - .05f * support;
        else rest = Math.Max(.552f, rest);
        rest += .105f * Punch - Charge * .21f - Guard * .093f - .32f * _slump;
        if (Action == Move.Dash) rest -= .17f;
        if (Action == Move.Throw) rest = .84f + .23f * Math.Max(0, Grip);
        if (Action == Move.Held) rest = .99f + .15f * Tack;
        if (Action == Move.Stunned && Height > .12f) rest = .96f;
        if (celebrate) rest = .91f + .18f * MathF.Sin(time * 10);
        if (Health <= 0 && Height <= 0) rest = .30f;
        _slump = Math.Max(0, _slump - dt * 1.75f);
        float stiffness = rest < Stretch ? 205 : 134;
        _stretchSpeed += ((rest - Stretch) * stiffness - 12.4f * _stretchSpeed) * dt;
        Stretch = Math.Clamp(Stretch + _stretchSpeed * dt, .305f, 1.24f);
        _tiltSpeed += ((.42f * sway - Vector2.Dot(_leanSpeed, across) * .27f - HeadTilt) * 86 - 6 * _tiltSpeed) * dt;
        HeadTilt = Math.Clamp(HeadTilt + _tiltSpeed * dt, -.95f, .95f);
    }
}
