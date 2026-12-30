using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using F = Toy3D.Assets.Build.FbxNative;

namespace Toy3D.Assets.Build;

// ufbx retains up to eight ordinary values on a DOM node and skips unrecognized binary arrays.
// Follow its existing tree to index only values beyond those limits. Offsets borrow the input mapping.
internal sealed unsafe class FbxExtensionValues
{
    private readonly record struct Range(int Start, int End, int Count);
    private readonly Dictionary<nint, Range> _ranges = [];
    private readonly byte* _data;
    private readonly int _size;
    private readonly bool _binary, _wide, _big;
    private ReadOnlySpan<byte> Bytes => new(_data, _size);

    public FbxExtensionValues(byte* data, int size, nint root)
    {
        _data = data;
        _size = size;
        _binary = Bytes.StartsWith("Kaydara FBX Binary  \0\u001a"u8);
        int offset = 0;
        if (_binary)
        {
            _big = Bytes[22] != 0;
            offset = 23;
            _wide = Int32(ref offset) >= 7500;
        }
        else
        {
            if (!MayHaveOverflow(root, 0)) return;
            if (Bytes.StartsWith("\uFEFF"u8)) offset = 3;
        }
        foreach (var child in ((F.Dom*)root)->Children.As<nint>())
            if (_binary) BinaryNode(child, ref offset, 1);
            else TextNode(child, ref offset, 1);
    }

    private static bool MayHaveOverflow(nint ptr, int depth)
    {
        Require(depth <= 256);
        var node = *(F.Dom*)ptr;
        if (node.Values.Count == 8) return true;
        foreach (var child in node.Children.As<nint>())
            if (MayHaveOverflow(child, depth + 1)) return true;
        return false;
    }

    private void BinaryNode(nint ptr, ref int p, int depth)
    {
        Require(depth <= 256);
        var node = *(F.Dom*)ptr;
        int end = Size(ref p), count = Size(ref p), length = Size(ref p);
        int name = Take(ref p, 1)[0];
        Require(Take(ref p, name).SequenceEqual(node.Name.As<byte>()) && p <= end && end <= _size);
        int start = p;
        var source = Take(ref p, length);
        Require(p <= end);
        var values = node.Values.As<F.Value>();
        bool array = values.Length == 1 && values[0].Type >= (int)ModelValueType.Blob;
        if (!array && (values.Length < count || source.Length > 0 && IsArray(source[0])))
            _ranges.Add(ptr, new(start, p, count));
        foreach (var child in node.Children.As<nint>()) BinaryNode(child, ref p, depth + 1);
        Require(p <= end);
        p = end;
    }

    private void TextNode(nint ptr, ref int p, int depth)
    {
        Require(depth <= 256);
        var node = *(F.Dom*)ptr;
        var name = Token(ref p);
        Require(name.SequenceEqual(node.Name.As<byte>()) && Token(ref p).SequenceEqual(":"u8));
        int start = p, count = 0;
        bool inArray = false;
        while (true)
        {
            int before = p;
            var token = Token(ref p);
            if (token.IsEmpty || token.SequenceEqual("{"u8) || token.SequenceEqual("}"u8))
            {
                if (inArray && token.SequenceEqual("}"u8)) { inArray = false; break; }
                p = before;
                break;
            }
            if (token.SequenceEqual(","u8)) continue;
            if (token.SequenceEqual("*"u8))
            {
                _ = Token(ref p);
                int mark = p;
                if (!Token(ref p).SequenceEqual("{"u8)) { p = mark; break; }
                _ = Token(ref p);
                Require(Token(ref p).SequenceEqual(":"u8));
                inArray = true;
                start = p;
                continue;
            }
            int next = p;
            if (!inArray && Token(ref next).SequenceEqual(":"u8)) { p = before; break; }
            count++;
        }
        if (node.Values.Count == 8 && count > 8) _ranges.Add(ptr, new(start, p, count));
        int pos = p;
        if (!Token(ref p).SequenceEqual("{"u8))
        {
            Require(node.Children.Count == 0);
            p = pos;
            return;
        }
        foreach (var child in node.Children.As<nint>()) TextNode(child, ref p, depth + 1);
        Require(Token(ref p).SequenceEqual("}"u8));
    }

    private ReadOnlySpan<byte> Token(ref int p)
    {
        var data = Bytes;
        while (p < data.Length)
        {
            if (data[p] <= 32) { p++; continue; }
            if (data[p] != ';') break;
            while (p < data.Length && data[p] != '\n' && data[p] != '\r') p++;
        }
        if (p == data.Length) return [];
        int start = p;
        byte c = data[p++];
        if (c == '"')
        {
            int end = data[p..].IndexOf((byte)'"');
            Require(end >= 0);
            p += end + 1;
        }
        else if (!Special(c))
            while (p < data.Length && data[p] > 32 && !Special(data[p])) ++p;
        return data[start..p];

        static bool Special(byte b) => b is (byte)':' or (byte)',' or (byte)'{' or (byte)'}' or
            (byte)'*' or (byte)';' or (byte)'"';
    }

