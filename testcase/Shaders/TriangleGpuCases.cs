using BufferRanges;
using System.Numerics;
using System.Runtime.InteropServices;
using RuntimeProfiling;
using Toy3D;
using Toy3D.Shaders;
using VulkanMemory;
using static ShaderChecks;

internal static class TriangleGpuCases
{
    private static readonly Vector4 Background = new(0.02f, 0.04f, 0.06f, 0.125f);
    private static readonly Vector4 Tint = new(0.4f, 0.8f, 0.25f, 0.35f);

    // Count real TLSF ranges, including frees delayed until the fence. Readback uses a separate pool.
    private sealed class TrackedRanges(IRangeAllocator ranges, Action<int> update) : IRangeAllocator
    {
        public bool TryAllocate(ulong size, ulong alignment, out ulong offset)
        {
            if (!ranges.TryAllocate(size, alignment, out offset)) return false;
            update(1);
            return true;
        }

        public void Free(ulong offset)
        {
            ranges.Free(offset);
            update(-1);
        }

        public void Dispose() => ranges.Dispose();
    }

    internal static void Run(string stem)
    {
        int live = 0;
        var strategy = new AllocationStrategy("tracked-tlsf",
            size => new TrackedRanges(BufferAlgorithms.Tlsf.Create(size), delta => live += delta));
        using (var renderer = TriangleRenderer.CreateHeadless(new FrameProfiler(default), strategy))
        {
            Check(live == 1, "only vertices allocated before the first draw");
            renderer.Background = new(Background.X, Background.Y, Background.Z, Background.W);
            Console.WriteLine($"[GPU] {renderer.DeviceName} · RGBA32F");
            using var landscape = new FloatRenderTarget(renderer, 96, 80);
            using var portrait = new FloatRenderTarget(renderer, 72, 96);
            Reject<ArgumentException>(() => landscape.Draw(new byte[31]), "partial material upload");

            int frames = 0, pixels = 0;
            float peakError = 0;
            foreach (var test in TriangleShaderCases.Cases)
            {
                renderer.SelectVariant(TriangleRenderer.LoadVariant(test.Keywords));
                Verify("defaults", Vector4.One, 1, 1, upload: false);
                Verify("tint and alpha", Tint, 1.5f, 0.35f);
                Verify("zero exposure", Tint, 0, 1);
                Verify("zero saturation", Vector4.One, 1, 0);
                Verify("max exposure and saturation", Vector4.One, 4, 2);
                renderer.Transform = new(0.23f, -0.17f, 0.67f, 33);
                Verify("transformed", Tint, 1.25f, 1.2f, target: portrait);

                renderer.Transform = TriangleTransform.Identity;
                renderer.Visible = false;
                Verify("hidden", Vector4.One, 1, 1, upload: false);
                renderer.Visible = true;
                Verify("restored", Vector4.One, 1, 1, upload: false);

                void Verify(string name, Vector4 tint, float exposure, float saturation, bool upload = true,
                    FloatRenderTarget? target = null)
                {
                    target ??= landscape;
                    float[] material = [tint.X, tint.Y, tint.Z, tint.W, exposure, test.Grayscale ? 0 : saturation, 0, 0];
                    var actual = target.Draw(upload ? MemoryMarshal.AsBytes(material.AsSpan()) : []);
                    Check(live == (renderer.Visible ? 2 : 1), $"{test} {name} active upload ranges");
                    pixels += Compare(renderer, test, name, target.Width, target.Height, actual, tint, exposure,
                        saturation, ref peakError);
                    frames++;
                }
            }
            Check(renderer.FramesPresented == frames, "all offscreen draws completed");
            Console.WriteLine($"[GPU] {frames} frames, {pixels} pixels, max absolute channel error {peakError:G4}.");

            // Only the temporary archive is removed. A live pipeline can draw without the file.
            renderer.SelectVariant(ShaderVariant.Load(stem, ["BGR", "UNCLAMPED"]));
            landscape.Draw([]);
            var path = stem + ".variants";
            var archive = File.ReadAllBytes(path);
            File.Delete(path);
            try
            {
                landscape.Draw([]);
                renderer.Visible = false;
                landscape.Draw([]);
                renderer.Visible = true;
                Reject<FileNotFoundException>(() => landscape.Draw([]), "showing again reads the retired pipeline's code");
                Check(live == 1, "failed pipeline creation retired material");
            }
            finally { File.WriteAllBytes(path, archive); }
            landscape.Draw([]);
            Check(live == 2, "pipeline recovery after restoring the archive");
        }
        Check(live == 0, "all uploads freed on teardown");
    }

