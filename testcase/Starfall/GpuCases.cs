using System.Numerics;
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
    internal static void Run()
    {
#if DEBUG
        int errors = Toy3D.Vulkan.VulkanContext.ValidationErrors;
#endif
        Render();
#if DEBUG
        Check(Toy3D.Vulkan.VulkanContext.ValidationErrors == errors);
#endif
    }

    private static void Render()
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
        var input = new Session(game);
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
        Check(Changed(moving, merging) > 10000);
        input.Tick(.6f);
        var settled = Draw(board);
        Check(Changed(merging, settled) > 1000 && game.Current.Score == 4);
        input.Activate(Button.Help);
        Check(Changed(settled, Draw(board)) > 100000);
        input.Activate(Button.Accept);
        Check(Changed(settled, Draw(board)) == 0);
    }
}
