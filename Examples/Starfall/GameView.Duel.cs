using System.Net;
using System.Numerics;
using Toy3D.UI;

namespace Starfall;

internal sealed partial class GameView
{
    private static void Opponent(UiCanvas c, Box panel, Game rival)
    {
        c.Shadow(panel, Navy.WithAlpha(130), 22, 12, new(0, 7));
        c.Gradient(panel, new(24, 52, 116, 237), new(7, 17, 53, 236), Vector2.UnitY, 22);
        c.Panel(panel, Ice.WithAlpha(120), 22, 1.5f);
        c.Label(new(panel.X + 19, panel.Y + 7, 134, 41), "对手棋盘", 17, White, Face.Strong);
        c.Label(new(panel.X + 146, panel.Y + 7, 165, 41), rival.Lost ? "已锁分" : $"最高  {NumberText.Tile(rival.Peak)}",
            16, Gold, Face.Strong, TextAlign.Right);
        for (int i = 0; i < Game.Count; ++i)
        {
            var box = new Box(panel.X + 15 + i % 4 * 77, panel.Y + 54 + i / 4 * 77, 71, 71);
            var number = rival.Current.Cells[i];
            if (number.IsZero) c.Panel(box, Navy, 9);
            else Tile(c, box, number, true);
        }
    }

    private void RoomDialog(UiCanvas c)
    {
        session.Buttons.Clear();
        c.Panel(c.Bounds, new(2, 6, 25, 181), 0);
        var box = new Box((c.Size.X - 566) / 2, (c.Size.Y - 420) / 2, 566, 420);
        float x = box.X, y = box.Y, cx = box.Center.X;
        c.Shadow(box, new(1, 7, 27, 210), 27, 28, new(0, 18));
        c.Gradient(box, new(31, 60, 125), new(8, 17, 50), Vector2.UnitY, 28);
        c.Panel(box, Ice.WithAlpha(191), 28, 1.5f);
        c.Panel(box.Inset(6, 6), Ice.WithAlpha(50), 22, 1);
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

        if (session.Modal == Popup.Lan)
        {
            Text(55, "局域网对战", 29, White);
            Text(113, "双人竞分    ·    同一开局    ·    3 分钟", 20, Gold);
            Text(158, "可使用星能换位，不能撤销。无路可走时锁定得分。", 16, Ice);
            var address = new Box(x + 62, y + 214, 442, 44);
            c.Panel(address, Navy.WithAlpha(170), 11);
            c.Label(address.Inset(17, 0), $"本机   {session.LocalAddress}", 17, White, Face.Strong);
            if (session.HasAdapters)
            {
                c.Label(address.Inset(17, 0), "切换网卡  ›", 16, Sky, Face.Strong, TextAlign.Right);
                session.Buttons.Add((address, Button.Cycle));
            }
            Hint(IPAddress.IsLoopback(session.LocalAddress) ? "此地址仅限本机双开对战" : "仅在可信局域网内使用，原单人棋局将保留");
            Pair("加入房间", "创建房间", Button.Join, Button.Host);
            Control(c, new(box.Right - 62, y + 22, 39, 39), Button.Back, "×");
            return;
        }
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
            case Phase.Waiting:
                Text(55, "等待对手加入", 29, White);
                Text(116, $"房主地址    {duel.Endpoint.Address}", 21, Ice);
                Text(171, $"{duel.Code / 1000:D3}  {duel.Code % 1000:D3}", 40, Gold);
                Hint("请对手在「加入房间」输入上述地址和六位房间码");
                Single("取消房间");
                break;
            case Phase.Connecting:
                Text(55, "正在连接", 29, White);
                Text(165, duel.Endpoint.Address.ToString(), 26, Gold);
                Single("取消");
                break;
            case Phase.Ready:
                Text(55, "对手已就位", 29, White);
                Text(148, "3 分钟内，得分高的一方获胜", 21, Gold);
                Text(205, duel.Host ? "按回车开始倒计时" : "等待房主开始对战", 17, Ice);
                if (duel.Host) Pair("离开房间", "开始对战");
                else Single("离开房间");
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
                Text(55, "对战已中断", 29, White);
                Text(158, duel.Message, 19, Gold);
                Text(224, $"请确认两台设备可通过 TCP {Duel.Port} 通信", 16, Ice);
                Single("返回单人棋局", Button.Accept);
                break;
        }
    }
}
