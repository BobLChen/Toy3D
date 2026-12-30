using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;
using System.Text;

namespace Toy3D.Assets;

/// <summary>Little-endian, independently addressable fields. Streams are borrowed and relative to the current position.</summary>
public static class AssetFile
{
    public const int BlockSize = 128 * 1024;
    public const int MaxFields = 4096;
    internal const int Header = 12, FieldHeader = 16;
    internal static readonly UTF8Encoding Utf8 = new(false, true);

    public static void Write(Stream output, AssetKind kind, Action<AssetWriter> encode, byte minorVersion = 0)
    {
        if (!output.CanSeek || !output.CanWrite || !Enum.IsDefined(kind)) throw new ArgumentException("Invalid asset output.");
        long start = output.Position;
        using var writer = new BinaryWriter(output, Utf8, true);
        writer.Write("T3DA"u8);
        writer.Write((byte)1);
        writer.Write(minorVersion);
        writer.Write((ushort)kind);
        writer.Write(0);
        var fields = new AssetWriter(writer, start);
        encode(fields);
        long end = output.Position;
        output.Position = start + 8;
        writer.Write(fields.Count);
        output.Position = end;
    }

    public static byte[] Encode(AssetKind kind, Action<AssetWriter> encode)
    {
        using var buffer = new MemoryStream();
        Write(buffer, kind, encode);
        return buffer.ToArray();
    }

    public static AssetReader Open(Stream stream, AssetKind kind, long? length = null) =>
        new(stream, kind, length ?? (stream.Length - stream.Position));

    internal static void Check(bool valid)
    {
        if (!valid) throw new InvalidDataException("Invalid, damaged or unsupported asset field.");
    }

    internal static void ReadExactly(Stream input, Span<byte> bytes)
    {
        try { input.ReadExactly(bytes); }
        catch (EndOfStreamException e) { throw new InvalidDataException("Truncated asset.", e); }
    }

    public static void WriteGuid(this BinaryWriter writer, Guid value)
    {
        Span<byte> bytes = stackalloc byte[16];
        value.TryWriteBytes(bytes);
        writer.Write(bytes);
    }

    public static Guid ReadGuid(this BinaryReader reader)
    {
        Span<byte> bytes = stackalloc byte[16];
        reader.BaseStream.ReadExactly(bytes);
        return new(bytes);
    }

    public static int Count(this BinaryReader reader, int maximum, int minimumBytes = 1)
    {
        int value = reader.Read7BitEncodedInt();
        Check(value >= 0 && value <= maximum && minimumBytes >= 1 &&
            value <= (reader.BaseStream.Length - reader.BaseStream.Position) / minimumBytes);
        return value;
    }

    public static string Text(this BinaryReader reader, int maxBytes = 1024 * 1024)
    {
        int size = reader.Count(maxBytes);
        byte[]? rented = null;
        Span<byte> bytes = size <= 256 ? stackalloc byte[size] : (rented = ArrayPool<byte>.Shared.Rent(size)).AsSpan(0, size);
        try
        {
            reader.BaseStream.ReadExactly(bytes);
            return Utf8.GetString(bytes);
        }
        finally { if (rented != null) ArrayPool<byte>.Shared.Return(rented); }
    }
}

public sealed class AssetWriter
{
    private readonly BinaryWriter _writer;
    private readonly long _start;
    private readonly HashSet<ushort> _ids = [];
    private long _total;
    internal int Count => _ids.Count;
    internal AssetWriter(BinaryWriter writer, long start) => (_writer, _start) = (writer, start);

    public void Field(ushort id, Action<BinaryWriter> write, bool required = true, bool compress = true) =>
        WriteField(id, write, default, required, compress);

    public void Bytes(ushort id, ReadOnlySpan<byte> data, bool required = true, bool compress = true) =>
        WriteField(id, null, data, required, compress);

    private void WriteField(ushort id, Action<BinaryWriter>? write, ReadOnlySpan<byte> data, bool required, bool compress)
    {
        AssetFile.Check(id > 0 && Count < AssetFile.MaxFields && _ids.Add(id));
        Stream output = _writer.BaseStream;
        long header = output.Position;
        _writer.Write(id);
        _writer.Write((ushort)(required ? 1 : 0));
        _writer.Write(0L);
        _writer.Write(0u);
        using var block = new AssetBlocks(output, compress, null);
        if (write == null) block.Write(data);
        else using (var payload = new BinaryWriter(block, AssetFile.Utf8, true)) write(payload);
        block.Finish();
        long end = output.Position;
        _total += block.Position;
        AssetFile.Check(_total <= ProjectPaths.MaxFile && end - _start <= ProjectPaths.MaxFile);
        output.Position = header + 4;
        _writer.Write((int)block.Position);
        _writer.Write(checked((int)(end - header - AssetFile.FieldHeader)));
        _writer.Write(block.Checksum);
        output.Position = end;
    }
}

