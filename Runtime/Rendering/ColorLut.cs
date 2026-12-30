using System.Globalization;
using System.Numerics;
using System.Text;
using Toy3D.Assets;

namespace Toy3D.Rendering;

/// <summary>Standard red-fastest .cube tables. Normalize the asset domain once when baking the renderer's 17³ texture.</summary>
internal sealed class ColorLut
{
    public const int Side = 17;
    private const int ByteLimit = 16 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private int _size;
    private Vector3 _minimum, _maximum = Vector3.One;
    private Vector3[] _entries = [];

    public static ColorLut Load(AssetManager assets, string name)
    {
        if (name.Length > 256 || !name.EndsWith(".cube", StringComparison.OrdinalIgnoreCase) ||
            !assets.Catalog.TryGet(name, out var record) || record.Kind != AssetKind.Binary || record.Length > ByteLimit)
            throw new InvalidDataException("Expected a .cube entry in the project catalog, at most 16 MB.");
        using var entry = assets.Acquire(record.Id);
        return Parse(entry.Value);
    }

    internal static ColorLut Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > ByteLimit) throw new InvalidDataException("Color table too large.");
        var result = new ColorLut();
        using var text = new StringReader(Utf8.GetString(bytes).TrimStart('\uFEFF'));
        int count = 0;
        while (text.ReadLine() is { } raw)
        {
            if (raw.Length > 1024) throw new InvalidDataException("Oversized color table line.");
            int comment = raw.IndexOf('#');
            var line = (comment >= 0 ? raw[..comment] : raw).Trim();
            if (line.Length == 0) continue;
            var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            switch (fields[0])
            {
                case "TITLE" when count == 0: break;
                case "LUT_3D_SIZE" when fields.Length == 2 && result._size == 0:
                    if (!int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var size) || size is < 2 or > 65)
                        throw new InvalidDataException("LUT dimension must be 2 through 65.");
                    result._size = size;
                    result._entries = new Vector3[size * size * size];
                    break;
                case "DOMAIN_MIN" when count == 0: result._minimum = Row(fields, 1); break;
                case "DOMAIN_MAX" when count == 0: result._maximum = Row(fields, 1); break;
                default:
                    if (count >= result._entries.Length) throw new InvalidDataException("Unexpected .cube entry.");
                    result._entries[count++] = Row(fields, 0);
                    break;
            }
        }
        var span = result._maximum - result._minimum;
        if (count == 0 || count != result._entries.Length || span.X < 1e-6 || span.Y < 1e-6 || span.Z < 1e-6)
            throw new InvalidDataException("Invalid color table length or domain.");
        return result;

        static Vector3 Row(string[] fields, int start)
        {
            if (fields.Length != start + 3) throw new InvalidDataException("Expected RGB triplet.");
            Vector3 row = default;
            for (int i = 0; i < 3; i++)
            {
                if (!float.TryParse(fields[start + i], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
                    !float.IsFinite(value) || Math.Abs(value) > 65504) throw new InvalidDataException("Invalid LUT value.");
                row[i] = value;
            }
            return row;
        }
    }

    public Vector3 Sample(Vector3 value)
    {
        var grid = Vector3.Clamp((value - _minimum) / (_maximum - _minimum), Vector3.Zero, Vector3.One) * (_size - 1);
        int x = Math.Min((int)grid.X, _size - 2), y = Math.Min((int)grid.Y, _size - 2), z = Math.Min((int)grid.Z, _size - 2);
        var t = grid - new Vector3(x, y, z);
        int offset = x + _size * (y + _size * z);
        return Vector3.Lerp(Slice(offset), Slice(offset + _size * _size), t.Z);

        Vector3 Slice(int i) => Vector3.Lerp(Vector3.Lerp(_entries[i], _entries[i + 1], t.X),
            Vector3.Lerp(_entries[i + _size], _entries[i + _size + 1], t.X), t.Y);
    }
}