    public bool Write(nint node, BinaryWriter w)
    {
        if (!_ranges.TryGetValue(node, out var range)) return false;
        Require(range.Count <= 1_000_000);
        w.Write7BitEncodedInt(range.Count);
        int p = range.Start;
        for (int i = 0; i < range.Count; ++i)
        {
            if (_binary) BinaryValue(w, ref p);
            else
            {
                var value = Token(ref p);
                while (value.SequenceEqual(","u8)) value = Token(ref p);
                Require(!value.IsEmpty);
                if (value[0] == '"') String(w, value[1..^1], ModelValueType.String);
                else if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n)) Number(w, n, n);
                else if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) Number(w, (long)d, d);
                else String(w, value, ModelValueType.String);
            }
            Require(p <= range.End);
        }
        return true;
    }

    private void BinaryValue(BinaryWriter w, ref int p)
    {
        byte type = Take(ref p, 1)[0];
        if (IsArray(type))
        {
            int count = Int32(ref p), encoding = Int32(ref p), bytes = Int32(ref p);
            var (kind, stride) = (char)type switch
            {
                'i' => (ModelValueType.Int32Array, 4),
                'l' => (ModelValueType.Int64Array, 8),
                'f' => (ModelValueType.Float32Array, 4),
                'd' => (ModelValueType.Float64Array, 8),
                _ => (ModelValueType.Blob, 1),
            };
            Require(count >= 0 && count <= ProjectPaths.MaxFile / stride && encoding is 0 or 1);
            w.Write((byte)kind);
            int remaining = count * stride;
            w.Write7BitEncodedInt(remaining);
            int start = p;
            _ = Take(ref p, bytes);
            using var raw = new UnmanagedMemoryStream(_data + start, bytes);
            using var zlib = encoding == 1 ? new ZLibStream(raw, CompressionMode.Decompress) : null;
            Stream stream = zlib ?? (Stream)raw;
            var buffer = ArrayPool<byte>.Shared.Rent(Math.Clamp(remaining, 8, 65536));
            try
            {
                while (remaining > 0)
                {
                    var block = buffer.AsSpan(0, Math.Min(remaining, buffer.Length));
                    stream.ReadExactly(block);
                    if (_big && stride > 1)
                        for (int j = 0; j < block.Length; j += stride) block.Slice(j, stride).Reverse();
                    w.Write(block);
                    remaining -= block.Length;
                }
                Require(stream.ReadByte() == -1);
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
            return;
        }
        switch ((char)type)
        {
            case 'S': case 'R':
                int length = Int32(ref p);
                String(w, Take(ref p, length), type == 'S' ? ModelValueType.String : ModelValueType.Blob);
                break;
            case 'F': case 'D':
                double d = type == 'F' ? BitConverter.Int32BitsToSingle(Int32(ref p)) : BitConverter.Int64BitsToDouble(Int64(ref p));
                Number(w, (long)d, d);
                break;
            default:
                long n = (char)type switch
                {
                    'C' or 'B' or 'Z' => Take(ref p, 1)[0],
                    'Y' => _big ? BinaryPrimitives.ReadInt16BigEndian(Take(ref p, 2)) : BinaryPrimitives.ReadInt16LittleEndian(Take(ref p, 2)),
                    'I' => Int32(ref p),
                    'L' => Int64(ref p),
                    _ => throw new InvalidDataException("Unknown FBX extension value."),
                };
                Number(w, n, n);
                break;
        }
    }

    private static void Number(BinaryWriter w, long integer, double number)
    {
        w.Write((byte)ModelValueType.Number);
        w.Write7BitEncodedInt64(integer);
        w.Write(number);
    }

    private static void String(BinaryWriter w, ReadOnlySpan<byte> bytes, ModelValueType kind)
    {
        w.Write((byte)kind);
        w.Write7BitEncodedInt(bytes.Length);
        w.Write(bytes);
    }

    private static bool IsArray(byte type) => (char)type is 'i' or 'l' or 'f' or 'd' or 'c' or 'b';
    private int Size(ref int p) => _wide ? checked((int)Int64(ref p)) : Int32(ref p);
    private int Int32(ref int p) => _big ? BinaryPrimitives.ReadInt32BigEndian(Take(ref p, 4))
        : BinaryPrimitives.ReadInt32LittleEndian(Take(ref p, 4));
    private long Int64(ref int p) => _big ? BinaryPrimitives.ReadInt64BigEndian(Take(ref p, 8))
        : BinaryPrimitives.ReadInt64LittleEndian(Take(ref p, 8));

    private ReadOnlySpan<byte> Take(ref int p, int size)
    {
        Require(size >= 0 && size <= _size - p);
        int start = p;
        p += size;
        return Bytes[start..p];
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidDataException("Invalid FBX property structure.");
    }
}
