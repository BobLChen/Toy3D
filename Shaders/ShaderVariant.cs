using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Silk.NET.Vulkan;

namespace Toy3D.Shaders;

// A resolved variant owns its layout and two file ranges. It never retains shader code or file handles.
public sealed partial class ShaderVariant
{
    private static ReadOnlySpan<byte> Magic => "T3DVAR02"u8;
    // Pass, properties, vertex/fragment layouts, vertex/fragment code.
    private const int References = 6;
    private const int RowBytes = References * sizeof(long) + SHA256.HashSizeInBytes;
    private const int MaxMetadata = 65535;
    private sealed record CodeRecord(string Hash, int Size, int PrefixBytes, int MetadataBytes);
    private sealed record Location(string Path, long Offset, CodeRecord Record);

    private readonly Location _vertex, _fragment;
    public ShaderInterface Interface { get; }
    public int Index => Interface.Definition.SelectedVariant;
    public bool IsDefault { get; }
    public int VertexBytes => _vertex.Record.Size;
    public int FragmentBytes => _fragment.Record.Size;

    private ShaderVariant(int defaultIndex, ShaderInterface metadata, Location vertex, Location fragment)
    {
        IsDefault = metadata.Definition.SelectedVariant == defaultIndex;
        _vertex = vertex;
        _fragment = fragment;
        Interface = metadata;
    }

    public static ShaderVariant Load(string stem, IReadOnlyCollection<string>? keywords = null) =>
        Read(stem, keywords, false, default);

    /// <summary>Offline check of every layout and distinct code range before shipping a shader.</summary>
    public static void VerifyArchive(string stem, CancellationToken token = default) =>
        Read(stem, null, true, token);

    private static ShaderVariant Read(string stem, IReadOnlyCollection<string>? keywords, bool verify, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        stem = Path.GetFullPath(stem);
        using var stream = Open(stem + ".variants");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var reader = new ArchiveReader(stem, stream, hash, stackalloc byte[SHA256.HashSizeInBytes],
            stackalloc long[References], verify);
        try
        {
            var first = reader.Resolve(keywords);
            if (verify) reader.Verify(first, token);
            return first;
        }
        catch (Exception ex) when (ex is JsonException or EndOfStreamException)
        {
            throw new InvalidDataException("Malformed shader variant data.", ex);
        }
        finally { reader.Release(); }
    }

