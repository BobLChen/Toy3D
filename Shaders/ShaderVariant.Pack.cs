using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Toy3D.Shaders;

public sealed record ShaderBytecode(ShaderStageInfo Info, byte[] Code);
public sealed record ShaderVariantStats(int Variants, int UniqueStages, int PropertySets, int StageLayouts,
    long TotalBytes, long UniqueBytes);

public sealed partial class ShaderVariant
{
    private sealed record Stored(long Offset, byte[] Metadata);

    // Default modules live in the two standalone files. All other code follows its archive record.
    private sealed record StoredStage(Stored Record, int Size, int Prefix, byte[]? Standalone)
    {
        public bool Matches(Stream archive, ReadOnlySpan<byte> code)
        {
            if (code.Length != Size) return false;
            if (Standalone != null)
                return code[..Prefix].SequenceEqual(Standalone.AsSpan(0, Prefix)) &&
                    code[Prefix..].SequenceEqual(Standalone.AsSpan(Standalone.Length - (Size - Prefix)));

            // Verify exact bytes on a digest hit without retaining all compiled variants.
            long end = archive.Position;
            try
            {
                archive.Position = Record.Offset + sizeof(int) + Record.Metadata.Length;
                Span<byte> scratch = stackalloc byte[4096];
                while (!code.IsEmpty)
                {
                    var block = scratch[..Math.Min(code.Length, scratch.Length)];
                    archive.ReadExactly(block);
                    if (!code[..block.Length].SequenceEqual(block)) return false;
                    code = code[block.Length..];
                }
                return true;
            }
            finally { archive.Position = end; }
        }
    }

