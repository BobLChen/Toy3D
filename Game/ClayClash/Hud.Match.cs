using System.Numerics;
using Silk.NET.Input;
using Toy3D.UI;

namespace ClayClash;

internal sealed partial class Hud
{
    private Vector2 At(Vector3 point)
    {
        var p = _camera.Project(point);
        return new(p.X * Size.X, p.Y * Size.Y);
    }
    private string Name(Fighter f) => f == game.A ? "红团" : "蓝团";
    private string Player(Fighter f) => game.Mode == Mode.Demo ? (f == game.A ? "CPU 1" : "CPU 2")
        : f == game.A ? "1P" : game.Mode == Mode.Duo ? "2P" : "CPU";

    private void Play(UiCanvas c)
    {
        Meter(c, game.A);
        Meter(c, game.B);
        var dial = new Box(X - 78, 19, 156, 107);
        c.Shadow(dial, Ink.WithAlpha(102), 31, 10, new(0, 5));
        c.Panel(dial, Ink, 31);
        c.Panel(dial.Inset(4, 4), Paper, 28, 2);
        Text(c, new(X - 73, 22, 146, 35), $"ROUND   {game.Round}", 17, Gold);
        Text(c, new(X - 75, 39, 150, 82), $"{(int)MathF.Ceiling(game.Seconds):00}", 55, game.Seconds <= 15 ? Red : White);
        if (game.Seconds <= 15 && game.Phase == Phase.Fighting)
            Sticker(c, new(X - 155, 135, 310, 48), "擂台缩小中", 24, Gold, 3);
        foreach (var hit in game.Effects) Burst(c, hit);
        if (game.Phase == Phase.Fighting)
        {
            Marker(c, game.A);
            Marker(c, game.B);
        }
        if (game.Phase == Phase.Ready)
        {
            string caption = game.PhaseTime < .72f ? "3" : game.PhaseTime < 1.43f ? "2" : "1";
            Sticker(c, new(X - 206, Y - 118, 412, 167), caption, 119, Gold, 8);
            Banner(c, "击出擂台或耗尽对手体力   ·   先赢两局");
        }
        else if (game.Phase == Phase.Fighting && game.PhaseTime < .52f && game.Effects.Count == 0)
            Sticker(c, new(X - 274, Y - 138, 548, 122), "开打！", 84, Gold, 7);
        else if (game.Phase == Phase.Break)
        {
            string reason = game.Reason switch
            {
                Verdict.RingOut => "出界！", Verdict.Knockout => "K.O.!", Verdict.Time => "时间到！", _ => "平局"
            };
            Sticker(c, new(X - 268, Y - 155, 536, 120), reason, 83, Gold, 7);
            Banner(c, game.Winner == null ? "平局，再战一回合" : $"{Player(game.Winner)}  {Name(game.Winner)} 拿下一局！");
        }

        float bottom = Size.Y - 66;
        Hint(c, new(X - 686, bottom, 546, 43), game.Mode == Mode.Demo ? "红团    ·    标准难度" : "1P     WASD  移动     J  弹拳     K  抓摔     L  格挡     I  闪避", Red);
        Hint(c, new(X + 140, bottom, 546, 43), game.Mode == Mode.Duo ?
            "2P    方向键  移动     1  弹拳     2  抓摔     3  格挡     5  闪避" :
            game.Mode == Mode.Solo ? $"人机   ·   {Levels[game.Difficulty]}        长按 J 蓄力，松开出拳" : $"演示中    ·    蓝团 {Levels[game.Difficulty]}难度", Blue);
        var pause = new Box(X - 105, bottom, 210, 43);
        c.Panel(pause, pause.Contains(Mouse) ? Gold : Paper, 22);
        Text(c, pause, "ESC   暂停   /   玩法", 17, Ink);
        _buttons.Add((pause, Key.Escape));
    }

    private void Meter(UiCanvas c, Fighter f)
    {
        bool left = f == game.A;
        float x = left ? X - 647 : X + 91;
        var box = new Box(x, 28, 556, 83);
        UiColor color = left ? Red : Blue;
        c.Shadow(box, Ink.WithAlpha(108), 26, 10, new(0, 5));
        c.Panel(box, Ink, 26);
        float ax = left ? x + 49 : x + 507;
        c.Circle(ax, 69, 45, Ink);
        c.Circle(ax, 69, 37, color);
        c.Circle(ax, 69, 33, Paper.WithAlpha(143), 2);
        Text(c, new(ax - 40, 46, 80, 46), Player(f), game.Mode == Mode.Demo ? 15 : 21, Ink);
        float bx = left ? x + 100 : x + 23;
        Text(c, new(left ? bx : bx + 362, 31, 71, 35), Name(f), 20, Paper);
        for (int i = 0; i < 2; ++i)
        {
            float px = left ? bx + 91 + i * 29 : bx + 342 - i * 29;
            c.Circle(px, 48, 10, f.Wins > i ? Gold : new(78, 71, 113));
            if (f.Wins > i) Spark(c, px, 48, 6, White);
        }
        Text(c, new(left ? bx + 362 : bx, 30, 71, 35), f.Health.ToString(), 22, White);
        c.Panel(new(bx, 66, 433, 21), new(73, 63, 104), 10);
        float width = 433 * f.Health * .01f;
        if (width > 0) c.Gradient(new(left ? bx + 433 - width : bx, 66, width, 21),
            f.Hurt > .8f ? White : color, left ? new(255, 159, 80) : new(81, 243, 225), Vector2.UnitX, 10);
        for (int i = 1; i < 10; i++) c.Panel(new(bx + i * 43.3f, 66, 2, 21), Ink.WithAlpha(92), 0);
        float guard = 300 * f.Stamina;
        var track = new Box(left ? bx : bx + 133, 94, 300, 6);
        c.Panel(track, new(73, 63, 104), 3);
        if (guard > 0) c.Panel(left ? track.Left(guard) : track.End(guard), f.GuardLock > 0 ? Red : Gold, 3);
        var dash = new Box(left ? bx + 312 : bx, 94, 121, 6);
        c.Panel(dash, new(73, 63, 104), 3);
        float ready = 121 * (1 - f.Cooldown / 1.12f);
        if (ready > 0) c.Panel(left ? dash.Left(ready) : dash.End(ready), f.Cooldown > 0 ? Blue : Paper, 3);
    }

