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
        using var reader = new BinaryReader(stream);
        try
        {
            if (!reader.ReadBytes(Magic.Length).AsSpan().SequenceEqual(Magic))
                throw new InvalidDataException("Unknown shader variant format.");
            var header = ReadMetadata(reader);
            var digest = SHA256.HashData(header);
            if (!reader.ReadBytes(digest.Length).AsSpan().SequenceEqual(digest))
                throw new InvalidDataException("Damaged shader definition.");
            var definition = Deserialize<ShaderDefinition>(header);
            definition.Validate();
            int index = keywords == null ? definition.SelectedVariant : definition.VariantIndex(keywords);

            // Direct lookup. Never read other rows, reflection records or bytecode to resolve a variant.
            long start = stream.Position + definition.VariantCount * RowBytes;
            stream.Position += index * RowBytes;
            var offsets = new long[References];
            for (int i = 0; i < offsets.Length; i++) offsets[i] = reader.ReadInt64();
            var expected = reader.ReadBytes(SHA256.HashSizeInBytes);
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
            if (!expected.AsSpan().SequenceEqual(hash.GetHashAndReset()))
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
                var json = ReadMetadata(reader);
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

    private static byte[] ReadMetadata(BinaryReader reader)
    {
        int size = reader.ReadInt32();
        if (size is <= 0 or > MaxMetadata) throw new InvalidDataException("Invalid shader metadata size.");
        var bytes = new byte[size];
        reader.BaseStream.ReadExactly(bytes);
        return bytes;
    }

    private static T Deserialize<T>(byte[] json) where T : class =>
        JsonSerializer.Deserialize<T>(json, SpirvShader.Options) ?? throw new InvalidDataException("Missing shader metadata.");

    private static IncrementalHash BeginRowHash(byte[] digest, int index, long[] offsets)
    {
        var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(digest);
        hash.AppendData(BitConverter.GetBytes(index));
        foreach (long offset in offsets) hash.AppendData(BitConverter.GetBytes(offset));
        return hash;
    }
}
