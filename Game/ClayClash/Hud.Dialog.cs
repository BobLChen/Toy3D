using Silk.NET.Input;
using Toy3D.UI;

namespace ClayClash;

internal sealed partial class Hud
{
    private void Dialog(UiCanvas c)
    {
        _buttons.Clear();
        c.Panel(c.Bounds, Ink.WithAlpha(148), 0);
        bool result = game.Phase == Phase.Result;
        float height = Help ? 566 : 400;
        var box = new Box(X - 370, Y - height * .5f, 740, height);
        c.Shadow(box, Ink.WithAlpha(165), 37, 23, new(0, 17));
        c.Panel(box, Ink, 37);
        c.Panel(box.Inset(6, 6), Paper, 31);
        float y = box.Y;
        string title = Help ? "擂台规则" : result && game.Winner != null ? $"{Player(game.Winner)}  {Name(game.Winner)} 胜出！" : "暂停";
        Text(c, new(X - 340, y + 24, 680, 70), title, 41, Ink);
        if (Help)
        {
            Row(102, "打出擂台或耗尽对手体力。60 秒后比较剩余体力，先赢两局。");
            Row(145, "最后 15 秒擂台缩小，别被挤到边缘！");
            Row(198, "1P     WASD  移动      J  弹拳      K  抓摔      L  格挡      I  闪避", Red);
            Row(238, "2P    方向键  移动     1  弹拳      2  抓摔      3  格挡      5  闪避", new(19, 112, 191));
            Row(291, "轻点快拳，按住蓄力再松手。贴身抓摔可破格挡。");
            Row(331, "黄条是防御值，白条是闪避。命中前格挡能把对手弹开。");
            Row(371, "手柄    左摇杆移动    X 弹拳   Y 抓摔   B 格挡   A 闪避");
            Row(410, "F11 全屏      B 音乐      M 静音      Esc 暂停");
            Button(c, new(X - 137, box.Bottom - 93, 274, 60), "知道了", Key.Enter, "", Gold);
        }
        else
        {
            Row(103, $"{Name(game.A)}     {game.A.Wins}     :     {game.B.Wins}     {Name(game.B)}");
            Button(c, new(X - 218, y + 161, 436, 72), result ? "再战一场" : "继续对战", Key.Enter, "", Gold);
            Button(c, new(X - 304, y + 265, 286, 53), result ? "回到首页" : "重新比赛", result ? Key.Q : Key.R, result ? "Q" : "R", Red);
            Button(c, new(X + 18, y + 265, 286, 53), result ? "操作说明" : "回到首页", result ? Key.F1 : Key.Q, result ? "F1" : "Q", Blue);
            Row(330, "F1  玩法        B  音乐        M  静音", new(98, 95, 128));
        }

        void Row(float v, string msg, UiColor? col = null) =>
            Text(c, new(X - 349, y + v, 698, 36), msg, 20, col ?? Ink);
    }
}
