using System.Numerics;
using Toy3D.UI;

namespace Starfall;

internal sealed partial class GameView
{
    private string Difference(Game rival)
    {
        var lead = _game.Current.Score - rival.Current.Score;
        return lead.IsZero ? "比分持平" : (lead.Sign > 0 ? "领先 " : "落后 ") + NumberText.Score(BigInteger.Abs(lead)) + " 分";
    }

    private static void Opponent(UiCanvas c, Box panel, Duel duel)
    {
        var rival = duel.Rival!;
        ProgressPanel(c, panel);
        c.Label(new(panel.X + 22, panel.Y + 7, 134, 36), "对手棋盘", 18, White, Face.Strong);
        c.Label(new(panel.X + 145, panel.Y + 7, 193, 36),
            rival.Lost ? "已锁分" : $"{rival.Current.Moves} 步    ·    最高 {NumberText.Tile(rival.Peak)}",
            16, Gold, Face.Strong, TextAlign.Right);
        RivalGrid(c, new(panel.Center.X - 147, panel.Y + 48), 294, duel);
        Progress(c, new(panel.X + 20, panel.Bottom - 49, panel.Width - 40, 36), rival);
    }

    private void CompactDuel(UiCanvas c, Layout layout, Duel duel)
    {
        var rival = duel.Rival!;
        float x = layout.Origin.X + 30, y = layout.Origin.Y + 16;
        ProgressPanel(c, new(x, y, 600, 222));
        RivalGrid(c, new(x + 12, y + 12), 198, duel);
        float left = x + 229;
        c.Label(new(left, y + 9, 166, 33), "对手棋盘", 18, White, Face.Strong);
        c.Label(new(left + 144, y + 9, 208, 33), rival.Lost ? "已锁分" :
            $"{rival.Current.Moves} 步   ·   最高 {NumberText.Tile(rival.Peak)}", 16, Gold, Face.Strong, TextAlign.Right);
        Progress(c, new(left, y + 42, 350, 32), rival);
        c.Line(left, y + 82, left + 350, y + 82, Ice.WithAlpha(67));
        Column(left, "你的得分", _game.Current.Score, White);
        Column(left + 180, "对手得分", rival.Current.Score, Gold);
        c.Line(left + 175, y + 99, left + 175, y + 158, Ice.WithAlpha(95));
        var diff = new Box(left + 45, y + 174, 260, 32);
        c.Panel(diff, Navy.WithAlpha(163), 16);
        c.Label(diff, Difference(rival), 17, Sky, Face.Strong, TextAlign.Center);

        void Column(float px, string label, BigInteger value, UiColor ink)
        {
            c.Label(new(px, y + 92, 170, 28), label, 16, Ice, Face.Normal, TextAlign.Center);
            string score = NumberText.Score(value);
            float font = Math.Min(32, 158 / c.Measure(score, 1, Face.Strong));
            c.Label(new(px, y + 118, 170, 45), score, font, ink, Face.Strong, TextAlign.Center);
        }
    }

    private static void ProgressPanel(UiCanvas c, Box panel)
    {
        c.Shadow(panel, Navy.WithAlpha(140), 22, 12, new(0, 7));
        c.Gradient(panel, new(24, 52, 116, 241), new(7, 17, 53, 242), Vector2.UnitY, 22);
        c.Panel(panel, Ice.WithAlpha(130), 22, 1.5f);
    }

    private static void Progress(UiCanvas c, Box region, Game rival)
    {
        float x = region.X, y = region.Center.Y;
        c.Label(new(x, region.Y, 91, region.Height), $"目标 {NumberText.Tile(rival.Target)}", 14, Ice, Face.Normal);
        // The first ten segments track tile ranks up to 2048. In endless mode the
        // target doubles, so use the value left over after reserving the highest tile.
        long filled = rival.Peak.GetBitLength() - 2;
        if (rival.Current.Continued)
        {
            BigInteger total = 0;
            foreach (var cell in rival.Current.Cells) total += cell;
            filled = (long)BigInteger.Min(10, (total - rival.Peak) * 10 / rival.Peak);
        }
        float segment = (region.Width - 177) / 10;
        for (int i = 0; i < 10; i++)
            c.Panel(new(x + 90 + i * segment, y - 3, segment - 3, 6), i < filled ? Sky : Ice.WithAlpha(51), 3);
        c.Label(new(region.Right - 79, region.Y, 79, region.Height), $"星能 {rival.Current.Energy}/3",
            15, rival.Charged ? Gold : Ice, Face.Strong, TextAlign.Right);
    }

