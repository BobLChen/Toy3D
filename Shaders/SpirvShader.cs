using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Silk.NET.Vulkan;

namespace Toy3D.Shaders;

// Each stage is independently valid SPIR-V. The same versioned record in both stages
// identifies the complete variant, including the hashes of the original compiler output.
public sealed class SpirvShader
{
    internal const int MaxBytes = 16 * 1024 * 1024;
    private const int HeaderWords = 5;
    private const ushort OpEntryPoint = 15, OpModuleProcessed = 330;
    private static ReadOnlySpan<byte> Marker => "Toy3D/2 "u8;
    internal static readonly JsonSerializerOptions Options = new()
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 16,
    };

    private sealed record Record(ShaderDefinition Definition, ShaderStageInfo Vertex, ShaderStageInfo Fragment);

    public ShaderInterface Interface { get; }
    public ShaderStageFlags Stage { get; }
    public uint[] Words { get; }
    internal string InterfaceHash { get; }

    private SpirvShader(ShaderInterface metadata, ShaderStageFlags stage, uint[] words, string hash)
    {
        Interface = metadata;
        Stage = stage;
        Words = words;
        InterfaceHash = hash;
    }

    private static byte[] Serialize(ShaderInterface metadata) =>
        JsonSerializer.SerializeToUtf8Bytes(new Record(metadata.Definition, metadata.Vertex, metadata.Fragment), Options);

    internal bool Matches(ShaderInterface metadata) =>
        InterfaceHash == Convert.ToHexString(SHA256.HashData(Serialize(metadata)));

    public static byte[] Pack(ReadOnlySpan<byte> code, ShaderInterface metadata)
    {
        var words = WordsOf(code);
        var (stage, offset, count) = Inspect(words);
        if (count != 0) throw new InvalidDataException("Already packed SPIR-V.");
        var expected = stage == ShaderStageFlags.VertexBit ? metadata.Vertex : metadata.Fragment;
        if (expected.CodeHash != Convert.ToHexString(SHA256.HashData(code)))
            throw new InvalidDataException("Shader interface was generated for different code.");

        var json = Serialize(metadata);
        var checksum = Convert.ToHexString(SHA256.HashData(json));
        var length = Marker.Length + checksum.Length + json.Length + 1;
        if (length > 65535) throw new InvalidDataException("Shader interface exceeds 65535 bytes.");
        var wordCount = 1 + (length + 3) / 4;
        var output = new byte[code.Length + wordCount * 4];
        if (output.Length > MaxBytes) throw new InvalidDataException("Packed SPIR-V exceeds 16 MB.");
        var result = MemoryMarshal.Cast<byte, uint>(output.AsSpan());
        words[..offset].CopyTo(result);
        result[offset] = (uint)(wordCount << 16) | OpModuleProcessed;
        var record = MemoryMarshal.AsBytes(result.Slice(offset + 1, wordCount - 1));
        Marker.CopyTo(record);
        System.Text.Encoding.ASCII.GetBytes(checksum, record[Marker.Length..]);
        json.CopyTo(record[(Marker.Length + checksum.Length)..]);
        words[offset..].CopyTo(result[(offset + wordCount)..]);
        return output;
    }

    public static SpirvShader Load(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is < HeaderWords * 4 or > MaxBytes || stream.Length % 4 != 0)
            throw new InvalidDataException($"Invalid SPIR-V size in '{path}'.");
        var words = new uint[stream.Length / 4];
        stream.ReadExactly(MemoryMarshal.AsBytes(words.AsSpan()));
        return Read(words);
    }

    public static SpirvShader Read(ReadOnlySpan<byte> bytes) => Read(WordsOf(bytes).ToArray());

    private static SpirvShader Read(uint[] words)
    {
        var (stage, offset, count) = Inspect(words);
        if (count == 0) throw new InvalidDataException("Missing Toy3D interface in SPIR-V.");
        var text = MemoryMarshal.AsBytes(words.AsSpan(offset + 1, count - 1))[Marker.Length..];
        var end = text.IndexOf((byte)0);
        if (end <= 64 || end > 65535 || text.Length - end > 4 || text[end..].ContainsAnyExcept((byte)0))
            throw new InvalidDataException("Malformed shader interface.");
        var json = text[64..end];
        var hash = Convert.ToHexString(SHA256.HashData(json));
        if (!text[..64].SequenceEqual(System.Text.Encoding.ASCII.GetBytes(hash)))
            throw new InvalidDataException("Damaged shader interface.");

        Record record;
        try
        {
            record = JsonSerializer.Deserialize<Record>(json, Options)
                ?? throw new InvalidDataException("Empty shader interface.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Invalid shader interface data.", ex);
        }

        var info = new ShaderInterface(record.Definition, record.Vertex, record.Fragment);
        var expected = stage == ShaderStageFlags.VertexBit ? info.Vertex : info.Fragment;
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        digest.AppendData(MemoryMarshal.AsBytes(words.AsSpan(0, offset)));
        digest.AppendData(MemoryMarshal.AsBytes(words.AsSpan(offset + count)));
        if (Convert.ToHexString(digest.GetHashAndReset()) != expected.CodeHash)
            throw new InvalidDataException("SPIR-V code changed after packing.");
        return new(info, stage, words, hash);
    }

    private static ReadOnlySpan<uint> WordsOf(ReadOnlySpan<byte> bytes)
    {
        if (!BitConverter.IsLittleEndian || bytes.Length > MaxBytes || bytes.Length % 4 != 0)
            throw new InvalidDataException("Expected word-aligned little-endian SPIR-V.");
        return MemoryMarshal.Cast<byte, uint>(bytes);
    }

    internal static (ShaderStageFlags Stage, int Offset, int Count) Inspect(ReadOnlySpan<uint> words)
    {
        if (words.Length < HeaderWords || words[0] != 0x07230203 || words[1] != 0x00010600 || words[4] != 0)
            throw new InvalidDataException("Expected SPIR-V 1.6.");
        ShaderStageFlags stage = 0;
        int offset = 0, count = 0;
        for (int i = HeaderWords, size; i < words.Length; i += size)
        {
            size = (int)(words[i] >> 16);
            var op = (ushort)words[i];
            if (size == 0 || size > words.Length - i) throw new InvalidDataException("Invalid SPIR-V instruction.");
            if (op == OpEntryPoint)
            {
                if (stage != 0 || size < 5 || words[i + 3] != 0x6e69616d || (byte)words[i + 4] != 0)
                    throw new InvalidDataException("Expected a single main entry point.");
                stage = words[i + 1] switch
                {
                    0 => ShaderStageFlags.VertexBit,
                    4 => ShaderStageFlags.FragmentBit,
                    _ => throw new InvalidDataException("Unsupported execution model."),
                };
            }
            // Insert at the end of debug instructions, before annotations and types.
            if (offset == 0 && op is not (2 or 3 or 4 or 5 or 6 or 7 or 10 or 11 or 14 or 15 or 16 or 17 or 331 or OpModuleProcessed))
                offset = i;
            if (op == OpModuleProcessed && MemoryMarshal.AsBytes(words.Slice(i + 1, size - 1)).StartsWith(Marker))
            {
                if (offset != 0) throw new InvalidDataException("Duplicate or misplaced shader interface.");
                (offset, count) = (i, size);
            }
        }
        if (stage == 0 || offset == 0) throw new InvalidDataException("Incomplete SPIR-V.");
        return (stage, offset, count);
    }
}

public sealed record ShaderProgram(SpirvShader Vertex, SpirvShader Fragment)
{
    public ShaderInterface Interface => Vertex.Interface;

    public static ShaderProgram Load(string vertexPath, string fragmentPath)
    {
        var vertex = SpirvShader.Load(vertexPath);
        var fragment = SpirvShader.Load(fragmentPath);
        if (vertex.Stage != ShaderStageFlags.VertexBit || fragment.Stage != ShaderStageFlags.FragmentBit ||
            vertex.InterfaceHash != fragment.InterfaceHash)
            throw new InvalidDataException("Expected matching vertex and fragment modules from one shader variant.");
        return new(vertex, fragment);
    }
}