    private void Marker(UiCanvas c, Fighter f)
    {
        if (f.Action is Move.Held or Move.Throw) return;
        var p = At(new(f.Position.X + f.Lean.X, f.Height + f.Top + .09f, f.Position.Y + f.Lean.Y));
        float x = p.X, y = Math.Max(153, p.Y - 43);
        if (p.Y < y + 28) x += (f.Index == 0 ? -1 : 1) * 103;
        else if (Math.Abs(game.A.Position.X - game.B.Position.X) < .74f) x += (f.Index == 0 ? -1 : 1) * 50;
        string label = f.GuardLock > 0 ? "破防" : f.Brace > 0 ? "格挡" : f.Charge > .8f ? "满力" : Player(f);
        var color = f.Index == 0 ? Red : Blue;
        var box = new Box(x - 35, y - 15, 70, 30);
        c.Panel(box, Ink, 12);
        Text(c, box, label, 16, f.Charge > .8f ? Gold : Paper);
        for (int i = 0; i < 8; i++) c.Line(x - 9 + i, y + 18 + i, x + 9 - i, y + 18 + i, color, 2);
        if (f.Charge > 0) c.Panel(new(x - 30, y + 12, 60 * f.Charge, 4), Gold, 2);
    }

    private static void Hint(UiCanvas c, Box box, string text, UiColor color)
    {
        c.Panel(box, Ink.WithAlpha(230), 22);
        c.Panel(box, color, 22, 2);
        Text(c, box, text, 17, Paper);
    }

    private void Banner(UiCanvas c, string message)
    {
        var box = new Box(X - 262, Y + 89, 524, 52);
        c.Panel(box, Ink, 26);
        Text(c, box, message, 21, Paper);
    }

    private void Droplets(UiCanvas c, Burst hit, float t)
    {
        bool landing = hit.Kind == Cue.Land;
        var tint = hit.Side == 0 ? new UiColor(247, 66, 26) : new UiColor(0, 184, 248);
        var edge = hit.Side == 0 ? new UiColor(179, 41, 18) : new UiColor(14, 98, 177);
        for (int i = 0; i < (landing ? 11 : 6); i++)
        {
            float a = i * 2.4f + hit.Start;
            float lift = 2.2f + i * 71 % 13 * .18f;
            var side = new Vector3(MathF.Cos(a), 0, MathF.Sin(a));
            float y = t * (lift - 10.6f * t);
            if (y < 0) continue;
            Vector3 point = hit.Point + side * (.46f + (3.3f + i % 3) * t) + Vector3.UnitY * y;
            var p = At(point);
            float r = (landing ? 8 : 6) * (.56f + .17f * (i % 4)) * Math.Min(1, 6 * y);
            if (r < .5f) continue;
            c.Circle(p.X, p.Y, r, edge.WithAlpha(191));
            c.Circle(p.X, p.Y - r * .15f, r * .87f, tint.WithAlpha(219));
            c.Circle(p.X - .23f * r, p.Y - r * .45f, r * .25f, White.WithAlpha(236));
        }
    }

    private void Burst(UiCanvas c, Burst burst)
    {
        float t = game.Clock - burst.Start;
        if (burst.Kind == Cue.Swing) return;
        bool confetti = burst.Kind == Cue.Win;
        if (!confetti && t > .46f) return;
        var origin = At(burst.Point);
        if (burst.Kind is Cue.Land or Cue.Dash)
        {
            Droplets(c, burst, t);
            return;
        }
        var ink = burst.Kind == Cue.Parry ? Blue : Gold;
        if (!confetti)
        {
            float a = 1 - t / .46f;
            c.Circle(origin.X, origin.Y, 22 + 114 * (1 - a), Paper.WithAlpha((byte)(a * 118)), 4 * a);
            if (t < .15f) Spark(c, origin.X, origin.Y, (1 - t / .15f) * 58, Paper);
        }
        for (int i = 0; i < (confetti ? 98 : 10); i++)
        {
            float angle = i * 2.4f, rate = 235 + (i * 149 % 231);
            var v = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            var p = origin + v * (27 + rate * t) + Vector2.UnitY * t * t * 144;
            float fade = 1 - t / (confetti ? 1.61f : .47f);
            UiColor col = (i % 4) switch { 0 => Paper, 1 => ink, 2 => Red, _ => Blue };
            if (confetti)
            {
                p = new(X + (i % 2 == 0 ? -1 : 1) * (655 - rate * t) + v.X * 273,
                    Size.Y * .66f - (900 + i % 7 * 72) * t + t * t * 757);
                var end = p + new Vector2(MathF.Cos(t * 9 + i), MathF.Sin(i + 8 * t)) * 13;
                c.Line(p.X, p.Y, end.X, end.Y, col.WithAlpha((byte)(244 * fade)), 7);
            }
            else if (i % 3 == 0) Spark(c, p.X, p.Y, 18 * fade, col);
            else c.Line(p.X, p.Y, p.X + 31 * fade * v.X, p.Y + 31 * fade * v.Y, i % 2 == 0 ? Paper : ink, 9 * fade);
        }
    }
}
