using System.Globalization;
using System.Text;

namespace Toy3D.Assets.Build;

// Decode directly into the one float buffer shared with the mip builder. The decoder must fill
// every row, including images narrower than eight pixels and old-style run-length scanlines.
internal static class RadianceImage
{
    public static (float[] Pixels, int Width, int Height) Read(Stream input)
    {
        try
        {
            using var reader = new BinaryReader(input, Encoding.ASCII, true);
            bool rgb = false;
            while (Line(reader) is { Length: > 0 } line)
                if (line == "FORMAT=32-bit_rle_rgbe") rgb = true;
            var parts = Line(reader).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (!rgb || parts.Length != 4 || parts[0] is not ("-Y" or "+Y") || parts[2] is not ("-X" or "+X") ||
                !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int height) ||
                !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out int width) ||
                width is < 1 or > 16384 || height is < 1 or > 16384 || (long)width * height * 12 > ProjectPaths.MaxFile)
                throw new InvalidDataException("Invalid or unsupported Radiance header.");

            var pixels = GC.AllocateUninitializedArray<float>(width * height * 3);
            var row = new byte[4 * width];
            Span<byte> pixel = stackalloc byte[4];
            for (int y = 0; y < height; ++y)
            {
                input.ReadExactly(pixel);
                if (width >= 8 && pixel[0] == 2 && pixel[1] == 2 && pixel[2] < 128)
                {
                    if ((pixel[2] << 8 | pixel[3]) != width) throw new InvalidDataException("Invalid HDR scanline.");
                    for (int c = 0; c < 4; c++) Channel(reader, row.AsSpan(c * width, width));
                }
                else
                {
                    int shift = 0;
                    for (int x = 0; x < width;)
                    {
                        if (x != 0) input.ReadExactly(pixel);
                        if (pixel[0] == 1 && pixel[1] == 1 && pixel[2] == 1)
                        {
                            if (x == 0 || shift > 16) throw new InvalidDataException("Invalid HDR run.");
                            int count = pixel[3] << shift;
                            if (count > width - x) throw new InvalidDataException("Invalid HDR run length.");
                            for (int c = 0; c < 4; ++c) row.AsSpan(c * width + x, count).Fill(row[c * width + x - 1]);
                            x += count;
                            shift += 8;
                        }
                        else
                        {
                            for (int c = 0; c < 4; c++) row[c * width + x] = pixel[c];
                            x++;
                            shift = 0;
                        }
                    }
                }
                int dstY = parts[0] == "-Y" ? y : height - 1 - y;
                for (int x = 0; x < width; ++x)
                {
                    int index = 3 * (dstY * width + (parts[2] == "+X" ? x : width - 1 - x));
                    int exponent = row[3 * width + x];
                    float factor = exponent == 0 ? 0 : MathF.ScaleB(1, exponent - 136);
                    for (int c = 0; c < 3; c++) pixels[index + c] = row[c * width + x] * factor;
                }
            }
            return (pixels, width, height);
        }
        catch (EndOfStreamException e) { throw new InvalidDataException("Truncated HDR texture.", e); }
    }

    private static string Line(BinaryReader reader)
    {
        Span<byte> buffer = stackalloc byte[1024];
        for (int i = 0; i < buffer.Length && reader.BaseStream.Position < 65536; i++)
        {
            byte b = reader.ReadByte();
            if (b == 10) return Encoding.ASCII.GetString(buffer[..i]).TrimEnd('\r');
            buffer[i] = b;
        }
        throw new InvalidDataException("Oversized HDR header.");
    }

    private static void Channel(BinaryReader reader, Span<byte> row)
    {
        while (!row.IsEmpty)
        {
            int code = reader.ReadByte(), count = code > 128 ? code - 128 : code;
            if (count == 0 || count > row.Length) throw new InvalidDataException("Invalid HDR channel length.");
            if (code > 128) row[..count].Fill(reader.ReadByte());
            else reader.BaseStream.ReadExactly(row[..count]);
            row = row[count..];
        }
    }
}
