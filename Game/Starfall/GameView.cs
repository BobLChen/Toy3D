using System.Numerics;
using StbImageSharp;
using Toy3D.Core;
using Toy3D.Rendering;
using Toy3D.UI;

namespace Starfall;

internal sealed partial class GameView(Session session) : IDisposable
{
    private static UiColor White => new(247, 250, 255);
    private static UiColor Gold => new(255, 216, 143);
    private static UiColor Ice => new(177, 211, 255);
    private static UiColor Navy => new(8, 17, 50);
    private static UiColor Sky => new(96, 220, 248);
    private readonly UiCanvas _canvas = new(fonts: new FontAtlas(strong: Font("segoeuib.ttf"), mono: Font("simkai.ttf")));
    private readonly CanvasTexture _sky = LoadSky();
    private Game _game => session.Game;

    private static byte[] Font(string name)
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), name);
        return OperatingSystem.IsWindows() && File.Exists(path) && new FileInfo(path).Length < 32 * 1024 * 1024
            ? File.ReadAllBytes(path) : [];
    }

    private static CanvasTexture LoadSky()
    {
        using var source = typeof(GameView).Assembly.GetManifestResourceStream("Starfall.Observatory.png")
            ?? throw new FileNotFoundException("Missing observatory illustration.");
        var image = ImageResult.FromStream(source, ColorComponents.RedGreenBlueAlpha);
        return new(image.Width, image.Height, image.Data);
    }

    internal void Draw(SceneFrame frame, int w, int h)
    {
        var layout = Layout.Fit(w, h, session.Match?.Rival != null);
        session.Layout = layout;
        _canvas.Invalidate();
        var mesh = _canvas.Render(layout.Size, layout.Scale, Paint);
        frame.Overlays.Add(CanvasPlacement.Screen(new(w, h), layout.Size, Vector2.Zero, layout.Scale).Layer(mesh));
    }

    public void Dispose() => _canvas.Dispose();

    private void Paint(UiCanvas c)
    {
        session.Buttons.Clear();
        var layout = session.Layout;
        var b = layout.Board;
        Background(c, layout);
        Header(c, layout);
        Board(c, layout);
        Controls(c, layout);
        if (session.Notice.Length > 0 || session.Selecting || _game.Stuck && _game.Charged)
        {
            string text = session.Notice.Length > 0 ? session.Notice : session.Selecting
                ? session.Selected < 0 ? "选择第一格" : "选择第二格进行交换"
                : "棋盘已满，可以使用星能换位";
            float w = c.Measure(text, 17) + 52;
            var tip = new Box(b.Center.X - w / 2, b.Y - 64, w, 46);
            c.Panel(new(b.X, b.Y - 74, b.Width, 65), Navy, 17);
            c.Label(tip, text, 17, Gold, Face.Strong, TextAlign.Center);
        }
        else Goal(c, b);
        if (session.Modal is Popup.Lan or Popup.Join or Popup.Room or Popup.Leave) RoomDialog(c);
        else if (session.Modal != Popup.None) Dialog(c, session.Modal);
    }

    private void Background(UiCanvas c, Layout layout)
    {
        float w = c.Size.X, h = c.Size.Y;
        float scale = Math.Max(w / _sky.Width, h / _sky.Height);
        float bw = _sky.Width * scale, bh = _sky.Height * scale;
        c.Image(new((w - bw) * (layout.Compact ? .15f : .45f), (h - bh) * .22f, bw, bh), _sky);
        c.Gradient(new(0, 0, w, h * .46f), Navy.WithAlpha(100), Navy.WithAlpha(0), Vector2.UnitY, 0);
        c.Gradient(new(0, h * .73f, w, h * .27f), Navy.WithAlpha(0), new(2, 7, 27, 204), Vector2.UnitY, 0);
        if (layout.Compact) c.Panel(c.Bounds, Navy.WithAlpha(90), 0);
        for (int i = 0; i < 52; i++)
        {
            float x = w * Frac(.72f + .618034f * i);
            float y = h * (.025f + .438f * Frac(.7925f * i));
            float pulse = .5f + .5f * MathF.Sin(session.Time * (1.1f + .03f * i) + i * 8.71f);
            var color = (i % 3 == 0 ? Gold : White).WithAlpha((byte)(28 + 157 * pulse));
            if (i % 5 == 0) Spark(c, x, y, 1.5f + 3 * pulse, color);
            else c.Circle(x, y, .4f + pulse * .7f, color);
        }
        float drift = session.Time % 10;
        if (drift > 5 && drift < 6.1f)
        {
            float t = (drift - 5) / 1.1f;
            float x = w * (.49f - .22f * t), y = h * (.015f + t * .22f);
            for (int i = 0; i < 12; i++)
                c.Line(x + i * 7, y - 4 * i, x + 7 * (i + 1), y - 4 * (i + 1),
                    White.WithAlpha((byte)((200 - 16 * i) * MathF.Sin(t * MathF.PI))), 1.4f - i * .09f);
        }
        static float Frac(float x) => x - MathF.Floor(x);
    }

    private void Header(UiCanvas c, Layout layout)
    {
        float x = layout.Origin.X, y = layout.Origin.Y;
        bool small = layout.Compact;
        if (small && session.Match is { Rival: not null } duel)
        {
            CompactDuel(c, layout, duel);
            return;
        }
        float cx = x + (small ? 130 : 237);
        float cy = y + (small ? 56 : 104);
        float k = small ? .65f : 1;
        float star = cx - 93 * k;
        var color = new UiColor(255, 226, 157);
        c.Circle(star, cy, 29 * k, color, 1.6f);
        c.Circle(star, cy, 36 * k, Gold.WithAlpha(90), 1);
        Vector2 Ring(float a) => new(star + (48 * MathF.Cos(a) + 5 * MathF.Sin(a)) * k,
            cy + (11 * MathF.Sin(a) - 18 * MathF.Cos(a)) * k);
        var prev = Ring(0);
        for (int i = 1; i <= 48; i++)
        {
            var p = Ring(MathF.Tau * i / 48);
            c.Line(prev.X, prev.Y, p.X, p.Y, color, 1.6f);
            prev = p;
        }
        c.Circle(star, cy, 16 * k, new(9, 27, 77));
        Spark(c, star, cy, 25 * k, Gold);
        Spark(c, star + 24 * k, cy - 27 * k, 7 * k, White);
        c.Circle(star - 28 * k, cy + 22 * k, 3 * k, White);
        var title = new Box(cx - 41 * k, cy - 57 * k, 185 * k, 89 * k);
        c.Label(title, "星 屿", 68 * k, White, Face.Mono, TextAlign.Center);
        c.Label(new(title.X, cy + 21 * k, title.Width, 24 * k), "S T A R F A L L", 16 * k, Gold, Face.Strong, TextAlign.Center);

        float mid = x + (small ? 454 : 242);
        float sy = y + (small ? 22 : 174);
        float width = small ? 166 : 182;
        if (!small)
        {
            var stats = new Box(mid - width - 5, sy - 8, 2 * width + 10, 96);
            c.Shadow(stats, Navy.WithAlpha(118), 21, 13, new(0, 6));
            c.Gradient(stats, new(23, 52, 121, 205), new(11, 26, 70, 225), Vector2.UnitY, 21);
            c.Panel(stats, Ice.WithAlpha(78), 21, 1);
        }
        c.Line(mid, sy + 11, mid, sy + (small ? 64 : 72), Ice.WithAlpha(77));
        Score(mid - width / 2, "本局得分", _game.Current.Score, White);
        var rival = session.Match?.Rival;
        Score(mid + width / 2, rival != null ? "对手得分" : "最高分", rival?.Current.Score ?? _game.Best, Gold);
        if (rival != null)
        {
            var lead = new Box(mid, sy + 91, width, 26);
            c.Panel(lead, Navy.WithAlpha(192), 12);
            c.Label(lead, Difference(rival), 16, Sky, Face.Strong, TextAlign.Center);
            Opponent(c, new(mid - 180, y + 300, 360, 402), session.Match!);
        }
        if (session.Last is { } last && last.Points.Sign > 0 && session.Age < .74f)
        {
            float t = session.Age / .74f;
            string points = "+" + NumberText.Score(last.Points, false);
            var bonus = new Box(mid - width, sy + (small ? 78 : 91) - t * 16, width, 26);
            c.Panel(bonus, Navy.WithAlpha((byte)(185 * (1 - t))), 12);
            c.Label(bonus, points, 17, Gold.WithAlpha((byte)(255 * (1 - t))), Face.Strong, TextAlign.Center);
        }

        void Score(float center, string name, BigInteger score, UiColor ink)
        {
            var label = new Box(center - width / 2, sy, width, 25);
            c.Label(label, name, small ? 15 : 17, Ice, Face.Normal, TextAlign.Center);
            string number = NumberText.Score(score);
            float font = Math.Min(small ? 34 : 42, (width - 26) / c.Measure(number, 1, Face.Strong));
            c.Label(new(label.X, sy + 20, width, small ? 48 : 58), number, font, ink, Face.Strong, TextAlign.Center);
        }
    }

    private void Goal(UiCanvas c, Box b)
    {
        float x = b.X, y = b.Y - 42;
        Spark(c, x + 19, y, 12, Gold);
        if (_game.Current.Continued)
        {
            c.Label(new(x + 41, y - 20, 48, 40), "无尽", 18, Gold, Face.Strong);
            c.Line(x + 101, y - 11, x + 101, y + 11, Ice.WithAlpha(130));
            c.Label(new(x + 121, y - 20, 45, 40), "最高", 17, Ice);
            Number(x + 165, _game.Peak, White);
            c.Label(new(x + 280, y - 20, 45, 40), "目标", 17, Ice);
            Number(x + 324, _game.Target, Gold);
        }
        else
        {
            c.Label(new(x + 41, y - 20, 44, 40), "目标", 17, Ice);
            Number(x + 90, _game.Target, Gold);
            long peak = _game.Peak.GetBitLength() - 2;
            for (int i = 0; i < 10; i++)
            {
                var segment = new Box(x + 178 + 22 * i, y - 3.5f, 18, 7);
                if (i < peak) c.Gradient(segment, Gold, new(255, 175, 80), Vector2.UnitY, 4);
                else c.Panel(segment, new(113, 146, 217, 61), 4);
            }
        }
        float width = Math.Clamp(14 + c.Measure(NumberText.Tile(_game.Current.Next), 20, Face.Strong), 42, 95);
        float left = b.Right - 7 - width;
        c.Label(new(left - 95, y - 17, 78, 34), "下一颗", 17, Ice, Face.Normal, TextAlign.Right);
        Tile(c, new(left, y - 21, width, 42), _game.Current.Next, true);

        void Number(float start, BigInteger value, UiColor color)
        {
            string text = NumberText.Tile(value);
            float font = Math.Min(28, 97 / c.Measure(text, 1, Face.Strong));
            c.Label(new(start, y - 23, 98, 46), text, font, color, Face.Strong);
        }
    }

    private static void Spark(UiCanvas c, float x, float y, float r, UiColor ink)
    {
        float thick = Math.Max(.7f, .095f * r);
        c.Line(x, y - r, x, y + r, ink, thick);
        c.Line(x - r * .80f, y, x + r * .8f, y, ink, thick);
        if (r < 4) { c.Circle(x, y, .8f, ink); return; }
        for (int i = 1; i <= 6; i++)
        {
            float v = i / 7f;
            float length = r * (1 - v) * (1 - v);
            c.Line(x, y - length, x, y + length, ink, .45f * r * v);
            c.Line(x - .8f * length, y, x + .8f * length, y, ink, .56f * r * v);
        }
    }
}
