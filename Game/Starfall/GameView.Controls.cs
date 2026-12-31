using System.Numerics;
using Toy3D.UI;

namespace Starfall;

internal sealed partial class GameView
{
    private void Controls(UiCanvas c, Layout layout)
    {
        var board = layout.Board;
        float x = board.X, y = board.Bottom + 23;
        var match = layout.Duel ? session.Match : null;
        if (match == null) Control(c, new(x, y, 150, 56), Button.Undo, "撤销", _game.CanUndo);
        else
        {
            var time = new Box(x, y, 150, 56);
            c.Panel(time, Navy.WithAlpha(227), 16);
            c.Panel(time, Ice.WithAlpha(135), 16, 1);
            int sec = match.Phase == Phase.Countdown ? Duel.Duration : match.Seconds;
            c.Label(time, $"{sec / 60:00}:{sec % 60:00}", 26, sec <= 15 ? new(255, 155, 133) : Gold,
                Face.Strong, TextAlign.Center);
        }
        Control(c, new(x + 164, y, 272, 56), Button.Swap, session.Selecting ? "取消换位" : "星能换位", true,
            _game.Charged);
        if (match == null) Control(c, new(x + 450, y, 150, 56), Button.New, "新一局");
        else Control(c, new(x + 450, y, 150, 56), Button.Leave, "认输");
        float left = layout.Origin.X + (layout.Compact ? 75 : 41);
        float top = layout.Compact ? y + 84 : y + 4;
        Control(c, new(left, top, 48, 48), Button.Sound, "");
        Control(c, new(left + 59, top, 48, 48), Button.Music, "");
        Control(c, new(left + 118, top, 48, 48), Button.Help, "");
        var hint = new Box(left + 182, top, layout.Compact ? 328 : 220, 48);
        if (match == null) Control(c, hint, Button.Lan, "局域网对战");
        else
        {
            c.Panel(hint, Navy.WithAlpha(211), 24);
            c.Panel(hint, Ice.WithAlpha(80), 24, 1);
            string status = match.Phase switch
            {
                Phase.Countdown => "双人竞分  ·  倒计时",
                Phase.Result => "对战结束",
                Phase.Error => "对战中断",
                _ when _game.Lost => "已锁分，等待对手",
                _ when match.Rival?.Lost == true => "对手已锁分",
                _ => "双人竞分  ·  对战中"
            };
            c.Label(hint, status, 17, Sky, Face.Strong, TextAlign.Center);
        }
    }

