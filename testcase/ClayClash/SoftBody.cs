using System.Numerics;
using ClayClash;
using static ClayClash.Part;
using static Tests;

internal static class SoftBody
{
    internal static void ContactPairs()
    {
        var game = new Arena();
        var gel = game.Contacts;
        const int n = GelBody.Size;
        // Isolate two patches at a time. All 225 combinations must attach
        // at skin contact, never before it, with no duplicate constraints.
        for (int i = 0; i < 2 * n; i++)
            gel.Point(i).Position = new Vector3(3 * i, 1, 0);
        for (int i = 0; i < n; i++)
        for (int j = n; j < 2 * n; j++)
        {
            ref var p = ref gel.Point(i);
            ref var q = ref gel.Point(j);
            Vector3 previous = q.Position;
            float distance = GelBody.Radius((Part)i) + GelBody.Radius((Part)(j - n));
            q.Position = p.Position + Vector3.UnitY * (distance + .08f);
            gel.Detect(true);
            Check(gel.Active.IsEmpty);
            q.Position = p.Position + Vector3.UnitY * distance;
            gel.Detect(true);
            gel.Detect(true);
            Check(gel.Active.Length == 1 && gel.Active[0].A == i && gel.Active[0].B == j);
            q.Position = previous;
            gel.Reset();
        }

        // The same solver must accept all 15 independent joints at once.
        for (int i = 0; i < n; i++) gel.Point(n + i).Position = gel.Point(i).Position;
        gel.Detect(true);
        Check(gel.Active.Length == n);
        gel.Reset();
        var body = game.A.Body;
        body[LeftHand].Position = body[LeftElbow].Position;
        gel.Detect(false);
        Check(gel.Active.IsEmpty);
        body[LeftHand].Position = body[Head].Position;
        gel.Detect(false);
        Check(gel.Active.Length == 1 && !gel.Active[0].Cross);
        game.Start(Mode.Duo);
        Check(gel.Active.IsEmpty && body[LeftHand].Velocity == Vector3.Zero);
    }

    internal static void Resistance()
    {
        var game = new Arena();
        game.Start(Mode.Duo);
        for (int i = 0; i < 270; i++) game.Advance(Arena.Step);
        game.A.Position = new(-.645f, 0);
        game.B.Position = new(.645f, 0);
        game.Contacts.Reset();
        game.A.Body.Reset(game.A, game.B, game.Clock);
        game.B.Body.Reset(game.B, game.A, game.Clock);

        // Keep the rest pose fixed for a second, with no input or hit.
        // The palms should remain attached without refreshing a timer.
        for (int i = 0; i < 120; i++)
        {
            game.A.Velocity = game.B.Velocity = default;
            game.Contacts.Step(game);
            Check(game.Contacts.Active.ToArray().Any(link => link.Cross && link.Strength > .95f));
        }
        // Pull one root away. Isolate the impulse from the controllers
        // and mat friction so the two velocity changes must cancel.
        game.A.Position -= Vector2.UnitX;
        float resisted = 0;
        for (int i = 0; i < 16; i++)
        {
            game.A.Velocity = game.B.Velocity = default;
            game.Contacts.Step(game);
            resisted += game.A.Velocity.X;
            Check(game.A.Velocity == -game.B.Velocity);
        }
        Check(resisted > .1f);
    }

    internal static void Gait()
    {
        var game = new Arena();
        game.Start(Mode.Duo);
        int steps = 0;
        game.Sound += cue => { if (cue == Cue.Footstep) steps++; };
        for (int i = 0; i < 270; i++) game.Advance(Arena.Step);
        var body = game.A.Body;
        bool left = false, right = false;
        int supported = 0;
        float tip = 0, lag = 0, rebound = 0;
        for (int i = 0; i < 140; i++)
        {
            bool moving = i < 80;
            game.Advance(Arena.Step, moving ? new(Vector2.UnitY) : default);
            ref var l = ref body[LeftFoot];
            ref var r = ref body[RightFoot];
            float head = body[Head].Position.Z - game.A.Position.Y;
            if (moving)
            {
                if (l.Planted) Check(l.Position == l.Anchor);
                if (r.Planted) Check(r.Position == r.Anchor);
                if (body.Supported) supported++;
                left |= l.Planted && !r.Planted;
                right |= r.Planted && !l.Planted;
                lag = Math.Min(lag, head);
                tip = Math.Max(tip, Math.Abs(body[Head].Position.Z - body[Pelvis].Position.Z));
            }
            else rebound = Math.Max(rebound, head);
        }
        Check(left && right && supported > 55 && steps >= 2);
        Check(lag < -.26f && tip > .25f && rebound > .22f);
        Console.WriteLine($"[gait] Planted {supported}/80 ticks, head lag {lag:F2}, rebound {rebound:F2}");
    }

    internal static void Tug()
    {
        var game = new Arena();
        game.Start(Mode.Duo);
        for (int i = 0; i < 335; i++) game.Advance(Arena.Step);
        int peak = 0;
        bool outsideHands = false, partial = false;
        float reach = 0;
        int snaps = 0;
        game.Sound += cue => { if (cue == Cue.Peel) snaps++; };
        for (int i = 0; i < 148; i++)
        {
            Vector2 stick = i < 64 ? Vector2.UnitX : -Vector2.UnitX;
            game.Advance(Arena.Step, new(stick), new(-stick));
            int count = 0;
            foreach (var link in game.Contacts.Active)
            {
                if (!link.Cross) continue;
                count++;
                outsideHands |= (Part)link.A is not (LeftHand or RightHand);
            }
            peak = Math.Max(peak, count);
            partial |= i > 64 && count > 0 && count < peak;
            var body = game.A.Body;
            if (count > 0)
            {
                reach = Math.Max(reach, Vector3.Distance(body[LeftHand].Position, body[LeftShoulder].Position));
                reach = Math.Max(reach, Vector3.Distance(body[RightHand].Position, body[RightShoulder].Position));
            }
        }
        Console.WriteLine($"[tug] Peak {peak} bonds, arm span {reach:F2}, peel sounds {snaps}");
        Check(peak >= 2 && outsideHands && partial && snaps > 0);
        Check(reach > 1.04f && !game.Contacts.Active.ToArray().Any(b => b.Cross));
        Check(game.A.Health == 100 && game.B.Health == 100);
    }
}
