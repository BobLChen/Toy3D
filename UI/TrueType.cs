using System.Buffers.Binary;
using System.Numerics;

namespace Toy3D.UI;

/// <summary>TrueType outlines only. Skip hint programs and never execute instructions from fonts.</summary>
internal sealed class TrueType
{
    internal readonly record struct Point(Vector2 P, bool OnCurve, bool End);
    private readonly ReadOnlyMemory<byte> _cmap, _metrics, _loca, _glyf;
    private readonly int _glyphs, _longMetrics;
    private readonly bool _wideOffsets;
    public int Units { get; }
    public float Baseline { get; }

    public TrueType(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length is < 12 or > 64 * 1024 * 1024) throw new InvalidDataException("Invalid font size.");
        // A collection's directory points into the common file. Use its first face.
        int start = bytes.Span.StartsWith("ttcf"u8) ? Offset(bytes.Span, 12) : 0;
        var directory = Part(bytes, start, 12).Span;
        int count = U16(directory, 4);
        if (count is 0 or > 256) throw new InvalidDataException("Invalid TrueType table count.");
        ReadOnlyMemory<byte> Table(ReadOnlySpan<byte> tag)
        {
            for (int i = 0; i < count; i++)
            {
                var record = Part(bytes, start + 12 + i * 16, 16).Span;
                if (record[..4].SequenceEqual(tag)) return Part(bytes, Offset(record, 8), Offset(record, 12));
            }
            throw new InvalidDataException("Missing required TrueType table.");
        }

