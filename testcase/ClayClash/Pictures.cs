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
        // Both menu fighters must read as people. Sample broad areas at
        // face, arm, torso and shin height, including a gap between the legs.
        CheckSilhouette(menu, w, 442, true);
        CheckSilhouette(menu, w, 992, false);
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
        game.Contacts.Reset();
        game.A.Body.Reset(game.A, game.B, game.Clock);
        game.B.Body.Reset(game.B, game.A, game.Clock);
        Steps(22, new(default, Grab: true), new(default, Block: true));
        Check(game.B.Height > .1f && (game.B.Body[Part.LeftFoot].Peel > 0 || game.B.Body[Part.RightFoot].Peel > 0));
        Draw("Peel");
        Steps(19, new(default, Grab: true), new(default, Block: true));
        Check(game.B.Action == Move.Held);
        Draw("Toss");
        Steps(45);
        Draw("Slam");
        Steps(24);
        float flat = game.B.Stretch;
        var grounded = Draw("Flatten");
        Steps(68);
        Check(flat < .45f && game.B.Stretch > flat + .17f);
        Check(Changed(grounded, Draw("Rise")) > 18000);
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
        static bool Peeling(GelBody body) => body[Part.LeftFoot].Peel > 0 || body[Part.RightFoot].Peel > 0;
        for (int i = 0; i < 25 && !(Peeling(game.A.Body) && Peeling(game.B.Body)); i++)
            Steps(1, new(-Vector2.UnitY, Dash: true), new(Vector2.UnitX, Dash: true));
        Check(Peeling(game.A.Body) && Peeling(game.B.Body));
        Steps(4);
        Draw("Drag");
        game.Start(Mode.Duo);
        Steps(335);
        Steps(64, new(Vector2.UnitX), new(-Vector2.UnitX));
        Steps(23, new(-Vector2.UnitX), new(Vector2.UnitX));
        Check(game.Contacts.Active.ToArray().Any(b => b.Cross));
        Draw("Pull");
        Steps(21, new(-Vector2.UnitX), new(Vector2.UnitX));
        var stretched = Draw("Stretch");
        // Identical solved bodies with the bonds removed isolate the actual
        // visible strands from changes due to animation, camera or HUD.
        game.Contacts.Reset();
        Check(Changed(stretched, Draw("Detached")) > 80);
        Console.WriteLine($"[ClayClash] {device.DeviceName}, {device.Statistics.DrawCalls} draws, GPU {device.Statistics.GpuMilliseconds:F2} ms");
    }

    private static void CheckSilhouette(Vector4[] pixels, int width, int center, bool red)
    {
        // Coordinates refer to the 1440 x 810 opening pose above. Ignore
        // narrow highlights, antialiasing and the dark shadows on the mat.
        float Coverage(int offset, int y)
        {
            int n = 0;
            for (int v = y - 8; v < y + 8; v++)
            for (int u = center + offset - 12; u < center + offset + 12; u++)
            {
                var p = pixels[v * width + u];
                if (red ? p.X > .28f && p.X > 2.4f * p.Y && p.X > 2 * p.Z
                    : p.Z > .35f && p.Z > 2.3f * p.X && p.Y > .134f && p.Y > 1.7f * p.X) n++;
            }
            return n / (24f * 16);
        }
        Check(Coverage(0, 268) > .38f && Coverage(0, 420) > .55f);
        Check(Coverage(-127, 420) > .32f && Coverage(127, 420) > .32f);
        Check(Coverage(-64, 522) > .45f && Coverage(64, 522) > .45f);
        Check(Coverage(0, 522) < .12f);
    }
}