    // The default pair stays independently usable as standard SPIR-V. The archive contains
    // one fixed-size row per combination. Parameters, stage layouts and SPIR-V each have their own index.
    public static ShaderVariantStats Pack(string stem, ShaderDefinition definition,
        Func<ShaderDefinition, (ShaderDefinition Active, ShaderBytecode Vertex, ShaderBytecode Fragment)> compile)
    {
        definition.Validate();
        var count = definition.VariantCount;
        var header = Serialize(definition);
        var digest = SHA256.HashData(header);
        var records = new Dictionary<string, Stored>(StringComparer.Ordinal);
        var stages = new Dictionary<string, StoredStage>(StringComparer.Ordinal);
        int properties = 0, layouts = 0;
        long total = 0, unique = 0;
        var path = stem + ".variants";
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        byte[]? vertexFile = null, fragmentFile = null;
        try
        {
            using (var writer = new BinaryWriter(new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None)))
            {
                writer.Write(Magic);
                writer.Write(header.Length);
                writer.Write(header);
                writer.Write(digest);
                long table = writer.BaseStream.Position;
                writer.BaseStream.Position += count * RowBytes;
                using var rowHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var row = new Stored[References];
                Span<long> offsets = stackalloc long[References];
                Span<byte> checksum = stackalloc byte[SHA256.HashSizeInBytes];
                // Store the standalone default modules first, even when a build selected a nonzero row.
                for (int n = 0; n < count; n++)
                {
                    int i = (definition.SelectedVariant + n) % count;
                    var selected = definition.Variant(i);
                    try
                    {
                        var (active, vertex, fragment) = compile(selected);
                        var layout = new ShaderInterface(active, vertex.Info, fragment.Info);
                        if (n == 0)
                        {
                            vertexFile = SpirvShader.Pack(vertex.Code, layout);
                            fragmentFile = SpirvShader.Pack(fragment.Code, layout);
                        }
                        row[0] = Store(active.Pass);
                        row[1] = Store(active.Properties);
                        row[2] = Store(vertex.Info with { CodeHash = "" });
                        row[3] = Store(fragment.Info with { CodeHash = "" });
                        row[4] = StoreCode(vertex, n == 0 ? vertexFile : null);
                        row[5] = StoreCode(fragment, n == 0 ? fragmentFile : null);
                        for (int j = 0; j < row.Length; j++) offsets[j] = row[j].Offset;
                        long end = writer.BaseStream.Position;
                        writer.BaseStream.Position = table + i * RowBytes;
                        AppendRowKey(rowHash, digest, i, offsets);
                        foreach (var item in row)
                        {
                            writer.Write(item.Offset);
                            rowHash.AppendData(item.Metadata);
                        }
                        rowHash.GetHashAndReset(checksum);
                        writer.Write(checksum);
                        writer.BaseStream.Position = end;
                    }
                    catch (InvalidDataException ex)
                    {
                        var keywords = string.Join(", ", selected.EnabledKeywords);
                        throw new InvalidDataException($"Shader variant [{keywords}]: {ex.Message}", ex);
                    }
                }

                Stored Store<T>(T value)
                {
                    var metadata = Serialize(value);
                    var key = Convert.ToHexString(SHA256.HashData(metadata));
                    if (records.TryGetValue(key, out var existing))
                    {
                        if (!metadata.AsSpan().SequenceEqual(existing.Metadata))
                            throw new InvalidDataException("Inconsistent metadata digest.");
                        return existing;
                    }
                    if (value is ShaderProperty[]) properties++;
                    if (value is ShaderStageInfo) layouts++;
                    var item = new Stored(writer.BaseStream.Position, metadata);
                    writer.Write(metadata.Length);
                    writer.Write(metadata);
                    records.Add(key, item);
                    return item;
                }

                Stored StoreCode(ShaderBytecode shader, byte[]? packed)
                {
                    var code = shader.Code;
                    total += code.Length;
                    var hash = shader.Info.CodeHash;
                    if (stages.TryGetValue(hash, out var existing))
                    {
                        if (!existing.Matches(writer.BaseStream, code))
                            throw new InvalidDataException("Inconsistent SPIR-V digest.");
                        return existing.Record;
                    }

                    if (code.Length > SpirvShader.MaxBytes || Convert.ToHexString(SHA256.HashData(code)) != hash)
                        throw new InvalidDataException("Invalid compiled shader code.");
                    unique += code.Length;
                    var offset = packed == null ? 0 : SpirvShader.Inspect(MemoryMarshal.Cast<byte, uint>(code)).Offset * sizeof(uint);
                    var item = Store(new CodeRecord(hash, code.Length, offset, (packed?.Length ?? code.Length) - code.Length));
                    if (packed == null) writer.Write(code);
                    stages.Add(hash, new(item, code.Length, offset, packed));
                    return item;
                }
            }
            Publish(stem, temporary, vertexFile!, fragmentFile!);
            return new(count, stages.Count, properties, layouts, total, unique);
        }
        finally { File.Delete(temporary); }
    }

    // Serialize cooperating publishers. Each rename is atomic, and the variant table commits last.
    // Keep the old modules available for rollback if a shader reader still holds any target open.
    private static void Publish(string stem, string archive, byte[] vertex, byte[] fragment)
    {
        using var guard = new FileStream(stem + ".variants.publish.tmp", FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        (string Target, string Staged, byte[] Code)[] modules =
        [
            (stem + ".vert.spv", archive + ".vert", vertex),
            (stem + ".frag.spv", archive + ".frag", fragment),
        ];
        var backups = new string?[modules.Length];
        int staged = 0, installed = 0;
        try
        {
            foreach (var module in modules)
            {
                using var output = new FileStream(module.Staged, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                staged++;
                output.Write(module.Code);
            }
            foreach (var module in modules)
            {
                if (File.Exists(module.Target))
                {
                    backups[installed] = module.Staged + ".bak";
                    File.Replace(module.Staged, module.Target, backups[installed]);
                }
                else File.Move(module.Staged, module.Target);
                installed++;
            }
            File.Move(archive, stem + ".variants", overwrite: true);
        }
        catch (Exception error)
        {
            List<Exception>? failures = null;
            while (installed > 0)
            {
                var target = modules[--installed].Target;
                try
                {
                    if (backups[installed] is { } backup) File.Move(backup, target, overwrite: true);
                    else File.Delete(target);
                }
                catch (Exception rollback)
                {
                    (failures ??= [error]).Add(rollback);
                }
            }
            if (failures != null) throw new AggregateException("Shader rollback failed. Retained backups for recovery.", failures);
            throw;
        }
        finally
        {
            for (int i = 0; i < staged; i++) File.Delete(modules[i].Staged);
        }
        foreach (var backup in backups)
            if (backup != null) File.Delete(backup);
    }

    private static byte[] Serialize<T>(T value)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(value, SpirvShader.Options);
        if (json.Length > MaxMetadata) throw new InvalidDataException("Shader metadata exceeds 65535 bytes.");
        return json;
    }
}
