using System.Numerics;
using Silk.NET.Input;
using Toy3D.Core;
using Toy3D.Core.Geometry;
using Toy3D.Rendering;
using Toy3D.UI;

namespace ClayClash;

internal sealed partial class Hud(Arena game) : IDisposable
{
    private static readonly UiColor Ink = new(29, 23, 63), Paper = new(255, 250, 228), White = new(255, 255, 255);
    private static readonly UiColor Red = new(255, 85, 74), Blue = new(39, 192, 249), Gold = new(255, 213, 68);
    private static readonly string[] Levels = ["轻松", "标准", "高手"];
    private readonly UiCanvas _canvas = new(fonts: new FontAtlas(strong: Font("ariblk.ttf"), fallback: Font("msyhbd.ttc")));
    private readonly List<(Box Bounds, Key Key)> _buttons = [];
    public Vector2 Size { get; private set; } = new(1440, 810);
    public Vector2 Mouse = new(-1);
    public bool Music { get; private set; } = true;
    public bool Muted { get; private set; }
    public bool Help { get; private set; }
    private CameraView _camera;
    private string _message = "";
    private float _remaining;
    private float X => Size.X * .5f;
    private float Y => Size.Y * .5f;

    private static byte[] Font(string name)
    {
        string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), name);
        return File.Exists(file) && new FileInfo(file).Length < 40 * 1024 * 1024 ? File.ReadAllBytes(file) : [];
    }

    internal bool Press(Key key)
    {
        if (key is Key.M or Key.B)
        {
            if (key == Key.M) Muted = !Muted;
            else Music = !Music;
            _message = Muted ? "已静音    M 恢复" : !Music ? "仅音效    B 开启音乐" : "音乐和音效已开启";
            _remaining = 1.45f;
            return true;
        }
        if (Help)
        {
            if (key is Key.Escape or Key.Enter or Key.F1) Help = false;
            return true;
        }
        if (key == Key.F1)
        {
            game.Pause(true);
            Help = true;
            return true;
        }
        if (game.Mode == Mode.Menu)
        {
            if (key is Key.Enter or Key.Number1 or Key.Keypad1) game.Start(Mode.Solo);
            if (key is Key.Number2 or Key.Keypad2) game.Start(Mode.Duo);
            if (key == Key.Tab) game.Difficulty = (game.Difficulty + 1) % Levels.Length;
            if (key == Key.Space) game.Start(Mode.Demo);
            return true;
        }
        if (game.Phase == Phase.Result || game.Paused)
        {
            if (key == Key.R || game.Phase == Phase.Result && key == Key.Enter) game.Start(game.Mode);
            else if (key == Key.Q || game.Phase == Phase.Result && key == Key.Escape) game.Start(Mode.Menu);
            else if (key is Key.Enter or Key.Escape) game.Pause(false);
            return true;
        }
        if (key == Key.Escape) { game.Pause(true); return true; }
        return false;
    }

    internal void Click(Vector2 p)
    {
        foreach (var button in _buttons)
            if (button.Bounds.Contains(p)) { Press(button.Key); return; }
    }

    internal void Advance(float dt) => _remaining = Math.Max(0, _remaining - dt);

    internal void Draw(SceneFrame frame, CameraView camera, int w, int h)
    {
        _camera = camera;
        float scale = MathF.Min(w / 1440f, h / 810f);
        Size = new(w / scale, h / scale);
        _canvas.Invalidate();
        var mesh = _canvas.Render(Size, scale, Paint);
        frame.Overlays.Add(CanvasPlacement.Screen(new(w, h), Size, Vector2.Zero, scale).Layer(mesh));
    }

    private void Paint(UiCanvas c)
    {
        _buttons.Clear();
        if (game.Mode == Mode.Menu) Menu(c);
        else Play(c);
        if (Help || game.Paused || game.Phase == Phase.Result) Dialog(c);
        if (_remaining > 0)
            Hint(c, new(X - 155, Y + 197, 310, 46), _message, Gold);
    }

    public void Dispose() => _canvas.Dispose();

    private static void Text(UiCanvas c, Box r, string text, float font, UiColor color, bool bold = true) =>
        c.Label(r, text, font, color, bold ? Face.Strong : Face.Normal, TextAlign.Center);

    private static void Spark(UiCanvas c, float x, float y, float r, UiColor color)
    {
        for (int i = 0; i < 10; i++)
        {
            float t = i / 10f;
            float h = .9f * r * (1 - t) * (1 - t);
            c.Line(x - t * r, y - h, x - t * r, y + h, color, .19f * r);
            c.Line(x + t * r, y - h, x + t * r, y + h, color, .19f * r);
        }
    }

    private static void Sticker(UiCanvas c, Box box, string text, float font, UiColor front, float edge)
    {
        void Outline(float radius, float y, UiColor color)
        {
            for (int i = 0; i < 16; i++)
            {
                float a = MathF.Tau * i / 16;
                Text(c, box with { X = box.X + MathF.Cos(a) * radius, Y = box.Y + MathF.Sin(a) * radius + y }, text, font, color);
            }
        }
        Outline(edge + 3, edge * .68f, Paper);
        Outline(edge, edge * .7f, Ink);
        Outline(edge, 0, Ink);
        Text(c, box, text, font, front);
    }

    private void Button(UiCanvas c, Box box, string caption, Key key, string letter, UiColor paint)
    {
        _buttons.Add((box, key));
        bool big = box.Height > 58;
        bool hover = box.Contains(Mouse);
        float curve = big ? 28 : 20;
        c.Shadow(box, Ink.WithAlpha(133), curve, 12, new(0, 8));
        c.Panel(box with { Y = box.Y + 5 }, Ink, curve);
        if (hover) box = box with { Y = box.Y - 4 };
        c.Panel(box, Ink, curve);
        c.Gradient(box.Inset(4, 4), hover ? White : paint, paint, Vector2.UnitY, curve - 4);
        c.Panel(box.Inset(7, 7), White.WithAlpha(125), curve - 7, 2);
        float left = 0;
        if (letter != "")
        {
            float side = big ? 39 : 28;
            float width = MathF.Max(side, letter.Length * 9 + 12);
            var chip = new Box(box.X + (big ? 24 : 13), box.Center.Y - side * .5f, width, side);
            c.Panel(chip, Ink, side * .32f);
            Text(c, chip, letter, big ? 22 : 15, White);
            left = width + (big ? 16 : 9);
        }
        Text(c, new(box.X + left, box.Y, box.Width - left - 7, box.Height), caption, big ? 29 : 18, Ink);
    }

    private void Menu(UiCanvas c)
    {
        float y = Y - 405;
        float jump = 3 * MathF.Sin(game.Clock * 3);
        Sticker(c, new(X - 350, y + 9 + jump, 700, 119), "软团擂台", 93, Gold, 8);
        var badge = new Box(X - 144, y + 128 + jump, 288, 36);
        c.Panel(badge, Ink, 18);
        Text(c, badge, "C L A Y   C L A S H", 21, Paper);
        Spark(c, X - 244, y + 75, 24, Gold);
        Spark(c, X + 244, y + 75, 24, Gold);
        Button(c, new(27, 26, 150, 48), "玩法", Key.F1, "F1", Paper);
        Button(c, new(Size.X - 198, 26, 171, 48), Muted ? "已静音" : Music ? "音乐开" : "音乐关", Muted ? Key.M : Key.B, Muted ? "M" : "B", Paper);
        Sticker(c, new(X - 99, Y - 34, 198, 96), "VS", 61, Paper, 6);
        Button(c, new(X - 335, Y + 211, 320, 83), "单人挑战", Key.Number1, "1", new(255, 126, 101));
        Button(c, new(X + 15, Y + 211, 320, 83), "双人对战", Key.Number2, "2", new(86, 219, 255));
        Button(c, new(X - 292, Y + 317, 278, 49), "人机难度   " + Levels[game.Difficulty] + "  ›", Key.Tab, "Tab", Paper);
        Button(c, new(X + 14, Y + 317, 278, 49), "观看演示  ›", Key.Space, "Space", Paper);
    }
}
