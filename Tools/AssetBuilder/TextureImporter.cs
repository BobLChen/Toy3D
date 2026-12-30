using System.Numerics;
using System.Runtime.InteropServices;
using BCnEncoder.Encoder;
using BCnEncoder.Shared;
using SkiaSharp;
using StbImageSharp;

namespace Toy3D.Assets.Build;

public sealed class TextureImporter : IAssetImporter
{
    public AssetKind Kind => AssetKind.Texture;
    internal const string CodecVersion = "bc-2";
    public string Version => CodecVersion;
    public IEnumerable<string> Dependencies(string file) =>
        TextureGraph.IsSource(file) ? TextureGraph.Load(file).Inputs(file) : [];

    public byte[] Import(string file, ImportSettings settings, Func<string, Guid> resolve) => Load(file, settings).Encode();

    public static TextureData Load(string path, ImportSettings settings)
    {
        if (TextureGraph.IsSource(path))
        {
            var graph = TextureGraph.Load(path);
            var usage = settings.Usage == TextureUsage.Auto ? InferUsage(path) : settings.Usage;
            var pixels = graph.Render(path, graph.Size, settings.Srgb && usage == TextureUsage.Color);
            return Encode(pixels, graph.Size, graph.Size, settings, usage);
        }
        using var input = File.OpenRead(path);
        if (input.Length > ProjectPaths.MaxFile) throw new InvalidDataException("Oversized texture.");
        return Compile(input, Path.GetFileName(path), settings);
    }

    // Explicit full-precision decode for source processing. All build entry points call Compile.
    public static TextureData Decode(ReadOnlySpan<byte> encoded, ImportSettings settings)
    {
        using var data = SKData.CreateCopy(encoded);
        using var codec = SKCodec.Create(data) ?? throw new InvalidDataException("Unrecognized image.");
        return Decode(codec, settings with { Format = TextureFormat.Rgba8 }, TextureUsage.Color);
    }

    public static TextureUsage InferUsage(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        foreach (var tag in name.Split(['_', '.', '-', ' '], StringSplitOptions.RemoveEmptyEntries).Reverse())
        {
            var usage = tag switch
            {
                "normal" or "normalmap" or "normalgl" or "normaldx" or "nrm" or "nor" or "n" => TextureUsage.Normal,
                "roughness" or "rough" => TextureUsage.Roughness,
                "metallic" or "metalness" or "metal" => TextureUsage.Metallic,
                "height" or "heightmap" or "displacement" or "disp" or "bump" => TextureUsage.Height,
                "ao" or "occlusion" or "ambientocclusion" => TextureUsage.Occlusion,
                "opacity" or "alpha" or "cutout" => TextureUsage.Opacity,
                "mask" or "gloss" or "smoothness" => TextureUsage.Mask,
                "rg" or "flow" or "flowmap" => TextureUsage.TwoChannel,
                "orm" or "arm" or "rma" or "mra" or "metallicroughness" or "masks" => TextureUsage.Linear,
                _ => TextureUsage.Auto,
            };
            if (usage != TextureUsage.Auto) return usage;
        }
        return TextureUsage.Color;
    }

    public static TextureData Compile(Stream input, string name, ImportSettings settings)
    {
        if (!input.CanSeek || input.Length is <= 0 or > ProjectPaths.MaxFile ||
            !Enum.IsDefined(settings.Usage) || !Enum.IsDefined(settings.Format))
            throw new InvalidDataException("Invalid texture source or settings.");
        var usage = settings.Usage == TextureUsage.Auto ? InferUsage(name) : settings.Usage;
        Span<byte> magic = stackalloc byte[10];
        int read = (int)Math.Min(input.Length, magic.Length);
        input.Position = 0;
        input.ReadExactly(magic[..read]);
        input.Position = 0;
        bool hdr = magic[..read].StartsWith("#?RADIANCE"u8) || magic[..read].StartsWith("#?RGBE"u8);
        if (hdr)
        {
            if (settings.Format is not (TextureFormat.Auto or TextureFormat.BC6H))
                throw new InvalidDataException("Expected BC6H for HDR input.");
            var image = RadianceImage.Read(input);
            return EncodeHdr(image.Pixels, image.Width, image.Height, settings.GenerateMips);
        }
        if (Path.GetExtension(name).Equals(".tga", StringComparison.OrdinalIgnoreCase))
        {
            var info = ImageInfo.FromStream(input) ?? throw new InvalidDataException("Invalid HDR/TGA header.");
            input.Position = 0;
            int width = info.Width, height = info.Height;
            _ = TextureData.ByteCount(width, height, 1);
            var tga = ImageResult.FromStream(input, ColorComponents.RedGreenBlueAlpha);
            return Encode(tga.Data, width, height, settings, usage);
        }
        using var codec = SKCodec.Create(input) ?? throw new InvalidDataException("Unrecognized image.");
        return Decode(codec, settings, usage);
    }