    // One reader per operation. Runtime selection reads exactly one row and never
    // creates a cache. Offline verification shares the header and a limited set
    // of decoded records, retaining their exact bytes for every row hash.
    private ref struct ArchiveReader(string stem, FileStream stream, IncrementalHash hash, Span<byte> digest,
        Span<long> offsets, bool verify)
    {
        private readonly string _stem = stem;
        private readonly FileStream _stream = stream;
        private readonly IncrementalHash _hash = hash;
        private readonly Span<byte> _digest = digest;
        private readonly Span<long> _offsets = offsets;
        private readonly Dictionary<long, (byte[] Json, object Value)>? _cache = verify ? [] : null;
        private int _budget = 256 * 1024;
        private byte[]? _scratch;
        private ShaderDefinition _definition = null!;
        private long _rows, _records;

        public void Release()
        {
            if (_scratch != null) ArrayPool<byte>.Shared.Return(_scratch);
        }

        public ShaderVariant Resolve(IReadOnlyCollection<string>? keywords)
        {
            Span<byte> prefix = stackalloc byte[Magic.Length + sizeof(int)];
            _stream.ReadExactly(prefix);
            if (!prefix[..Magic.Length].SequenceEqual(Magic))
                throw new InvalidDataException("Unknown shader variant format.");
            int size = BinaryPrimitives.ReadInt32LittleEndian(prefix[Magic.Length..]);
            var block = ReadMetadata(_stream, ref _scratch, size, _digest.Length);
            var header = block[..size];
            SHA256.HashData(header, _digest);
            if (!block[size..].SequenceEqual(_digest))
                throw new InvalidDataException("Damaged shader definition.");
            _definition = Deserialize<ShaderDefinition>(header);
            _definition.Validate();
            _rows = _stream.Position;
            _records = _rows + _definition.VariantCount * RowBytes;
            return ReadRow(keywords == null ? _definition.SelectedVariant : _definition.VariantIndex(keywords));
        }

        private ShaderVariant ReadRow(int index)
        {
            if ((uint)index >= _definition.VariantCount) throw new InvalidDataException("Invalid shader variant index.");
            _stream.Position = _rows + index * RowBytes;
            Span<byte> row = stackalloc byte[RowBytes];
            _stream.ReadExactly(row);
            for (int i = 0; i < _offsets.Length; i++)
                _offsets[i] = BinaryPrimitives.ReadInt64LittleEndian(row[(i * sizeof(long))..]);
            AppendRowKey(_hash, _digest, index, _offsets);
            var selected = _definition with
            {
                SelectedVariant = index,
                Pass = Record<string>(0, out _),
                Properties = Record<ShaderProperty[]>(1, out _),
            };
            var vs = Record<ShaderStageInfo>(2, out _);
            var fs = Record<ShaderStageInfo>(3, out _);
            var vertex = Code(4, ".vert.spv");
            var fragment = Code(5, ".frag.spv");
            Span<byte> actual = stackalloc byte[SHA256.HashSizeInBytes];
            _hash.GetHashAndReset(actual);
            if (!row[(References * sizeof(long))..].SequenceEqual(actual))
                throw new InvalidDataException($"Damaged shader variant {index}.");
            var metadata = new ShaderInterface(selected, vs with { CodeHash = vertex.Record.Hash },
                fs with { CodeHash = fragment.Record.Hash });
            return new(_definition.SelectedVariant, metadata, vertex, fragment);
        }

        private T Record<T>(int slot, out long end) where T : class
        {
            long offset = _offsets[slot];
            if (_cache != null && _cache.TryGetValue(offset, out var entry))
            {
                if (entry.Value is not T value) throw new InvalidDataException("Unexpected shader record type.");
                _hash.AppendData(entry.Json);
                end = offset + sizeof(int) + entry.Json.Length;
                return value;
            }
            if (offset < _records || offset > _stream.Length - sizeof(int))
                throw new InvalidDataException("Invalid shader record offset.");
            _stream.Position = offset;
            Span<byte> length = stackalloc byte[sizeof(int)];
            _stream.ReadExactly(length);
            var json = ReadMetadata(_stream, ref _scratch, BinaryPrimitives.ReadInt32LittleEndian(length));
            _hash.AppendData(json);
            end = _stream.Position;
            var parsed = Deserialize<T>(json);
            if (_cache is { Count: < 512 } && json.Length <= _budget)
            {
                _cache.Add(offset, (json.ToArray(), parsed));
                _budget -= json.Length;
            }
            return parsed;
        }

        private Location Code(int slot, string suffix)
        {
            var record = Record<CodeRecord>(slot, out long end);
            if (record.Size is < 20 or > SpirvShader.MaxBytes || record.Size % 4 != 0 ||
                (uint)record.PrefixBytes > record.Size || (uint)record.MetadataBytes > SpirvShader.MaxBytes ||
                record.MetadataBytes == 0 && record.PrefixBytes != 0)
                throw new InvalidDataException("Invalid shader stage size.");
            return record.MetadataBytes == 0
                ? new(_stream.Name, end, record)
                : new(_stem + suffix, 0, record);
        }

        public void Verify(ShaderVariant first, CancellationToken token)
        {
            var modules = ShaderProgram.Load(_stem + ".vert.spv", _stem + ".frag.spv");
            if (!modules.Vertex.Matches(first.Interface))
                throw new InvalidDataException("Standalone modules do not match the default shader variant.");
            var checkedCode = new HashSet<(Location, ShaderStageFlags)>();
            int count = _definition.VariantCount;
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var variant = i == first.Index ? first : ReadRow(i);
                if (_definition.VariantIndex(variant.Interface.Definition.EnabledKeywords) != i)
                    throw new InvalidDataException("Inconsistent shader keyword index.");
                VerifyStage(variant._vertex, ShaderStageFlags.VertexBit, _stream);
                VerifyStage(variant._fragment, ShaderStageFlags.FragmentBit, _stream);
            }

            void VerifyStage(Location location, ShaderStageFlags stage, FileStream archive)
            {
                if (!checkedCode.Add((location, stage))) return;
                int length = location.Record.Size / sizeof(uint);
                var words = ArrayPool<uint>.Shared.Rent(length);
                try { ReadCode(location, words.AsSpan(0, length), stage, archive); }
                finally { ArrayPool<uint>.Shared.Return(words); }
            }
        }
    }

    public void ReadVertex(Span<uint> words) => ReadCode(_vertex, words, ShaderStageFlags.VertexBit);
    public void ReadFragment(Span<uint> words) => ReadCode(_fragment, words, ShaderStageFlags.FragmentBit);

    private static void ReadCode(Location location, Span<uint> words, ShaderStageFlags expected, FileStream? archive = null)
    {
        var bytes = MemoryMarshal.AsBytes(words);
        var stage = location.Record;
        if (!BitConverter.IsLittleEndian || bytes.Length != stage.Size)
            throw new ArgumentException("Expected an exact-sized little-endian SPIR-V buffer.", nameof(words));
        using var owned = archive == null || stage.MetadataBytes != 0 ? Open(location.Path) : null;
        var stream = owned ?? archive!;
        if (stream.Length - location.Offset < bytes.Length ||
            stage.MetadataBytes != 0 && stream.Length != bytes.Length + stage.MetadataBytes)
            throw new InvalidDataException("Unexpected shader code length.");
        stream.Position = location.Offset;
        // Default SPIR-V is also a standalone asset. Skip its embedded default interface:
        // this stage can be shared by a different combination with different parameters.
        if (stage.MetadataBytes != 0)
        {
            stream.ReadExactly(bytes[..stage.PrefixBytes]);
            stream.Position += stage.MetadataBytes;
        }
        stream.ReadExactly(bytes[stage.PrefixBytes..]);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != stage.Hash ||
            SpirvShader.Inspect(words).Stage != expected)
            throw new InvalidDataException($"Damaged or mismatched {expected} code.");
    }

    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.RandomAccess);

    // Reuse one bounded buffer for the header and selected metadata. Deserialize each
    // record before overwriting it, without prefetching any adjacent SPIR-V payload.
    private static ReadOnlySpan<byte> ReadMetadata(Stream stream, ref byte[]? scratch, int size, int trailer = 0)
    {
        if (size is <= 0 or > MaxMetadata) throw new InvalidDataException("Invalid shader metadata size.");
        int length = size + trailer;
        if (scratch == null || scratch.Length < length)
        {
            var next = ArrayPool<byte>.Shared.Rent(length);
            if (scratch != null) ArrayPool<byte>.Shared.Return(scratch);
            scratch = next;
        }
        stream.ReadExactly(scratch.AsSpan(0, length));
        return scratch.AsSpan(0, length);
    }

    private static T Deserialize<T>(ReadOnlySpan<byte> json) where T : class =>
        JsonSerializer.Deserialize<T>(json, SpirvShader.Options) ?? throw new InvalidDataException("Missing shader metadata.");

    private static void AppendRowKey(IncrementalHash hash, ReadOnlySpan<byte> digest, int index, ReadOnlySpan<long> offsets)
    {
        hash.AppendData(digest);
        Span<byte> table = stackalloc byte[sizeof(int) + References * sizeof(long)];
        BinaryPrimitives.WriteInt32LittleEndian(table, index);
        for (int i = 0; i < References; i++)
            BinaryPrimitives.WriteInt64LittleEndian(table[(sizeof(int) + i * sizeof(long))..], offsets[i]);
        hash.AppendData(table);
    }
}
