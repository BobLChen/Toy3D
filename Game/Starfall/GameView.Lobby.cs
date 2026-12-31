using System.Net;
using System.Numerics;
using Toy3D.UI;

namespace Starfall;

internal sealed partial class GameView
{
    private static Box RoomPanel(UiCanvas c, float width, float height)
    {
        var box = new Box((c.Size.X - width) / 2, (c.Size.Y - height) / 2, width, height);
        c.Shadow(box, new(1, 7, 27, 210), 27, 28, new(0, 18));
        c.Gradient(box, new(31, 60, 125), new(8, 17, 50), Vector2.UnitY, 28);
        c.Panel(box, Ice.WithAlpha(191), 28, 1.5f);
        c.Panel(box.Inset(6, 6), Ice.WithAlpha(50), 22, 1);
        return box;
    }

    private void Lobby(UiCanvas c)
    {
        var box = RoomPanel(c, 598, 570);
        float x = box.X, y = box.Y;
        Spark(c, x + 56, y + 55, 18, Gold);
        c.Label(new(x + 88, y + 29, 334, 50), "局域网大厅", 29, White, Face.Strong);
        c.Label(new(x + 42, y + 84, 508, 30), "双人竞分    ·    同一开局    ·    3 分钟    ·    可换位，不能撤销", 16, Ice);
        Control(c, new(box.Right - 76, y + 30, 40, 40), Button.Back, "×");
        c.Line(x + 42, y + 130, box.Right - 42, y + 130, Ice.WithAlpha(64));
        c.Label(new(x + 42, y + 140, 252, 36), $"可加入的房间   {session.RoomCount}", 18, White, Face.Strong);
        if (session.PageCount > 1)
        {
            Control(c, new(x + 424, y + 141, 34, 34), Button.Previous, "‹", session.Page > 0);
            c.Label(new(x + 459, y + 140, 62, 36), $"{session.Page + 1} / {session.PageCount}", 15, Ice, Face.Strong, TextAlign.Center);
            Control(c, new(x + 522, y + 141, 34, 34), Button.Next, "›", session.Page + 1 < session.PageCount);
        }
        else
        {
            c.Label(new(x + 330, y + 140, 226, 36), session.Discoverable ? "自动刷新中" : "自动发现不可用",
                15, session.Discoverable ? Sky : Gold, Face.Normal, TextAlign.Right);
        }

        if (session.RoomCount == 0)
        {
            var empty = new Box(x + 39, y + 187, 520, 191);
            c.Panel(empty, Navy.WithAlpha(124), 17);
            c.Panel(empty, Ice.WithAlpha(45), 17, 1);
            float cx = empty.Center.X, cy = empty.Y + 55;
            for (int i = 0; i < 2; i++)
            {
                float t = (session.Time * .55f + i * .5f) % 1;
                c.Circle(cx, cy, 15 + t * 26, Sky.WithAlpha((byte)(170 * (1 - t))), 1.5f);
            }
            Spark(c, cx, cy, 13, Gold);
            c.Label(new(x, y + 276, box.Width, 42), "暂时没有空房", 20, White, Face.Strong, TextAlign.Center);
            c.Label(new(x, y + 321, box.Width, 28), "创建房间等待对手，或使用地址和房间码加入", 16, Ice, Face.Normal, TextAlign.Center);
        }
        for (int row = 0; row < 3; row++)
        {
            var action = Button.Room1 + row;
            if (session.RoomAt(action) is not { } room) break;
            var item = new Box(x + 39, y + 187 + 66 * row, 520, 59);
            bool hover = item.Contains(session.Pointer);
            session.Buttons.Add((item, action));
            c.Panel(item, hover ? new(39, 73, 138) : Navy.WithAlpha(160), 13);
            c.Panel(item, hover ? Sky : Ice.WithAlpha(65), 13, 1);
            c.Circle(item.X + 21, item.Center.Y, 4, new(102, 236, 188));
            c.Label(new(item.X + 38, item.Y, 120, 59), $"房间 {room.Number}", 18, White, Face.Strong);
            c.Label(new(item.X + 156, item.Y, 160, 59), room.Address.ToString(), 16, Ice);
            c.Label(new(item.X + 331, item.Y, 60, 59), "1 / 2", 16, Ice, Face.Strong);
            var join = new Box(item.Right - 120, item.Y + 9, 109, 41);
            c.Panel(join, Sky.WithAlpha(40), 10);
            c.Label(join, "申请加入  ›", 16, Sky, Face.Strong, TextAlign.Center);
        }
        var address = new Box(x + 39, y + 395, 520, 43);
        c.Label(address.Inset(4, 0), $"本机   {session.LocalAddress}", 16, Ice);
        if (session.HasAdapters)
        {
            c.Label(address.Inset(4, 0), "切换网卡  ›", 16, Sky, Face.Strong, TextAlign.Right);
            session.Buttons.Add((address, Button.Cycle));
        }
        string hint = IPAddress.IsLoopback(session.LocalAddress) ? "当前开房地址仅供本机双开" : "只在可信局域网内开房，单人进度会保留";
        c.Label(new(x, y + 437, box.Width, 28), session.Problem.Length > 0 ? session.Problem : hint, 15,
            session.Problem.Length > 0 ? new(255, 177, 160) : Ice, Face.Normal, TextAlign.Center);
        Control(c, new(x + 39, y + 480, 246, 56), Button.Join, "手动加入");
        Control(c, new(x + 313, y + 480, 246, 56), Button.Host, "创建房间", gold: true);
    }