    private static unsafe TextureData Decode(SKCodec codec, ImportSettings settings, TextureUsage usage)
    {
        int w = codec.Info.Width, h = codec.Info.Height;
        var pixels = GC.AllocateUninitializedArray<byte>(TextureData.ByteCount(w, h, 1));
        fixed (byte* ptr = pixels)
        {
            var info = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            if (codec.GetPixels(info, (nint)ptr) != SKCodecResult.Success)
                throw new InvalidDataException("Failed to decode image.");
        }
        return Encode(pixels, w, h, settings, usage);
    }

    private static int Levels(int width, int height, bool mips) =>
        mips ? 1 + BitOperations.Log2((uint)Math.Max(width, height)) : 1;

    private static TextureData Encode(byte[] source, int width, int height, ImportSettings settings, TextureUsage usage)
    {
        if (source.Length != TextureData.ByteCount(width, height, 1)) throw new InvalidDataException("Invalid image size.");
        var format = settings.Format;
        bool alpha = false;
        for (int i = 3; i < source.Length && !alpha; i += 4) alpha = source[i] != 255;
        if (format == TextureFormat.Auto)
        {
            format = usage switch
            {
                TextureUsage.Normal or TextureUsage.TwoChannel => TextureFormat.BC5,
                TextureUsage.Mask or TextureUsage.Height or TextureUsage.Roughness or TextureUsage.Metallic or
                    TextureUsage.Occlusion or TextureUsage.Opacity => TextureFormat.BC4,
                TextureUsage.Linear => TextureFormat.BC7,
                _ => alpha ? TextureFormat.BC7 : TextureFormat.BC1,
            };
        }
        if (usage == TextureUsage.Hdr || format is TextureFormat.BC6H or TextureFormat.Rgba16Float)
            throw new InvalidDataException("HDR input is required.");
        bool srgb = settings.Srgb && usage == TextureUsage.Color && format is not (TextureFormat.BC4 or TextureFormat.BC5);
        var info = new TextureInfo(width, height, Levels(width, height, settings.GenerateMips), srgb, format, usage);
        var output = GC.AllocateUninitializedArray<byte>(info.Size);
        bool alphaMask = usage == TextureUsage.Opacity && alpha;
        int offset = 0;
        for (int i = 0; i < info.Levels; i++)
        {
            if (format == TextureFormat.Rgba8) source.AsSpan(0, info.MipSize(i)).CopyTo(output.AsSpan(offset));
            else EncodeBlocks(width, height, output, offset, format, source, null, alphaMask);
            offset += info.MipSize(i);
            if (i + 1 == info.Levels) break;
            Downsample(source, width, height, srgb, usage == TextureUsage.Normal);
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
        }
        return new(info, output);
    }

    private static void EncodeBlocks(int width, int height, byte[] output, int offset, TextureFormat format,
        byte[]? pixels, float[]? hdr, bool alphaMask)
    {
        int columns = (width + 3) / 4, rows = (height + 3) / 4;
        int blockSize = TextureData.LevelSize(4, 4, format);
        int workers = Math.Min(Math.Min(rows, 16), Math.Max(1, Environment.ProcessorCount - 1));
        if (columns * rows < 256) workers = 1;
        if (workers == 1) EncodeRows(0);
        else Parallel.For(0, workers, EncodeRows);

        void EncodeRows(int worker)
        {
            var encoder = new BcEncoder(BlockCompression.Codec(format));
            encoder.OutputOptions.GenerateMipMaps = false;
            encoder.OutputOptions.Quality = format is TextureFormat.BC7 or TextureFormat.BC6H
                ? CompressionQuality.Fast : CompressionQuality.Balanced;
            encoder.InputOptions.Bc4Component = alphaMask ? ColorComponent.A : ColorComponent.R;
            encoder.InputOptions.Bc5Component1 = ColorComponent.R;
            encoder.InputOptions.Bc5Component2 = ColorComponent.G;
            int start = worker * rows / workers, end = (worker + 1) * rows / workers;
            using var stream = new MemoryStream(output, offset + start * columns * blockSize, (end - start) * columns * blockSize, true);
            Span<ColorRgba32> block = stackalloc ColorRgba32[16];
            Span<ColorRgbFloat> rgb = stackalloc ColorRgbFloat[16];
            for (int y = start; y < end; y++)
            for (int x = 0; x < columns; x++)
            {
                for (int p = 0; p < 16; p++)
                {
                    int index = Math.Min(y * 4 + p / 4, height - 1) * width + Math.Min(x * 4 + p % 4, width - 1);
                    if (pixels != null) block[p] = MemoryMarshal.Cast<byte, ColorRgba32>(pixels)[index];
                    else rgb[p] = MemoryMarshal.Cast<float, ColorRgbFloat>(hdr.AsSpan())[index];
                }
                if (pixels != null) encoder.EncodeBlock(block, stream);
                else encoder.EncodeBlockHdr(rgb, stream);
            }
            if (stream.Position != stream.Length) throw new InvalidDataException("Incomplete BC payload.");
        }
    }