/// <summary>Scans only field headers. Check known required tags before reading optional data.</summary>
public sealed class AssetReader
{
    internal readonly record struct Entry(long Offset, int Size, int Stored, uint Checksum, bool Required);
    private readonly Dictionary<ushort, Entry> _fields = [];
    private readonly Stream _stream;
    public byte MinorVersion { get; }
    public IEnumerable<ushort> Fields => _fields.Keys;
    public bool Has(ushort id) => _fields.ContainsKey(id);
    public int Size(ushort id) => Get(id).Size;

    internal AssetReader(Stream stream, AssetKind kind, long length)
    {
        _stream = stream;
        AssetFile.Check(stream.CanRead && stream.CanSeek && length is >= AssetFile.Header and <= ProjectPaths.MaxFile &&
            length <= stream.Length - stream.Position);
        long end = stream.Position + length;
        Span<byte> buffer = stackalloc byte[AssetFile.FieldHeader];
        AssetFile.ReadExactly(stream, buffer[..AssetFile.Header]);
        AssetFile.Check(buffer[..4].SequenceEqual("T3DA"u8) && buffer[4] == 1 &&
            BinaryPrimitives.ReadUInt16LittleEndian(buffer[6..]) == (ushort)kind);
        MinorVersion = buffer[5];
        int fields = BinaryPrimitives.ReadInt32LittleEndian(buffer[8..]);
        AssetFile.Check(fields is >= 0 and <= AssetFile.MaxFields);
        long total = 0;
        for (int i = 0; i < fields; i++)
        {
            AssetFile.Check(end - stream.Position >= buffer.Length);
            AssetFile.ReadExactly(stream, buffer);
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(buffer);
            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(buffer[2..]);
            int size = BinaryPrimitives.ReadInt32LittleEndian(buffer[4..]);
            int stored = BinaryPrimitives.ReadInt32LittleEndian(buffer[8..]);
            uint checksum = BinaryPrimitives.ReadUInt32LittleEndian(buffer[12..]);
            total += size;
            AssetFile.Check(id > 0 && flags <= 1 && size >= 0 && total <= ProjectPaths.MaxFile &&
                stored >= 0 && stored <= end - stream.Position && (size == 0) == (stored == 0) &&
                _fields.TryAdd(id, new(stream.Position, size, stored, checksum, flags != 0)));
            stream.Position += stored;
        }
        AssetFile.Check(stream.Position == end);
    }

    public void Expect(params ReadOnlySpan<ushort> known)
    {
        foreach (var (id, info) in _fields)
            if (info.Required && !known.Contains(id)) throw new InvalidDataException($"Unknown required field {id}.");
    }

    private Entry Get(ushort id) => _fields.TryGetValue(id, out var entry)
        ? entry : throw new InvalidDataException($"Missing asset field {id}.");

    public T Read<T>(ushort id, Func<BinaryReader, T> read)
    {
        var entry = Get(id);
        _stream.Position = entry.Offset;
        using var blocks = new AssetBlocks(_stream, false, entry);
        using var reader = new BinaryReader(blocks, AssetFile.Utf8, true);
        try
        {
            var result = read(reader);
            blocks.Finish();
            return result;
        }
        catch (Exception e) when (e is EndOfStreamException or FormatException or OverflowException or DecoderFallbackException)
        {
            throw new InvalidDataException($"Corrupt asset field {id}.", e);
        }
    }

    public byte[] Bytes(ushort id) => Read(id, reader =>
    {
        var bytes = GC.AllocateUninitializedArray<byte>(Size(id));
        reader.BaseStream.ReadExactly(bytes);
        return bytes;
    });
}

