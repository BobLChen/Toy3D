using System.Numerics;
using ClayClash;
using Silk.NET.Input;
using static Tests;

Measure("Local controls, simultaneous actions, NPC and pause", Modes);
Measure("Elastic punches, blocks, dashes and grabs", Fights);
Measure("Clinging, peeling, slumping and self-righting", Gel);
Measure("All skin contact pairs and self-adhesion", SoftBody.ContactPairs);
Measure("Resting adhesion and equal pull on both players", SoftBody.Resistance);
Measure("Planted feet, stagger and head overshoot", SoftBody.Gait);
Measure("Concurrent bonds, independent peeling and elastic reach", SoftBody.Tug);
Measure("Ring outs, timer, draws, shrink and best of three", Rounds);
Measure("AI matches and fixed time step", Bots);
Measure("Original music and impact voices", Mix);
if (args.Contains("--gpu")) Measure("Vulkan readback, silhouettes and animation", () => Pictures.Run(args));

static Arena Duet(float distance = 1.62f)
{
    var game = new Arena();
    game.Start(Mode.Duo);
    for (int i = 0; i < 270; i++) game.Advance(Arena.Step);
    Check(game.Phase == Phase.Fighting);
    game.A.Position = new(-distance * .5f, 0);
    game.B.Position = new(distance * .5f, 0);
    ResetPose(game);
    return game;
}

static void ResetPose(Arena game)
{
    game.Contacts.Reset();
    game.A.Body.Reset(game.A, game.B, game.Clock);
    game.B.Body.Reset(game.B, game.A, game.Clock);
}

static void Run(Arena game, int frames, Pad a = default, Pad b = default)
{
    for (int i = 0; i < frames; i++) game.Advance(Arena.Step, a, b);
}

static float Attachment(Arena game)
{
    float strength = 0;
    foreach (var link in game.Contacts.Active)
        if (link.Cross) strength = Math.Max(strength, link.Strength);
    return strength;
}

static void Modes()
{
    var game = new Arena();
    using var hud = new Hud(game);
    Check(game.Mode == Mode.Menu);
    hud.Press(Key.Tab);
    Check(game.Difficulty == 2);
    hud.Press(Key.F1);
    Check(hud.Help);
    hud.Press(Key.Escape);
    hud.Press(Key.Number2);
    Check(game.Mode == Mode.Duo);
    var original = game.A.Position;
    Run(game, 180, new(Vector2.UnitX, true), new(-Vector2.UnitX));
    Check(game.Phase == Phase.Ready && game.A.Position == original);
    Run(game, 120, new(Vector2.UnitX), new(-Vector2.UnitX));
    Check(game.A.Position.X > original.X && game.B.Position.X < -original.X);
    hud.Press(Key.Escape);
    var held = (game.A.Position, game.B.Position, game.Clock);
    Run(game, 90);
    Check(game.Paused && held == (game.A.Position, game.B.Position, game.Clock));
    hud.Press(Key.Enter);
    Check(!game.Paused);
    hud.Press(Key.F1);
    Check(game.Paused && hud.Help);
    hud.Press(Key.Enter);
    hud.Press(Key.R);
    Check(game.Phase == Phase.Ready && game.Round == 1);
    hud.Press(Key.Escape);
    hud.Press(Key.Q);
    Check(game.Mode == Mode.Menu);
    hud.Press(Key.Number1);
    Run(game, 1200);
    Check(game.Mode == Mode.Solo && (game.A.Health < 100 || game.B.Wins > 0));
    Check(game.B.Health == 100);
    hud.Press(Key.B);
    hud.Press(Key.M);
    Check(!hud.Music && hud.Muted);
}