        var head = Table("head"u8).Span;
        var horizontal = Table("hhea"u8).Span;
        Units = U16(head, 18);
        _wideOffsets = S16(head, 50) == 1;
        _glyphs = U16(Table("maxp"u8).Span, 4);
        _longMetrics = U16(horizontal, 34);
        if (Units is < 16 or > 16384 || _longMetrics < 1 || _longMetrics > _glyphs)
            throw new InvalidDataException("Invalid TrueType metrics.");
        Baseline = (S16(horizontal, 4) + S16(horizontal, 6)) * 0.5f / Units;
        _metrics = Part(Table("hmtx"u8), 0, _longMetrics * 4);
        _loca = Part(Table("loca"u8), 0, (_glyphs + 1) * (_wideOffsets ? 4 : 2));
        _glyf = Table("glyf"u8);
        _cmap = UnicodeMap(Table("cmap"u8));
    }

    private static ReadOnlyMemory<byte> Part(ReadOnlyMemory<byte> data, int start, int length)
    {
        if (start < 0 || length < 0 || start > data.Length - length) throw new InvalidDataException("Invalid font table range.");
        return data.Slice(start, length);
    }

    private static int U16(ReadOnlySpan<byte> data, int offset)
    {
        if (offset < 0 || offset > data.Length - 2) throw new InvalidDataException("Truncated font record.");
        return BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);
    }

    private static int S16(ReadOnlySpan<byte> data, int offset) => (short)U16(data, offset);

    private static int Offset(ReadOnlySpan<byte> data, int offset)
    {
        if (offset < 0 || offset > data.Length - 4) throw new InvalidDataException("Truncated font offset.");
        uint value = BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
        return value <= int.MaxValue ? (int)value : throw new InvalidDataException("Invalid font offset.");
    }

    private static ReadOnlyMemory<byte> UnicodeMap(ReadOnlyMemory<byte> table)
    {
        var data = table.Span;
        int count = U16(data, 2);
        ReadOnlyMemory<byte> bmp = default;
        for (int i = 0; i < count; i++)
        {
            int pos = 4 + i * 8;
            int platform = U16(data, pos), encoding = U16(data, pos + 2);
            if (platform != 0 && !(platform == 3 && encoding is 1 or 10)) continue;
            int offset = Offset(data, pos + 4);
            int format = U16(data, offset);
            if (format == 12) return Part(table, offset, Offset(data, offset + 4));
            if (format == 4) bmp = Part(table, offset, U16(data, offset + 2));
        }
        return !bmp.IsEmpty ? bmp : throw new InvalidDataException("Expected a Unicode format 4 or 12 cmap.");
    }

    public int Glyph(int code)
    {
        var data = _cmap.Span;
        if (U16(data, 0) == 12)
        {
            int lo = 0, hi = Offset(data, 12) - 1;
            if (hi >= (data.Length - 16) / 12) throw new InvalidDataException("Invalid cmap groups.");
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2, pos = 16 + mid * 12, first = Offset(data, pos);
                if (code < first) hi = mid - 1;
                else if (code > Offset(data, pos + 4)) lo = mid + 1;
                else
                {
                    long glyph = (long)Offset(data, pos + 8) + code - first;
                    return glyph < _glyphs ? (int)glyph : 0;
                }
            }
            return 0;
        }
        if (code > 65535) return 0;
        int count = U16(data, 6) / 2;
        int left = 0, right = count;
        while (left < right)
        {
            int mid = (left + right) / 2;
            if (U16(data, 14 + mid * 2) < code) left = mid + 1;
            else right = mid;
        }
        if (left == count) return 0;
        int start = 16 + count * 2 + left * 2;
        int low = U16(data, start);
        if (code < low) return 0;
        int offset = start + count * 4, distance = U16(data, offset);
        int mapped = distance == 0 ? code : U16(data, offset + distance + 2 * (code - low));
        if (mapped == 0) return 0;
        int value = (mapped + S16(data, start + count * 2)) & 0xffff;
        return value < _glyphs ? value : 0;
    }

    public float Advance(int glyph) => (float)U16(_metrics.Span, Math.Min(glyph, _longMetrics - 1) * 4) / Units;
    private int Location(int i) => _wideOffsets ? Offset(_loca.Span, i * 4) : 2 * U16(_loca.Span, i * 2);

    public List<Point> Outline(int glyph)
    {
        var points = new List<Point>();
        int budget = 128;
        Decode(glyph, points, 0, ref budget);
        return points;
    }

    private void Decode(int glyph, List<Point> points, int depth, ref int budget)
    {
        if ((uint)glyph >= _glyphs || depth > 16 || --budget < 0) throw new InvalidDataException("Invalid compound glyph.");
        int start = Location(glyph), size = Location(glyph + 1) - start;
        if (size == 0) return;
        var reader = new Reader(Part(_glyf, start, size).Span);
        int contours = reader.Signed();
        reader.Skip(8);
        if (contours >= 0)
        {
            if (contours != 0) Simple(ref reader, contours, points);
            return;
        }
        int flags, parent = points.Count;
        do
        {
            flags = reader.Word();
            int sub = reader.Word();
            bool xy = (flags & 2) != 0, wide = (flags & 1) != 0;
            int a = reader.Argument(wide, xy), b = reader.Argument(wide, xy);
            var matrix = Matrix3x2.Identity;
            if ((flags & 8) != 0) matrix.M11 = matrix.M22 = reader.Scale();
            else if ((flags & 64) != 0) { matrix.M11 = reader.Scale(); matrix.M22 = reader.Scale(); }
            else if ((flags & 128) != 0)
                matrix = new(reader.Scale(), reader.Scale(), reader.Scale(), reader.Scale(), 0, 0);
            int first = points.Count;
            Decode(sub, points, depth + 1, ref budget);
            if (xy)
            {
                var delta = new Vector2(a, b);
                matrix.Translation = (flags & 2048) != 0 ? Vector2.Transform(delta, matrix) : delta;
            }
            else
            {
                if (parent + a >= first || first + b >= points.Count) throw new InvalidDataException("Invalid glyph attachment.");
                matrix.Translation = points[parent + a].P - Vector2.Transform(points[first + b].P, matrix);
            }
            for (int i = first; i < points.Count; i++)
                points[i] = points[i] with { P = Vector2.Transform(points[i].P, matrix) };
        } while ((flags & 32) != 0);
    }

    private static void Simple(ref Reader reader, int count, List<Point> points)
    {
        if (count > 2048) throw new InvalidDataException("Too many contours.");
        var ends = new int[count];
        for (int i = 0; i < ends.Length; i++)
        {
            ends[i] = reader.Word();
            if (i > 0 && ends[i] <= ends[i - 1]) throw new InvalidDataException("Invalid contour.");
        }
        int n = ends[^1] + 1;
        if (n + points.Count > 16384) throw new InvalidDataException("Too many outline points.");
        reader.Skip(reader.Word());
        Span<byte> flags = stackalloc byte[n];
        for (int i = 0; i < n;)
        {
            byte flag = reader.Byte();
            int repeat = (flag & 8) == 0 ? 1 : 1 + reader.Byte();
            if (repeat > n - i) throw new InvalidDataException("Invalid repeated flags.");
            flags.Slice(i, repeat).Fill(flag);
            i += repeat;
        }
        int begin = points.Count, x = 0, y = 0, contour = 0;
        for (int i = 0; i < n; i++)
        {
            x += reader.Delta(flags[i], 2, 16);
            bool last = ends[contour] == i;
            points.Add(new(new(x, 0), (flags[i] & 1) != 0, last));
            if (last) contour++;
        }
        for (int i = 0; i < n; i++)
        {
            y += reader.Delta(flags[i], 4, 32);
            var point = points[begin + i];
            points[begin + i] = point with { P = new(point.P.X, y) };
        }
    }

    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> bytes = data;
        private int _pos;
        public byte Byte() => _pos < bytes.Length ? bytes[_pos++] : throw new InvalidDataException("Truncated glyph.");
        public int Word() { int value = U16(bytes, _pos); _pos += 2; return value; }
        public int Signed() => (short)Word();
        public float Scale() => Signed() / 16384f;
        public void Skip(int length)
        {
            if (length > bytes.Length - _pos) throw new InvalidDataException("Truncated glyph.");
            _pos += length;
        }
        public int Argument(bool wide, bool signed) => wide ? signed ? Signed() : Word() : signed ? (sbyte)Byte() : Byte();
        public int Delta(int flags, int small, int positive) => (flags & small) != 0
            ? (flags & positive) != 0 ? Byte() : -Byte() : (flags & positive) != 0 ? 0 : Signed();
    }
}