    private void Control(UiCanvas c, Box box, Button action, string label, bool enabled = true, bool gold = false)
    {
        bool hover = enabled && box.Contains(session.Pointer);
        session.Buttons.Add((box, action));
        float radius = label.Length == 0 ? 24 : 16;
        var top = gold ? new UiColor(255, 232, 163) : hover ? new(74, 108, 174) : new(39, 65, 126);
        var bottom = gold ? new UiColor(255, 177, 74) : new(13, 28, 76);
        if (!enabled) { top = new(27, 43, 85); bottom = new(15, 24, 56); }
        var edge = gold ? White : hover ? Sky : new UiColor(123, 159, 222, 157);
        var ink = gold ? Navy : enabled ? White : new(142, 160, 194);
        c.Shadow(box, Navy.WithAlpha(135), radius, 7, new(0, 4));
        c.Gradient(box, top, bottom, Vector2.UnitY, radius);
        c.Panel(box, edge, radius, 1.3f);
        if (hover) c.Panel(box.Inset(3, 3), White.WithAlpha(29), radius - 3);
        float y = box.Center.Y;
        float x = box.Center.X;
        if (action == Button.Help)
        {
            c.Label(box, "?", 26, White, Face.Strong, TextAlign.Center);
            return;
        }
        if (action == Button.Lan)
        {
            float px = x - 72;
            c.Circle(px - 6, y - 5, 4, Ice);
            c.Circle(px + 6, y - 5, 4, Ice);
            c.Panel(new(px - 13, y + 1, 12, 8), Ice, 4);
            c.Panel(new(px + 1, y + 1, 12, 8), Ice, 4);
            c.Label(new(x - 46, box.Y, 108, box.Height), label, 17, White, Face.Strong);
            c.Panel(new(x + 52, y - 12, 25, 24), Ice.WithAlpha(55), 6);
            c.Label(new(x + 52, y - 12, 25, 24), "L", 14, Sky, Face.Strong, TextAlign.Center);
            return;
        }
        if (action == Button.Music)
        {
            var tint = session.Solo.MusicMuted || session.Solo.Muted ? Ice.WithAlpha(164) : White;
            c.Line(x - 5, y + 7, x - 5, y - 6, tint, 2);
            c.Line(x + 8, y + 4, x + 8, y - 9, tint, 2);
            c.Line(x - 5, y - 6, x + 8, y - 9, tint, 4);
            c.Circle(x - 8, y + 7, 4, tint);
            c.Circle(x + 5, y + 4, 4, tint);
            if (session.Solo.MusicMuted || session.Solo.Muted)
            {
                c.Line(x - 12, y - 12, x + 12, y + 12, Navy, 5);
                c.Line(x - 12, y - 12, x + 12, y + 12, White, 2);
            }
            return;
        }
        if (action == Button.Sound)
        {
            c.Panel(new(x - 11, y - 4, 6, 8), ink, 1);
            for (int j = 0; j <= 6; ++j)
                c.Line(x - 6 + j, y - 3 - j, x - 6 + j, y + 3 + j, ink, 1.6f);
            if (!session.Solo.Muted)
            {
                Arc(c, x - 1, y, 7, -.71f, .71f, ink);
                Arc(c, x - 1, y, 12, -.71f, .71f, ink);
            }
            else
            {
                c.Line(x + 5, y - 4, x + 12, y + 4, ink, 2);
                c.Line(x + 5, y + 4, x + 12, y - 4, ink, 2);
            }
            return;
        }
        if (action == Button.Swap)
        {
            x -= 94;
            for (int i = -1; i <= 1; i += 2)
            {
                c.Line(x - 10, y - 4 * i, x + 10, y - 4 * i, ink, 2.2f);
                c.Line(x + 10 * i, y - 4 * i, x + 4 * i, y - 10 * i, ink, 2.2f);
            }
            c.Label(new(x + 25, box.Y, 87, box.Height), label, 18, ink, Face.Strong);
            for (int i = 0; i < Game.Capacity; ++i)
            {
                bool filled = _game.Current.Energy > i;
                float px = x + 128 + 25 * i;
                var color = !filled ? Ice.WithAlpha(90) : gold ? Navy : Gold;
                c.Line(px, y - 9, px + 7, y, color, 1.7f);
                c.Line(px + 7, y, px, y + 9, color, 1.7f);
                c.Line(px, y + 9, px - 7, y, color, 1.7f);
                c.Line(px - 7, y, px, y - 9, color, 1.7f);
                if (filled) Spark(c, px, y, 5, color);
            }
            return;
        }
        if (action is Button.New or Button.Undo)
        {
            bool undo = action == Button.Undo;
            x -= undo ? 30 : 39;
            if (undo)
            {
                c.Line(x - 10, y - 4, x + 3, y - 4, ink, 2.4f);
                Arc(c, x + 3, y + 3, 7, -MathF.PI / 2, MathF.PI / 2, ink);
                c.Line(x + 3, y + 10, x - 5, y + 10, ink, 2.4f);
                c.Line(x - 10, y - 4, x - 4, y - 10, ink, 2.4f);
                c.Line(x - 10, y - 4, x - 4, y + 2, ink, 2.4f);
            }
            else
            {
                Arc(c, x, y, 10, -2.75f, 2.49f, ink);
                c.Line(x - 9, y - 4, x - 9, y - 11, ink, 2.2f);
                c.Line(x - 9, y - 4, x - 2, y - 4, ink, 2.2f);
            }
            c.Label(new(x + 22, box.Y, 102, box.Height), label, 18, ink, Face.Strong);
        }
        else c.Label(box, label, 18, ink, Face.Strong, TextAlign.Center);
    }

