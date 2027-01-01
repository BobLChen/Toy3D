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

    public static ShaderVariant Load(string stem, IReadOnlyCollection<string>? keywords = null)
    {
        stem = Path.GetFullPath(stem);
        var path = stem + ".variants";
        using var stream = Open(path);
        byte[]? scratch = null;
        try
        {
            Span<byte> prefix = stackalloc byte[Magic.Length + sizeof(int)];
            stream.ReadExactly(prefix);
            if (!prefix[..Magic.Length].SequenceEqual(Magic))
                throw new InvalidDataException("Unknown shader variant format.");
            Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
            int size = BinaryPrimitives.ReadInt32LittleEndian(prefix[Magic.Length..]);
            var block = ReadMetadata(stream, ref scratch, size, digest.Length);
            var header = block[..size];
            SHA256.HashData(header, digest);
            if (!block[size..].SequenceEqual(digest))
                throw new InvalidDataException("Damaged shader definition.");
            var definition = Deserialize<ShaderDefinition>(header);
            definition.Validate();
            int index = keywords == null ? definition.SelectedVariant : definition.VariantIndex(keywords);

            // Direct lookup. Never read other rows, reflection records or bytecode to resolve a variant.
            long start = stream.Position + definition.VariantCount * RowBytes;
            stream.Position += index * RowBytes;
            Span<byte> row = stackalloc byte[RowBytes];
            stream.ReadExactly(row);
            var offsets = new long[References];
            for (int i = 0; i < offsets.Length; i++)
                offsets[i] = BinaryPrimitives.ReadInt64LittleEndian(row[(i * sizeof(long))..]);
            using var hash = BeginRowHash(digest, index, offsets);
            var selected = definition.Variant(index) with
            {
                Pass = Read<string>(0),
                Properties = Read<ShaderProperty[]>(1),
            };
            var vs = Read<ShaderStageInfo>(2);
            var fs = Read<ShaderStageInfo>(3);
            var vertex = ReadCodeLocation(4, ".vert.spv");
            var fragment = ReadCodeLocation(5, ".frag.spv");
            hash.GetHashAndReset(digest);
            if (!row[(References * sizeof(long))..].SequenceEqual(digest))
                throw new InvalidDataException($"Damaged shader variant {index}.");
            var metadata = new ShaderInterface(selected, vs with { CodeHash = vertex.Record.Hash },
                fs with { CodeHash = fragment.Record.Hash });
            return new(definition.SelectedVariant, metadata, vertex, fragment);

            T Read<T>(int slot) where T : class
            {
                long offset = offsets[slot];
                if (offset < start || offset > stream.Length - sizeof(int))
                    throw new InvalidDataException("Invalid shader record offset.");
                stream.Position = offset;
                Span<byte> length = stackalloc byte[sizeof(int)];
                stream.ReadExactly(length);
                var json = ReadMetadata(stream, ref scratch, BinaryPrimitives.ReadInt32LittleEndian(length));
                hash.AppendData(json);
                return Deserialize<T>(json);
            }

            Location ReadCodeLocation(int slot, string suffix)
            {
                var record = Read<CodeRecord>(slot);
                if (record.Size is < 20 or > SpirvShader.MaxBytes || record.Size % 4 != 0 ||
                    (uint)record.PrefixBytes > record.Size || (uint)record.MetadataBytes > SpirvShader.MaxBytes ||
                    record.MetadataBytes == 0 && record.PrefixBytes != 0)
                    throw new InvalidDataException("Invalid shader stage size.");
                return record.MetadataBytes == 0
                    ? new(path, stream.Position, record)
                    : new(stem + suffix, 0, record);
            }
        }
        catch (Exception ex) when (ex is JsonException or EndOfStreamException)
        {
            throw new InvalidDataException("Malformed shader variant data.", ex);
        }
        finally
        {
            if (scratch != null) ArrayPool<byte>.Shared.Return(scratch);
        }
    }

    /// <summary>Offline check of every layout and distinct code range before shipping a shader.</summary>
    public static void VerifyArchive(string stem, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var first = Load(stem);
        var definition = first.Interface.Definition;
        var modules = ShaderProgram.Load(stem + ".vert.spv", stem + ".frag.spv");
        if (!modules.Vertex.Matches(first.Interface))
            throw new InvalidDataException("Standalone modules do not match the default shader variant.");
        var checkedCode = new HashSet<(Location, ShaderStageFlags)>();
        int count = definition.VariantCount;
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            var variant = i == first.Index ? first : Load(stem, definition.Variant(i).EnabledKeywords);
            if (variant.Index != i) throw new InvalidDataException("Inconsistent shader keyword index.");
            Verify(variant._vertex, ShaderStageFlags.VertexBit);
            Verify(variant._fragment, ShaderStageFlags.FragmentBit);
        }

        void Verify(Location location, ShaderStageFlags stage)
        {
            if (!checkedCode.Add((location, stage))) return;
            int length = location.Record.Size / sizeof(uint);
            var words = ArrayPool<uint>.Shared.Rent(length);
            try { ReadCode(location, words.AsSpan(0, length), stage); }
            finally { ArrayPool<uint>.Shared.Return(words); }
        }
    }

    public void ReadVertex(Span<uint> words) => ReadCode(_vertex, words, ShaderStageFlags.VertexBit);
    public void ReadFragment(Span<uint> words) => ReadCode(_fragment, words, ShaderStageFlags.FragmentBit);

    private static void ReadCode(Location location, Span<uint> words, ShaderStageFlags expected)
    {
        var bytes = MemoryMarshal.AsBytes(words);
        var stage = location.Record;
        if (!BitConverter.IsLittleEndian || bytes.Length != stage.Size)
            throw new ArgumentException("Expected an exact-sized little-endian SPIR-V buffer.", nameof(words));
        using var stream = Open(location.Path);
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

    private static IncrementalHash BeginRowHash(ReadOnlySpan<byte> digest, int index, ReadOnlySpan<long> offsets)
    {
        var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(digest);
        Span<byte> table = stackalloc byte[sizeof(int) + References * sizeof(long)];
        BinaryPrimitives.WriteInt32LittleEndian(table, index);
        for (int i = 0; i < References; i++)
            BinaryPrimitives.WriteInt64LittleEndian(table[(sizeof(int) + i * sizeof(long))..], offsets[i]);
        hash.AppendData(table);
        return hash;
    }
}