    private static int Compare(TriangleRenderer renderer, TriangleCase test, string name, int width, int height,
        ReadOnlySpan<Vector4> actual, Vector4 tint, float exposure, float saturation, ref float peakError)
    {
        var transform = renderer.Transform;
        var (sin, cos) = MathF.SinCos(transform.RotationDegrees * MathF.PI / 180);
        float side = Math.Min(width, height);
        int inside = 0, outside = 0;
        float minimum = float.MaxValue, maximum = float.MinValue;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            // Invert the viewport and model transform at the pixel center, then interpolate in object space.
            float sx = (2 * x + 1 - width) / side - transform.X;
            float sy = (2 * y + 1 - height) / side + transform.Y;
            float px = (cos * sx + sin * sy) / transform.Scale;
            float py = (cos * sy - sin * sx) / transform.Scale;
            float top = (0.54f - py) / 1.23f;
            float right = (1 - top + px / 0.71f) / 2;
            float left = 1 - top - right;
            float edge = Math.Min(top, Math.Min(left, right));
            // Allow for device-specific subpixel rounding at triangle edges.
            if (renderer.Visible && MathF.Abs(edge) < 0.01f) continue;
            var color = actual[y * width + x];
            var expected = Background;
            if (renderer.Visible && edge > 0)
            {
                var rgb = top * new Vector3(0.20f, 0.53f, 1.00f)
                    + right * new Vector3(0.13f, 0.88f, 0.49f)
                    + left * new Vector3(1.00f, 0.16f, 0.31f);
                expected = Shade(test, rgb, tint, exposure, saturation);
                minimum = Math.Min(minimum, Math.Min(color.X, Math.Min(color.Y, color.Z)));
                maximum = Math.Max(maximum, Math.Max(color.X, Math.Max(color.Y, color.Z)));
                inside++;
            }
            else outside++;
            var delta = Vector4.Abs(color - expected);
            float error = Math.Max(Math.Max(delta.X, delta.Y), Math.Max(delta.Z, delta.W));
            if (!float.IsFinite(error) || error > 0.0015f)
                throw new InvalidDataException($"{test} {name} at ({x},{y}): expected {expected}, got {color}.");
            peakError = Math.Max(peakError, error);
        }
        Check(outside > 1000 && (renderer.Visible ? inside > 300 : inside == 0), $"{test} {name} coverage");
        if (exposure == 4)
        {
            Check(test.Unclamped ? maximum > 1 : maximum == 1, $"{test} upper clamp");
            if (!test.Grayscale) Check(test.Unclamped ? minimum < 0 : minimum == 0, $"{test} lower clamp");
        }
        return inside + outside;
    }

    private static Vector4 Shade(TriangleCase test, Vector3 rgb, Vector4 tint, float exposure, float saturation)
    {
        float luminance = Vector3.Dot(rgb, new Vector3(0.2126f, 0.7152f, 0.0722f));
        var gray = new Vector3(luminance);
        var color = test.Grayscale ? gray : gray + (rgb - gray) * saturation;
        if (test.SwapRedBlue) color = new(color.Z, color.Y, color.X);
        var result = new Vector4(color * exposure, 1) * tint;
        return test.Unclamped ? result : Vector4.Clamp(result, Vector4.Zero, Vector4.One);
    }
}