    private static void RivalGrid(UiCanvas c, Vector2 origin, float size, Duel duel)
    {
        float gap = size < 220 ? 4 : 6;
        float side = (size - 3 * gap) / 4;
        float age = duel.RivalAge;
        for (int i = 0; i < Game.Count; ++i)
        {
            var box = new Box(origin.X + i % 4 * (side + gap), origin.Y + i / 4 * (side + gap), side, side);
            var number = duel.Rival!.Current.Cells[i];
            if (number.IsZero) c.Panel(box, Navy, 9);
            else Tile(c, box, number, true);
            if (age < .55f && duel.RivalLast is { } turn && (turn.Spawn == i || turn.Merges.Contains(i) ||
                turn.Spawn < 0 && turn.Pieces.Any(p => p.To == i && p.From != p.To)))
            {
                var ink = i == turn.Spawn ? Sky : Gold;
                c.Panel(box.Inset(-1, -1), ink.WithAlpha((byte)(250 * (1 - age / .55f))), 11, 3);
            }
        }
    }

    private void RoomDialog(UiCanvas c)
    {
        session.Buttons.Clear();
        c.Panel(c.Bounds, new(2, 6, 25, 181), 0);
        if (session.Modal == Popup.Lan) { Lobby(c); return; }
        if (session.Modal == Popup.Room && session.Match is { Phase: Phase.Waiting or Phase.Pending or Phase.Ready } room)
        {
            Seats(c, room);
            return;
        }
        var box = RoomPanel(c, 566, 420);
        float x = box.X, y = box.Y, cx = box.Center.X;
        Spark(c, cx, y + 36, 15, Gold);
        c.Line(cx - 82, y + 36, cx - 28, y + 36, Gold.WithAlpha(146));
        c.Line(cx + 28, y + 36, cx + 82, y + 36, Gold.WithAlpha(146));
        void Text(float top, string text, float size, UiColor color)
        {
            var font = Math.Min(size, 508 / Math.Max(1, c.Measure(text, 1, Face.Strong)));
            c.Label(new(x + 20, y + top, 526, 48), text, font, color, Face.Strong, TextAlign.Center);
        }
        void Field(float top, string caption, string content, Button action, bool focus)
        {
            c.Label(new(x + 57, y + top, 105, 54), caption, 17, Ice, Face.Strong);
            var r = new Box(x + 162, y + top, 345, 54);
            c.Panel(r, Navy.WithAlpha(217), 12);
            c.Panel(r, focus ? Gold : Ice.WithAlpha(90), 12, 1.5f);
            if (focus && (int)(session.Time * 2) % 2 == 0) content += "|";
            c.Label(r.Inset(16, 0), content, 22, White, Face.Strong);
            session.Buttons.Add((r, action));
        }
        void Pair(string left, string right, Button a = Button.Back, Button b = Button.Accept)
        {
            Control(c, new(x + 53, y + 326, 219, 56), a, left);
            Control(c, new(x + 294, y + 326, 219, 56), b, right, gold: true);
        }
        void Single(string label, Button action = Button.Back) =>
            Control(c, new(cx - 118, y + 326, 236, 56), action, label, gold: true);
        void Hint(string text) => Text(259, session.Problem.Length == 0 ? text : session.Problem,
            16, session.Problem.Length == 0 ? Ice : new(255, 168, 146));

        if (session.Modal == Popup.Join)
        {
            Text(55, "加入房间", 29, White);
            Field(119, "房主地址", session.Address, Button.Address, !session.EditingCode);
            Field(193, "房间码", session.Code, Button.Code, session.EditingCode);
            Hint("输入 IPv4 地址和六位房间码，Tab 切换输入框");
            Pair("返回", "连接");
            return;
        }
        if (session.Modal == Popup.Leave)
        {
            Text(55, "确认认输？", 29, White);
            Text(157, "认输后，本场比赛将由对手获胜。", 19, Gold);
            Text(215, "确认期间倒计时仍在继续", 16, Ice);
            Pair("继续对战", "确认认输");
            return;
        }
        var duel = session.Match!;
        switch (duel.Phase)
        {
            case Phase.Connecting:
                Text(55, "正在连接", 29, White);
                Text(165, duel.Endpoint.Address.ToString(), 26, Gold);
                Single("取消");
                break;
            case Phase.Countdown:
                Text(55, "准备开始", 29, White);
                Text(175, Math.Max(1, duel.Seconds).ToString(), 84, Gold);
                Text(296, "方向键  /  WASD  /  鼠标拖动", 17, Ice);
                break;
            case Phase.Result:
                Text(55, duel.Message, 29, Gold);
                Text(138, $"你的得分      {NumberText.Score(duel.Local!.Current.Score)}", 25, White);
                Text(203, $"对手得分      {NumberText.Score(duel.Rival!.Current.Score)}", 25, Ice);
                Single("返回单人棋局", Button.Accept);
                break;
            case Phase.Error:
                Text(55, duel.Local != null ? "对战已中断" : duel.Host ? "房间已关闭" : "未能加入房间", 29, White);
                Text(158, duel.Message, 19, Gold);
                Text(224, duel.Local == null ? "返回大厅可重新选择房间" : "本局未计入单人进度", 16, Ice);
                Pair("返回大厅", "返回单人棋局");
                break;
        }
    }
}