// Blocks do not cross field boundaries. A raw block is stored whenever Brotli fails to reduce the size.
internal sealed class AssetBlocks(Stream file, bool compress, AssetReader.Entry? entry) : Stream
{
    private byte[]? _plain, _packed;
    private int _index, _available;
    private long _position;
    private readonly Crc32 _crc = new();
    public uint Checksum => _crc.GetCurrentHashAsUInt32();
    public override long Length => entry?.Size ?? _position;
    public override long Position { get => _position; set => throw new NotSupportedException(); }
    public override bool CanSeek => false;
    public override bool CanRead => entry.HasValue;
    public override bool CanWrite => !CanRead;
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    private static byte[] Buffer(ref byte[]? buffer, int bytes, int preserve = 0)
    {
        if (buffer != null && buffer.Length >= bytes) return buffer;
        var next = ArrayPool<byte>.Shared.Rent(Math.Max(64, bytes));
        if (buffer != null)
        {
            buffer.AsSpan(0, preserve).CopyTo(next);
            ArrayPool<byte>.Shared.Return(buffer);
        }
        return buffer = next;
    }

    public override void WriteByte(byte value) => Write(new ReadOnlySpan<byte>(in value));
    public override int ReadByte()
    {
        Span<byte> single = stackalloc byte[1];
        return Read(single) == 1 ? single[0] : -1;
    }

    public override void Write(ReadOnlySpan<byte> source)
    {
        if (!CanWrite) throw new NotSupportedException();
        AssetFile.Check(source.Length <= ProjectPaths.MaxFile - _position);
        _position += source.Length;
        while (!source.IsEmpty)
        {
            if (_index == 0 && source.Length >= AssetFile.BlockSize)
            {
                Store(source[..AssetFile.BlockSize]);
                source = source[AssetFile.BlockSize..];
                continue;
            }
            int n = Math.Min(source.Length, AssetFile.BlockSize - _index);
            source[..n].CopyTo(Buffer(ref _plain, _index + n, _index).AsSpan(_index));
            source = source[n..];
            _index += n;
            if (_index == AssetFile.BlockSize) FlushBlock();
        }
    }

    private void FlushBlock()
    {
        if (_index > 0) Store(_plain.AsSpan(0, _index));
        _index = 0;
    }

    private void Store(ReadOnlySpan<byte> source)
    {
        _crc.Append(source);
        ReadOnlySpan<byte> data = source;
        if (compress && source.Length > 32 &&
            BrotliEncoder.TryCompress(source, Buffer(ref _packed, source.Length).AsSpan(0, source.Length - 1), out int n, 4, 17))
            data = _packed.AsSpan(0, n);
        Span<byte> header = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, data.Length);
        file.Write(header);
        file.Write(data);
    }

    public override int Read(Span<byte> target)
    {
        if (!CanRead) throw new NotSupportedException();
        int initial = target.Length;
        while (!target.IsEmpty && _position < Length)
        {
            if (_index == _available)
            {
                int size = (int)Math.Min(AssetFile.BlockSize, Length - _position);
                if (target.Length >= size)
                {
                    Load(target[..size]);
                    target = target[size..];
                    _position += size;
                    continue;
                }
                _available = size;
                _index = 0;
                Load(Buffer(ref _plain, size).AsSpan(0, size));
            }
            int n = Math.Min(target.Length, _available - _index);
            _plain.AsSpan(_index, n).CopyTo(target);
            target = target[n..];
            _index += n;
            _position += n;
        }
        return initial - target.Length;
    }

    private void Load(Span<byte> target)
    {
        var info = entry!.Value;
        long end = info.Offset + info.Stored;
        Span<byte> header = stackalloc byte[4];
        AssetFile.Check(end - file.Position >= 4);
        file.ReadExactly(header);
        int n = BinaryPrimitives.ReadInt32LittleEndian(header);
        AssetFile.Check(n > 0 && n <= target.Length && n <= end - file.Position);
        if (n == target.Length) file.ReadExactly(target);
        else
        {
            var bytes = Buffer(ref _packed, n).AsSpan(0, n);
            file.ReadExactly(bytes);
            using var decoder = new BrotliDecoder();
            var result = decoder.Decompress(bytes, target, out int consumed, out int written);
            AssetFile.Check(result == OperationStatus.Done && written == target.Length && consumed == n);
        }
        _crc.Append(target);
    }

    public void Finish()
    {
        if (entry is { } e)
            AssetFile.Check(_position == Length && file.Position == e.Offset + e.Stored && Checksum == e.Checksum);
        else FlushBlock();
    }

    protected override void Dispose(bool disposing)
    {
        if (_plain != null) ArrayPool<byte>.Shared.Return(_plain);
        if (_packed != null) ArrayPool<byte>.Shared.Return(_packed);
        _plain = _packed = null;
        base.Dispose(disposing);
    }
}