static void Fights()
{
    Pad jab = new(default, Punch: true), grab = new(default, Grab: true), guard = new(default, Block: true);
    var game = Duet();
    Run(game, 5, jab);
    Run(game, 18);
    int small = game.B.Health;
    Check(small < 100 && game.B.Hurt > 0 && game.A.Connected && Attachment(game) > 0);
    Run(game, 28);
    Run(game, 52, new(-Vector2.UnitX), new(Vector2.UnitX));
    Run(game, 20);
    Check(game.B.Health == small && Attachment(game) == 0);
    game = Duet(2.55f);
    Run(game, 5, jab);
    Run(game, 65);
    Check(game.B.Health == 100);
    game = Duet(2.55f);
    // Leave space behind the defender to sample both the landing and the rebound.
    game.A.Position -= Vector2.UnitX * 2.61f;
    game.B.Position -= Vector2.UnitX * 2.61f;
    ResetPose(game);
    Run(game, 79, jab);
    Check(game.A.Charge == 1 && game.A.Stretch < .86f);
    bool hand = game.A.Right;
    float minimum = 2, maximum = 0, height = 0, lean = 0;
    for (int i = 0; i < 160; i++)
    {
        Run(game, 1);
        Check(hand == game.A.Right);
        minimum = Math.Min(minimum, game.B.Stretch);
        maximum = Math.Max(maximum, game.B.Stretch);
        height = Math.Max(height, game.B.Height);
        lean = Math.Max(lean, game.B.Lean.Length());
    }
    Console.WriteLine($"[elastic] Stretch {minimum:F2} to {maximum:F2}, peak lift {height:F2}, lean {lean:F2}");
    Check(game.B.Health < small && minimum < .4f && maximum > .89f && height > .34f && lean > .17f);
    Check(!game.B.Fallen && game.B.Height == 0 && game.B.Stretch > minimum + .18f);
    game = Duet();
    Run(game, 2, jab, guard);
    Run(game, 22, default, guard);
    Check(game.A.Action == Move.Stunned && game.B.Health == 100 && game.B.Stamina < 1);
    game = Duet();
    game.B.Stamina = .2f;
    Run(game, 30, default, guard);
    Run(game, 7, jab, guard);
    Run(game, 22, default, guard);
    Check(game.B.GuardLock > 0 && game.B.Health < 100);
    game = Duet();
    Run(game, 1, grab, guard);
    Run(game, 40, default, guard);
    Check(game.A.Action == Move.Throw && game.B.Action == Move.Held && game.B.Height > 1);
    Run(game, 43);
    Check(game.B.Health == 81 && game.B.Hurt > 0);
    game = Duet();
    Run(game, 4, jab, jab);
    Run(game, 18);
    Check(game.A.Health == 100 && game.B.Health == 100 && game.A.Action == Move.Stunned && game.B.Action == Move.Stunned);
    game = Duet();
    Run(game, 1, jab, new(Vector2.UnitY, Dash: true));
    Run(game, 50);
    Check(game.B.Health == 100 && game.B.Cooldown > 0 && game.B.Position.Y > 1);
    Run(game, 1, default, new(Vector2.UnitY, Dash: true));
    Check(!game.B.Dodging);
}

static void Gel()
{
    var game = Duet(4);
    float low = 1, high = 0;
    for (int i = 0; i < 300; i++)
    {
        Run(game, 1);
        low = Math.Min(low, game.A.Stretch);
        high = Math.Max(high, game.A.Stretch);
    }
    Check(high - low > .22f && high < 1 && low < .66f);
    var walker = Duet(4);
    float left = 0, right = 0;
    for (int tick = 0; tick < 69; tick++)
    {
        Run(walker, 1, new(Vector2.UnitX));
        left = Math.Min(left, walker.A.Stride);
        right = Math.Max(right, walker.A.Stride);
    }
    Check(left < -.55f && right > .55f);
    Run(walker, 120);
    Check(Math.Abs(walker.A.Stride) < .01f);
    var body = game.A.Body;
    Vector3 anchor = body[Part.LeftFoot].Position;
    Run(game, 10, new(Vector2.UnitX, Dash: true));
    float stretch = Vector3.Distance(body[Part.LeftFoot].Target, anchor);
    Check(stretch > .6f && body[Part.LeftFoot].Planted);
    Check(Vector3.Distance(body[Part.LeftFoot].Position, anchor) < .001f);
    Run(game, 15);
    Check(body[Part.LeftFoot].Peel > 0 && !body[Part.LeftFoot].Planted);
    Run(game, 225);
    Check(body.Supported && body[Part.LeftFoot].Peel == 0);

    game = Duet();
    Run(game, 46, new(Vector2.UnitX), new(-Vector2.UnitX));
    Check(Attachment(game) > .9f && game.A.Health == 100 && game.B.Health == 100);
    Run(game, 22, new(-Vector2.UnitX), new(Vector2.UnitX));
    Check(Attachment(game) > 0 && game.B.Position.X - game.A.Position.X > 2);
    float pull = 0;
    bool peeling = false;
    for (int i = 0; i < 48; i++)
    {
        Run(game, 1, new(-Vector2.UnitX), new(Vector2.UnitX));
        foreach (var link in game.Contacts.Active)
        {
            if (!link.Cross) continue;
            peeling |= link.Strength is > 0 and < 1;
            ref var patch = ref game.Contacts.Point(link.A);
            pull = Math.Max(pull, Vector3.Distance(patch.Target, patch.Position));
        }
    }
    Check(peeling && pull > .6f);
    Check(Attachment(game) == 0);
    // Each foot now loads at a different instant. Both fighters must
    // regain full control after separation even with unequal traction.
    Check(game.A.Velocity.X < -3.5f && game.B.Velocity.X > 3.5f);

    game = Duet();
    Run(game, 1, new(default, Grab: true));
    bool adhered = false, released = false, landed = false;
    float flat = 1;
    for (int i = 0; i < 170; i++)
    {
        Run(game, 1);
        var b = game.B;
        if (b.Height > .12f && b.Body.Supported) adhered = true;
        if (b.Height > 1.2f && !b.Body.Supported) released = true;
        if (b.Height == 0 && released) landed = true;
        if (landed)
        {
            Check(b.Height == 0 && b.Body[Part.Head].Position.Y > .35f);
            flat = Math.Min(flat, b.Stretch);
        }
    }
    Console.WriteLine($"[gel] Idle {low:F2} to {high:F2}, stuck {stretch:F2}, landing {flat:F2}, recovered {game.B.Stretch:F2}");
    Check(adhered && released && landed && flat < .39f);
    Check(game.B.Stretch > flat + .19f && game.B.Body.Supported);
}