    private static TextureData EncodeHdr(float[] source, int width, int height, bool mips)
    {
        if (source.Length != width * height * 3) throw new InvalidDataException("Invalid HDR pixel count.");
        for (int i = 0; i < source.Length; i++)
        {
            if (!float.IsFinite(source[i])) throw new InvalidDataException("Invalid HDR sample.");
            source[i] = Math.Clamp(source[i], 0, 65504);
        }
        var info = new TextureInfo(width, height, Levels(width, height, mips), false, TextureFormat.BC6H, TextureUsage.Hdr);
        var output = GC.AllocateUninitializedArray<byte>(info.Size);
        int offset = 0;
        var pixels = MemoryMarshal.Cast<float, Vector3>(source);
        for (int i = 0; i < info.Levels; i++)
        {
            EncodeBlocks(width, height, output, offset, info.Format, null, source, false);
            offset += info.MipSize(i);
            int w = Math.Max(1, width / 2), h = Math.Max(1, height / 2);
            if (i + 1 < info.Levels)
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                Vector3 sum = default;
                int n = 0;
                for (int v = y * height / h; v < (y + 1) * height / h; v++)
                for (int u = x * width / w; u < (x + 1) * width / w; u++)
                {
                    sum += pixels[v * width + u];
                    n++;
                }
                pixels[y * w + x] = sum / n;
            }
            (width, height) = (w, h);
        }
        return new(info, output);
    }

    // Each footprint is consumed before its destination overwrites the previous level.
    private static void Downsample(byte[] pixels, int w, int h, bool srgb, bool normal)
    {
        int nextW = Math.Max(1, w / 2), nextH = Math.Max(1, h / 2);
        for (int y = 0; y < nextH; y++)
        for (int x = 0; x < nextW; x++)
        {
            int left = x * w / nextW, right = (x + 1) * w / nextW;
            int top = y * h / nextH, bottom = (y + 1) * h / nextH;
            Vector4 sum = default;
            for (int v = top; v < bottom; v++)
            for (int u = left; u < right; u++)
            {
                int index = 4 * (v * w + u);
                sum += new Vector4(Unpack(pixels[index]), Unpack(pixels[index + 1]), Unpack(pixels[index + 2]),
                    pixels[index + 3] / 255f);
            }
            var color = sum / ((right - left) * (bottom - top));
            if (normal)
            {
                var n = new Vector3(color.X, color.Y, color.Z) * 2 - Vector3.One;
                n = n.LengthSquared() > 1e-8f ? Vector3.Normalize(n) : Vector3.UnitZ;
                color = new(n * 0.5f + new Vector3(0.5f), color.W);
            }
            int dst = 4 * (y * nextW + x);
            pixels[dst] = Pack(color.X);
            pixels[dst + 1] = Pack(color.Y);
            pixels[dst + 2] = Pack(color.Z);
            pixels[dst + 3] = Quantize(color.W);
        }

        float Unpack(byte value) => srgb ? Linear[value] : value / 255f;
        byte Pack(float value) => Quantize(!srgb ? value : value <= 0.0031308f ? 12.92f * value :
            1.055f * MathF.Pow(value, 1 / 2.4f) - 0.055f);
        static byte Quantize(float value) => (byte)Math.Clamp(MathF.Round(value * 255), 0, 255);
    }

    private static readonly float[] Linear = Enumerable.Range(0, 256).Select(i => i / 255f)
        .Select(v => v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f)).ToArray();
}