    private static void Arc(UiCanvas c, float x, float y, float r, float a, float b, UiColor color)
    {
        var previous = new Vector2(x + MathF.Cos(a) * r, y + MathF.Sin(a) * r);
        for (int i = 1; i <= 20; ++i)
        {
            float angle = float.Lerp(a, b, i / 20f);
            var p = new Vector2(x + MathF.Cos(angle) * r, y + MathF.Sin(angle) * r);
            c.Line(previous.X, previous.Y, p.X, p.Y, color, 2);
            previous = p;
        }
    }

    private void Dialog(UiCanvas c, Popup popup)
    {
        session.Buttons.Clear();
        c.Panel(c.Bounds, new(2, 6, 25, 172), 0);
        float h = popup == Popup.Help ? 474 : 318;
        var panel = new Box((c.Size.X - 540) / 2, (c.Size.Y - h) / 2, 540, h);
        float x = panel.X, y = panel.Y, cx = panel.Center.X;
        c.Shadow(panel, new(1, 7, 27, 200), 28, 27, new(0, 17));
        c.Gradient(panel, new(32, 59, 124), new(8, 17, 50), Vector2.UnitY, 28);
        c.Panel(panel, Gold.WithAlpha(202), 28, 1.4f);
        c.Panel(panel.Inset(6, 6), Ice.WithAlpha(51), 22, 1);
        Spark(c, cx, y + 42, 18, Gold);
        c.Line(cx - 87, y + 42, cx - 32, y + 42, Gold.WithAlpha(120));
        c.Line(cx + 32, y + 42, cx + 87, y + 42, Gold.WithAlpha(120));
        string title = popup switch
        {
            Popup.Restart => "开启新一局？",
            Popup.Loss => "没有可移动的星石",
            Popup.Win => "星屿点亮了！",
            _ => "星屿玩法"
        };
        c.Label(new(x, y + 65, 540, 52), title, 30, White, Face.Strong, TextAlign.Center);
        float bottom = panel.Bottom - 88;
        if (popup == Popup.Help)
        {
            Row(134, "移动", "方向键、WASD 或在棋盘上拖动");
            Row(177, "合并", "相同数字相撞翻倍，合成 2048 可进入无尽");
            Row(220, "星能", "一手合并多组，每多一组获得一点星能");
            Row(263, "换位", "集满三点按空格，依次点击两格交换");
            Row(306, "快捷键", "Z 撤销   R 重开   M 声音   B 音乐   F11 全屏");
            Control(c, new(cx - 114, bottom, 228, 54), Button.Accept, "回到棋盘", gold: true);
            return;
        }
        string message = popup == Popup.Restart ? "当前棋局会被替换，最高分仍会保留。" :
            $"得分  {NumberText.Score(_game.Current.Score)}      最高星石  {NumberText.Tile(_game.Peak)}      步数  {NumberText.Score(_game.Current.Moves)}";
        float font = Math.Min(18, 478 / c.Measure(message, 1));
        c.Label(new(x, y + 128, 540, 48), message, font, Ice, Face.Normal, TextAlign.Center);
        if (popup == Popup.Win)
            c.Label(new(x, y + 172, 540, 32), "进入无尽后，目标和新星石会随最高数字提升", 16, Gold, Face.Normal, TextAlign.Center);
        if (popup == Popup.Loss)
            Control(c, new(x + 46, bottom, 210, 54), Button.Undo, "撤销", _game.CanUndo);
        else Control(c, new(x + 46, bottom, 210, 54), popup == Popup.Win ? Button.New : Button.Back,
            popup == Popup.Win ? "新一局" : "取消");
        Control(c, new(x + 277, bottom, 217, 54), Button.Accept, popup == Popup.Win ? "进入无尽" : "开始新局", gold: true);

        void Row(float top, string key, string text)
        {
            c.Label(new(x + 48, y + top, 85, 40), key, 17, Gold, Face.Strong);
            c.Label(new(x + 136, y + top, 378, 40), text, 17, White);
        }
    }
}
