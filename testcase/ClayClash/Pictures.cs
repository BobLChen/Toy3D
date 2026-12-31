using System.Numerics;
using ClayClash;
using Silk.NET.Input;
using SkiaSharp;
using Toy3D.Assets;
using Toy3D.Rendering;
using Toy3D.Testing;
using static Tests;

internal static class Pictures
{
    internal static void Run(string[] args)
    {
#if DEBUG
        int errors = RenderTestTarget.ValidationErrors;
#endif
        Render(args);
#if DEBUG
        Check(RenderTestTarget.ValidationErrors == errors);
#endif
    }

    private static void Render(string[] args)
    {
        int output = Array.IndexOf(args, "--screens");
        string? directory = output >= 0 ? args[output + 1] : null;
        const int w = 1440, h = 810;
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var device = RenderTestTarget.CreateDevice();
        using var target = new RenderTestTarget(device, w, h);
        using var stage = new StageView(assets);
        var game = new Arena();
        using var hud = new Hud(game);
        Vector4[] Draw(string name)
        {
            var camera = stage.Draw(frame, game, (float)w / h);
            hud.Draw(frame, camera, w, h);
            var pixels = target.DrawScene(frame).ToArray();
            Check(pixels.All(p => float.IsFinite(p.LengthSquared()) && p.W == 1));
            if (directory != null)
            {
                using var image = new SKBitmap(w, h);
                static byte Channel(float x) => (byte)Math.Round(Math.Clamp(x <= .0031308f ? 12.92f * x :
                    1.055f * MathF.Pow(x, 1 / 2.4f) - .055f, 0, 1) * 255);
                image.Pixels = Array.ConvertAll(pixels, p => new SKColor(Channel(p.X), Channel(p.Y), Channel(p.Z)));
                using var png = image.Encode(SKEncodedImageFormat.Png, 100);
                using var file = new FileStream(Path.Combine(directory, name + ".png"), FileMode.CreateNew);
                png.SaveTo(file);
            }
            return pixels;
        }
        static int Changed(Vector4[] a, Vector4[] b) =>
            a.Zip(b, (x, y) => Vector4.DistanceSquared(x, y)).Count(n => n > .04f);
        void Steps(int ticks, Pad a = default, Pad b = default)
        {
            for (int i = 0; i < ticks; ++i) game.Advance(Arena.Step, a, b);
        }
        Steps(32);
        var menu = Draw("Menu");
        Check(menu.Count(p => p.X > .52f && p.Z < .2f && p.Y < .21f) > 18000);
        Check(menu.Count(p => p.Z > .61f && p.X < .19f) > 18000);
        hud.Click(new(81, 51));
        Check(hud.Help && Changed(menu, Draw("Help")) > 100000);
        hud.Press(Key.Escape);
        hud.Draw(frame, stage.Draw(frame, game, (float)w / h), w, h);
        hud.Click(new(911, 664));
        Check(game.Mode == Mode.Duo);
        Steps(154);
        Draw("Countdown");
        Steps(180);
        Steps(49, new(Vector2.UnitX), new(-Vector2.UnitX));
        var idle = Draw("Duel");
        Steps(79, new(default, Punch: true));
        Check(Changed(idle, Draw("WindUp")) > 10000);
        Steps(13);
        Draw("Punch");
        Steps(12);
        var hit = Draw("Recoil");
        Steps(20);
        Check(Changed(hit, Draw("Bounce")) > 10000);
        game.Start(Mode.Duo);
        Steps(340);
        game.A.Position = new(-.74f, 0);
        game.B.Position = new(.74f, 0);
        Steps(22, new(default, Grab: true), new(default, Block: true));
        Check(game.B.Height > .1f && game.B.Tack > .2f);
        Draw("Peel");
        Steps(19, new(default, Grab: true), new(default, Block: true));
        Check(game.B.Action == Move.Held);
        Draw("Toss");
        Steps(45);
        Draw("Slam");
        Steps(24);
        float flat = game.B.Stretch;
        var puddle = Draw("Flatten");
        Steps(68);
        Check(flat < .45f && game.B.Stretch > flat + .17f);
        Check(Changed(puddle, Draw("Rise")) > 18000);
        hud.Press(Key.Escape);
        Draw("Paused");
        hud.Press(Key.Q);
        hud.Press(Key.Number1);
        Check(game.Mode == Mode.Solo);
        Steps(343);
        Draw("Solo");
        Steps(5500);
        Check(game.Phase == Phase.Result);
        Draw("Result");
        game.Start(Mode.Duo);
        Steps(350);
        Steps(16, new(-Vector2.UnitY, Dash: true), new(Vector2.UnitX, Dash: true));
        Check(game.A.Trail.Length() > 1 && game.B.Trail.Length() > 1);
        Draw("Drag");
        game.Start(Mode.Duo);
        Steps(335);
        Steps(64, new(Vector2.UnitX), new(-Vector2.UnitX));
        Steps(23, new(-Vector2.UnitX), new(Vector2.UnitX));
        Check(Math.Abs(game.Bond) > 0);
        Draw("Pull");
        Console.WriteLine($"[ClayClash] {device.DeviceName}, {device.Statistics.DrawCalls} draws, GPU {device.Statistics.GpuMilliseconds:F2} ms");
    }
}