    private void Seats(UiCanvas c, Duel duel)
    {
        var box = RoomPanel(c, 580, 476);
        float x = box.X, y = box.Y, mid = box.Center.X;
        bool pending = duel.Phase == Phase.Pending, ready = duel.Phase == Phase.Ready;
        string title = ready ? "双方已就位" : pending ? duel.Host ? "有玩家申请加入" : "等待房主同意" : "等待对手加入";
        c.Label(new(x + 40, y + 24, 300, 42), $"房间 {duel.RoomNumber}", 19, Ice, Face.Strong);
        c.Label(new(x + 332, y + 24, 207, 42), ready ? "2 / 2 人" : "1 / 2 人", 17, ready ? Sky : Ice, Face.Strong, TextAlign.Right);
        c.Label(new(x, y + 66, box.Width, 51), title, 28, White, Face.Strong, TextAlign.Center);
        Seat(x + 41, "房主", true, duel.Host, true);
        Seat(x + 323, duel.Host ? "对手" : "挑战者", ready || pending, !duel.Host, ready);
        c.Label(new(mid - 29, y + 166, 58, 55), "VS", 18, Gold, Face.Strong, TextAlign.Center);

        if (ready)
        {
            Line(277, "3 分钟竞分    ·    棋盘实时同步", White, 19);
            Line(321, duel.Host ? "由你开始比赛，对手正在等待" : "请等待房主开始比赛", Ice);
        }
        else if (pending)
        {
            Line(277, duel.Host ? $"申请来自    {duel.PeerAddress}" : $"房主地址    {duel.Endpoint.Address}", White, 19);
            Line(321, $"申请剩余 {duel.RequestSeconds} 秒", Gold);
        }
        else
        {
            Line(275, session.Discoverable ? "对手可在大厅点房间申请加入" : "自动发现不可用，请让对手手动加入", Ice);
            Line(319, $"手动加入    {duel.Endpoint.Address}     ·     房间码  {duel.Code}", Gold, 18);
        }
        if (duel.Host && (pending || ready))
        {
            Control(c, new(x + 41, y + 382, 235, 55), pending ? Button.Decline : Button.Back, pending ? "拒绝" : "解散房间");
            Control(c, new(x + 304, y + 382, 235, 55), pending ? Button.Approve : Button.Accept,
                pending ? "同意加入" : "开始对战", gold: true);
        }
        else Control(c, new(mid - 119, y + 382, 238, 55), Button.Back, pending ? "取消申请" : duel.Host ? "解散房间" : "离开房间");

        void Line(float top, string text, UiColor color, float size = 17) =>
            c.Label(new(x, y + top, box.Width, 40), text, size, color, Face.Strong, TextAlign.Center);

        void Seat(float left, string role, bool present, bool self, bool seated)
        {
            var tile = new Box(left, y + 131, 216, 126);
            var ink = seated ? self ? Gold : Sky : Ice;
            c.Panel(tile, Navy.WithAlpha(157), 16);
            c.Panel(tile, ink.WithAlpha(seated ? (byte)136 : (byte)61), 16, 1);
            float px = tile.Center.X, py = tile.Y + 34;
            c.Circle(px, py, 20, ink.WithAlpha(29));
            if (present) Spark(c, px, py, 15, ink);
            else c.Circle(px, py, 10 + 5 * MathF.Sin(session.Time * 3), Ice.WithAlpha(165), 1.5f);
            string caption = self ? role + " · 你" : role;
            c.Label(new(left, tile.Y + 57, 216, 30), caption, 18, White, Face.Strong, TextAlign.Center);
            c.Label(new(left, tile.Y + 86, 216, 29), seated ? "已就位" : present ? "申请中" : "空位", 15, ink, Face.Normal, TextAlign.Center);
        }
    }
}
