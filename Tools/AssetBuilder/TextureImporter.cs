using System.Numerics;
using SkiaSharp;

namespace Toy3D.Assets.Build;

public sealed class TextureImporter : IAssetImporter
{
    public AssetKind Kind => AssetKind.Texture;
    public string Version => "rgba8-1";
    public IEnumerable<string> Dependencies(string file) => [];

    public byte[] Import(string file, ImportSettings settings, Func<string, Guid> resolve) =>
        Decode(ProjectPaths.ReadBytes(file), settings).Encode();

    public static TextureData Decode(ReadOnlySpan<byte> encoded, ImportSettings settings)
    {
        using var data = SKData.CreateCopy(encoded);
        using var codec = SKCodec.Create(data) ?? throw new InvalidDataException("Unrecognized image.");
        if (codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg))
            throw new InvalidDataException("Expected PNG or JPEG.");
        int w = codec.Info.Width, h = codec.Info.Height;
        int levels = settings.GenerateMips ? 1 + BitOperations.Log2((uint)Math.Max(w, h)) : 1;
        var pixels = new byte[TextureData.ByteCount(w, h, levels)];
        using (var image = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul)))
        {
            if (codec.GetPixels(image.Info, image.GetPixels()) != SKCodecResult.Success)
                throw new InvalidDataException("Failed to decode image.");
            image.GetPixelSpan().CopyTo(pixels);
        }

        int source = 0;
        for (int level = 1; level < levels; level++)
        {
            int target = source + 4 * w * h;
            int nextW = Math.Max(1, w / 2), nextH = Math.Max(1, h / 2);
            for (int y = 0; y < nextH; y++)
            for (int x = 0; x < nextW; x++)
            {
                // Partition the whole previous level so odd-sized images retain their last row and column.
                int left = x * w / nextW, right = (x + 1) * w / nextW;
                int top = y * h / nextH, bottom = (y + 1) * h / nextH;
                Vector4 sum = default;
                for (int v = top; v < bottom; v++)
                for (int u = left; u < right; u++)
                {
                    int index = source + 4 * (v * w + u);
                    sum += new Vector4(Unpack(pixels[index]), Unpack(pixels[index + 1]), Unpack(pixels[index + 2]),
                        pixels[index + 3] / 255f);
                }
                var color = sum / ((right - left) * (bottom - top));
                int dst = target + 4 * (y * nextW + x);
                pixels[dst] = Pack(color.X);
                pixels[dst + 1] = Pack(color.Y);
                pixels[dst + 2] = Pack(color.Z);
                pixels[dst + 3] = Quantize(color.W);
            }
            source = target;
            (w, h) = (nextW, nextH);
        }
        return new(codec.Info.Width, codec.Info.Height, levels, settings.Srgb, pixels);

        float Unpack(byte value) => settings.Srgb ? Linear[value] : value / 255f;
        byte Pack(float value) => Quantize(!settings.Srgb ? value : value <= 0.0031308f ? 12.92f * value :
            1.055f * MathF.Pow(value, 1 / 2.4f) - 0.055f);
        static byte Quantize(float value) => (byte)Math.Clamp(MathF.Round(value * 255), 0, 255);
    }

    private static readonly float[] Linear = Enumerable.Range(0, 256).Select(i => i / 255f)
        .Select(v => v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f)).ToArray();
}
