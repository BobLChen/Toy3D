using System.Net;
using System.Numerics;
using SkiaSharp;
using RuntimeProfiling;
using Starfall;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;
using static Tests;

internal static class GpuCases
{
    internal static void Run(string? preview)
    {
#if DEBUG
        int errors = Toy3D.Vulkan.VulkanContext.ValidationErrors;
#endif
        Render(preview);
#if DEBUG
        Check(Toy3D.Vulkan.VulkanContext.ValidationErrors == errors);
#endif
    }

    private static void Render(string? preview)
    {
        const int width = 1280, height = 800;
        using var world = new SceneWorld();
        world.Settings.Background = Vector4.UnitW;
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var device = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(device, width, height);
        Vector4[] Draw(GameView view)
        {
            frame.Build(world, (float)width / height);
            view.Draw(frame, width, height);
            var image = target.DrawScene(frame).ToArray();
            Check(image.All(p => float.IsFinite(p.LengthSquared()) && p.W == 1));
            return image;
        }

        void Save(string suffix, Vector4[] pixels, int w = width, int h = height)
        {
            if (preview == null) return;
            string path = suffix.Length == 0 ? preview :
                Path.Combine(Path.GetDirectoryName(Path.GetFullPath(preview))!, Path.GetFileNameWithoutExtension(preview) + "-" + suffix + ".png");
            using var bitmap = new SKBitmap(w, h);
            static byte Channel(float x) => (byte)Math.Round(Math.Clamp(x <= .0031308f ? 12.92f * x :
                1.055f * MathF.Pow(x, 1 / 2.4f) - .055f, 0, 1) * 255);
            bitmap.Pixels = Array.ConvertAll(pixels, p => new SKColor(Channel(p.X), Channel(p.Y), Channel(p.Z)));
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            png.SaveTo(stream);
        }

        foreach (int first in new[] { 1, 17, 57, 121, 249, 1017, 4089, 65529 })
        {
            var cells = Enumerable.Range(first, 16).Select(i => BigInteger.One << i).ToArray();
            var session = new Session(new Game(new Turn(cells, cells[^1] >> 10, 3, cells[^1] * 3, 50, 123, true)));
            using var view = new GameView(session);
            var image = Draw(view);
            for (int i = 0; i < cells.Length; ++i)
            {
                // Sample the type area only, excluding the border, sparkles and constellation.
                var center = session.Layout.Cell(i).Center;
                float darkest = 1, brightest = 0;
                for (int dy = -18; dy <= 8; ++dy)
                for (int dx = -53; dx <= 53; ++dx)
                {
                    var p = image[((int)center.Y + dy) * width + (int)center.X + dx];
                    float value = .21f * p.X + .72f * p.Y + .07f * p.Z;
                    darkest = Math.Min(darkest, value);
                    brightest = Math.Max(brightest, value);
                }
                Check(brightest - darkest > .18f, $"Low contrast on 2^{first + i} ({darkest:F2}..{brightest:F2})");
            }
        }

        var game = new Game(new Turn([2,0,0,2, 0,0,0,0, 0,0,0,0, 0,0,0,0], 2, 0, 0, 0, 123, false));
        using var input = new Session(game);
        using var board = new GameView(input);
        static int Changed(Vector4[] a, Vector4[] b) =>
            a.Zip(b, (x, y) => Vector4.DistanceSquared(x, y)).Count(v => v > .01f);
        var initial = Draw(board);
        input.Move(Direction.Right);
        input.Tick(.05f);
        var moving = Draw(board);
        Check(Changed(initial, moving) > 10000);
        input.Tick(.11f);
        var merging = Draw(board);
        Check(Changed(moving, merging) > 10000 && input.Strikes.Count == 1);
        var strike = input.Strikes.Single();
        input.Strikes.Clear();
        Check(Changed(merging, Draw(board)) > 800);
        input.Strikes.Add(strike);
        input.Tick(.6f);
        var settled = Draw(board);
        Check(Changed(merging, settled) > 1000 && game.Current.Score == 4);
        input.Activate(Button.Help);
        Check(Changed(settled, Draw(board)) > 100000);
        input.Activate(Button.Accept);
        Check(Changed(settled, Draw(board)) == 0);
        input.Activate(Button.Lan);
        var lan = Draw(board);
        Check(Changed(settled, lan) > 100000 && input.Buttons.Any(b => b.Action == Button.Host));
        input.Activate(Button.Join);
        Check(Changed(lan, Draw(board)) > 20000 && input.Buttons.Any(b => b.Action == Button.Code));
        DuelCases.Play(IPAddress.Loopback, player =>
        {
            using var view = new GameView(player);
            var live = Draw(view);
            Check(player.Buttons.Any(b => b.Action == Button.Leave) &&
                player.Buttons.All(b => b.Action is not (Button.New or Button.Undo)));
            Save("", live);
            Check(!player.Layout.Compact && player.Layout.Duel);
            const int w = 600, h = 880;
            using (var compact = new FloatRenderTarget(device, w, h))
            {
                frame.Build(world, (float)w / h);
                view.Draw(frame, w, h);
                var narrow = compact.DrawScene(frame).ToArray();
                Check(player.Layout.Compact && player.Layout.Duel && player.Layout.Board.Y > 300);
                Check(narrow.Take(w * 190).Count(p => p.X > .55f) > 2000, "Missing compact rival tiles");
                Check(player.Buttons.Any(b => b.Action == Button.Leave));
                Save("compact", narrow, w, h);
            }
            player.Activate(Button.Leave);
            Check(Changed(live, Draw(view)) > 100000);
            player.Activate(Button.Back);
        });
        if (preview != null)
        {
            var saved = new HashSet<string>();
            RoomCases.Workflow((label, session) =>
            {
                using var view = new GameView(session);
                var image = Draw(view);
                if (saved.Add(label)) Save(label, image);
            });
        }
    }
}
