using System.Runtime.InteropServices;
using BCnEncoder.Decoder;
using Half = System.Half;
using BCnEncoder.Shared;
using CommunityToolkit.HighPerformance;

namespace Toy3D.Assets;

public static class BlockCompression
{
    public static CompressionFormat Codec(TextureFormat format) => format switch
    {
        TextureFormat.BC1 => CompressionFormat.Bc1,
        TextureFormat.BC2 => CompressionFormat.Bc2,
        TextureFormat.BC3 => CompressionFormat.Bc3,
        TextureFormat.BC4 => CompressionFormat.Bc4,
        TextureFormat.BC5 => CompressionFormat.Bc5,
        TextureFormat.BC6H => CompressionFormat.Bc6U,
        TextureFormat.BC7 => CompressionFormat.Bc7,
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    // Used for CPU inspection and on devices without textureCompressionBC. No padded image allocation.
    public static TextureData Expand(TextureData source)
    {
        if (source.Format is TextureFormat.Rgba8 or TextureFormat.Rgba16Float) return source;
        bool hdr = source.Format == TextureFormat.BC6H;
        var info = source.Info with { Format = hdr ? TextureFormat.Rgba16Float : TextureFormat.Rgba8 };
        var output = GC.AllocateUninitializedArray<byte>(info.Size);
        var decoder = new BcDecoder();
        var codec = Codec(source.Format);
        int stride = TextureData.LevelSize(4, 4, source.Format);
        var block = new ColorRgba32[16];
        var rgb = new ColorRgbFloat[16];
        int offset = 0;
        for (int level = 0; level < source.Levels; level++)
        {
            var input = source.Mip(level);
            int w = Math.Max(1, info.Width >> level), h = Math.Max(1, info.Height >> level);
            for (int y = 0; y < h; y += 4)
            for (int x = 0; x < w; x += 4)
            {
                if (hdr) decoder.DecodeBlockHdr(input[..stride], codec, new Span2D<ColorRgbFloat>(rgb, 4, 4));
                else decoder.DecodeBlock(input[..stride], codec, new Span2D<ColorRgba32>(block, 4, 4));
                input = input[stride..];
                for (int j = 0; j < 4 && y + j < h; j++)
                for (int i = 0; i < 4 && x + i < w; i++)
                {
                    int target = offset + ((y + j) * w + x + i) * (hdr ? 8 : 4);
                    if (hdr)
                    {
                        var values = MemoryMarshal.Cast<ColorRgbFloat, float>(rgb.AsSpan(4 * j + i, 1));
                        var dest = MemoryMarshal.Cast<byte, Half>(output.AsSpan(target, 8));
                        for (int k = 0; k < 3; k++) dest[k] = (Half)values[k];
                        dest[3] = (Half)1;
                    }
                    else
                    {
                        var values = MemoryMarshal.AsBytes(block.AsSpan(4 * j + i, 1));
                        values.CopyTo(output.AsSpan(target));
                        if (source.Format == TextureFormat.BC4) output[target + 1] = output[target + 2] = values[0];
                    }
                }
            }
            offset += info.MipSize(level);
        }
        return new(info, output);
    }
}