static void Rounds()
{
    var game = Duet();
    game.B.Position = new(Arena.Size + .2f, 0);
    Run(game, 1);
    Check(game.Reason == Verdict.RingOut && game.A.Wins == 1 && game.B.Fallen);
    Run(game, 550);
    Check(game.Round == 2 && game.A.Health == 100 && game.B.Health == 100 && game.Phase == Phase.Fighting);
    game.B.Health = 1;
    game.B.Position = game.A.Position + new Vector2(1.45f, 0);
    ResetPose(game);
    Run(game, 4, new(default, true));
    Run(game, 360);
    Check(game.Reason == Verdict.Knockout && game.A.Wins == 2 && game.Phase == Phase.Result);
    using var hud = new Hud(game);
    hud.Press(Key.Enter);
    Check(game.Round == 1 && game.A.Wins == 0 && game.Phase == Phase.Ready);
    game = Duet();
    Run(game, 7000);
    Check(game.Radius < 2.7f && game.Phase == Phase.Fighting);
    Run(game, 210);
    Check(game.Reason == Verdict.Draw && game.Winner == null);
    game = Duet();
    game.A.Health = 35;
    Run(game, 7210);
    Check(game.Reason == Verdict.Time && game.Winner == game.B);
}

static void Bots()
{
    var one = new Arena();
    var two = new Arena();
    one.Start(Mode.Demo);
    two.Start(Mode.Demo);
    Run(one, 1200);
    for (int i = 0; i < 300; i++) two.Advance(4 * Arena.Step);
    Check(one.B.Position == two.B.Position && one.A.Health == two.A.Health);
    foreach (int level in new[] { 0, 1, 2 })
    {
        var game = new Arena { Difficulty = level };
        int redWins = 0;
        float elapsed = 0;
        int damage = 0, grabs = 0;
        game.Sound += cue => { if (cue is Cue.Smack or Cue.Slam) damage++; if (cue == Cue.Throw) grabs++; };
        for (int i = 0; i < 18; i++)
        {
            game.Start(Mode.Demo);
            var time = game.Clock;
            for (int tick = 0; tick < 120 * 240 && game.Phase != Phase.Result; tick++)
            {
                game.Advance(Arena.Step);
                if (tick % 60 == 0)
                {
                    Check(game.A.Stretch is >= .305f and <= 1.24f && game.B.Stretch is >= .305f and <= 1.24f);
                    Check(float.IsFinite(game.A.Position.Length() + game.B.Position.Length()));
                    for (Part id = 0; id < Part.Count; id++)
                    {
                        Check(Stable(game.A.Body[id]) && Stable(game.B.Body[id]));
                        static bool Stable(in GelPoint p) => float.IsFinite(p.Position.LengthSquared()) && p.Velocity.LengthSquared() < 626;
                    }
                }
            }
            elapsed += game.Clock - time;
            Check(game.Phase == Phase.Result && game.Winner?.Wins == 2);
            if (game.Winner == game.A) redWins++;
        }
        Console.WriteLine($"[bots] Level {level}, red wins {redWins}/18, average {elapsed / 18:F1}s, hits {damage}, grabs {grabs}");
        Check(damage > 18 && grabs > 0);
    }
}

static void Mix()
{
    using var audio = new ArenaAudio(false);
    var pcm = new float[4800];
    audio.Update(.01, true, true, false, false);
    audio.Mixer.Mix(pcm);
    Check(pcm.Max(Math.Abs) > .005f);
    foreach (Cue cue in Enum.GetValues<Cue>())
    {
        audio.Play(cue);
        audio.Update(.05, true, false, false, false);
        audio.Mixer.Mix(pcm);
        Check(pcm.All(float.IsFinite) && pcm.Max(Math.Abs) > .003f);
    }
    audio.Update(.05, false, true, true, false);
    audio.Mixer.Mix(pcm);
    Check(pcm.All(x => x == 0));
}
