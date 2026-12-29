using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Silk.NET.Vulkan;
using Toy3D;
using Toy3D.Shaders;
using Toy3D.Shaders.Compiler;
using static ShaderChecks;

internal sealed record TriangleCase(int Index, params string[] Keywords)
{
    public bool Grayscale => Keywords.Contains("GRAYSCALE");
    public bool SwapRedBlue => Keywords.Contains("BGR");
    public bool Unclamped => Keywords.Contains("UNCLAMPED");
    public override string ToString() => Keywords.Length == 0 ? "default" : string.Join("+", Keywords);
}

internal static class TriangleShaderCases
{
    // Independent expectations for the shipped shader, never derived from the compiler's enumeration.
    internal static readonly TriangleCase[] Cases =
    [
        new(0), new(1, "UNCLAMPED"),
        new(2, "GRAYSCALE"), new(3, "GRAYSCALE", "UNCLAMPED"),
        new(4, "BGR"), new(5, "BGR", "UNCLAMPED"),
    ];

    internal static void Run(string root, Action<ShaderVariant> verifyCode, bool runGpu)
    {
        var deployed = Path.Combine(AppContext.BaseDirectory, "resources", "triangle");
        var source = deployed + ".shader";
        var stem = Path.Combine(root, "triangle");
        var declaration = ShaderParser.ParseShader(File.ReadAllText(source));
        CheckKeywords(declaration);
        var standalone = ShaderProgram.Load(deployed + ".vert.spv", deployed + ".frag.spv").Interface;
        CheckKeywords(standalone.Definition);
        CheckInterface(Cases[0], standalone);
        var original = TriangleRenderer.LoadVariant();
        Check(original.IsDefault && original.Index == 0 && original.Interface.Definition.EnabledKeywords.Length == 0 &&
            standalone.Vertex.CodeHash == original.Interface.Vertex.CodeHash &&
            standalone.Fragment.CodeHash == original.Interface.Fragment.CodeHash, "MSBuild default pair matches runtime");
        foreach (var invalid in new string[][] { ["GRAYSCALE", "BGR"], ["BGR", "BGR"], ["grayscale"], ["_"], ["UNKNOWN"] })
            Reject(() => TriangleRenderer.LoadVariant(invalid), $"invalid selection {string.Join(' ', invalid)}");
        Reject<ArgumentOutOfRangeException>(() => declaration.Variant(-1), "negative triangle index");
        Reject<ArgumentOutOfRangeException>(() => declaration.Variant(Cases.Length), "past last triangle index");

        // Recompile the actual source into an isolated output for archive and damage tests.
        // Never modify the modules copied by MSBuild or the source under resources.
        try
        {
            var stats = new ShaderCompiler().CompileVariants(source, root);
            Check(stats is { Variants: 6, UniqueStages: 7, StageLayouts: 3, PropertySets: 2 }, $"triangle deduplication {stats}");
            var fragments = new HashSet<string>();
            long total = 0, unique = original.VertexBytes;
            foreach (var test in Cases)
            {
                var item = TriangleRenderer.LoadVariant(test.Keywords.Reverse().ToArray());
                var info = item.Interface;
                var built = ShaderVariant.Load(stem, test.Keywords);
                Check(item.Index == test.Index && item.IsDefault == (test.Index == 0) &&
                    declaration.VariantIndex(test.Keywords) == test.Index &&
                    declaration.Variant(test.Index).EnabledKeywords.SequenceEqual(test.Keywords) &&
                    info.Definition.EnabledKeywords.SequenceEqual(test.Keywords), $"{test} index round trip");
                Check(info.Vertex.CodeHash == original.Interface.Vertex.CodeHash && fragments.Add(info.Fragment.CodeHash),
                    $"{test} shared vertex and distinct fragment");
                Check(built.Index == test.Index && built.Interface.Vertex.CodeHash == info.Vertex.CodeHash &&
                    built.Interface.Fragment.CodeHash == info.Fragment.CodeHash, $"{test} source and MSBuild agree");
                total += item.VertexBytes + item.FragmentBytes;
                unique += item.FragmentBytes;
                CheckInterface(test, info);
                verifyCode(item);
            }
            Check(stats.UniqueBytes == unique && stats.TotalBytes == total, "triangle byte totals");
            if (runGpu) TriangleGpuCases.Run(stem);
            CheckArchive(stem);
            Console.WriteLine($"[Triangle] {Cases.Length} combinations, 1 vertex + {fragments.Count} fragments, " +
                $"{stats.PropertySets} property sets, {stats.StageLayouts} layouts, {total} -> {unique} bytes.");
        }
        finally
        {
            foreach (var suffix in new[] { ".vert.spv", ".frag.spv", ".variants" }) File.Delete(stem + suffix);
        }
    }

    private static void CheckKeywords(ShaderDefinition definition)
    {
        Check(definition.KeywordSets is
            [
                { Kind: ShaderKeywordKind.MultiCompile, Keywords: ["_", "GRAYSCALE", "BGR"] },
                { Kind: ShaderKeywordKind.ShaderFeature, Keywords: ["_", "UNCLAMPED"] },
            ] && definition.VariantCount == Cases.Length && definition.SelectedVariant == 0,
            "triangle keyword declarations and default");
    }

    private static void CheckInterface(TriangleCase test, ShaderInterface info)
    {
        Check(info.Definition is { Name: "Toy3D/Triangle", Pass: "Forward", Vertex: "main", Fragment: "main" },
            $"{test} shader and entry points");
        Check(info.Vertex.Inputs is
            [
                { Name: "position", Location: 0, Format: Format.R32G32Sfloat },
                { Name: "color", Location: 1, Format: Format.R32G32B32Sfloat },
            ] && info.Vertex.Outputs is [{ Name: "vertexColor", Location: 0, Format: Format.R32G32B32Sfloat }] &&
            info.Fragment.Inputs.SequenceEqual(info.Vertex.Outputs) &&
            info.Fragment.Outputs is [{ Name: "outputColor", Location: 0, Format: Format.R32G32B32A32Sfloat }],
            $"{test} vertex stream, varyings and output");
        Check(info.PushConstants is [{ Name: "drawConstants", Stages: ShaderStageFlags.VertexBit, Offset: 0, Size: 24 } draw] &&
            draw.Fields.SequenceEqual([new("positionScale", "vec2", 0, 8), new("translation", "vec2", 8, 8),
                new("rotationScale", "vec2", 16, 8)]), $"{test} draw constants");
        Check(info.SetCount == 1 && info.Bindings is
            [{ Name: "material", Set: 0, Count: 1, Type: DescriptorType.UniformBuffer, BlockSize: 32,
               Stages: ShaderStageFlags.FragmentBit } binding] &&
            binding == info.Material && binding.Binding == (test.Grayscale ? 1u : 0u), $"{test} material binding");
        var fields = new List<ShaderField> { new("tint", "vec4", 0, 16), new("exposure", "float", 16, 4) };
        if (!test.Grayscale) fields.Add(new("saturation", "float", 20, 4));
        Check(info.Material!.Fields.SequenceEqual(fields), $"{test} std140 field names, offsets and sizes");

        var properties = info.Definition.Properties;
        Check(properties.Length == fields.Count &&
            properties[0] is { Name: "tint", Label: "Tint", Kind: PropertyKind.Color, Default: [1, 1, 1, 1] } &&
            properties[1] is { Name: "exposure", Label: "Exposure", Kind: PropertyKind.Range, Default: [1], Minimum: 0, Maximum: 4 } &&
            (test.Grayscale || properties[2] is
                { Name: "saturation", Label: "Saturation", Kind: PropertyKind.Range, Default: [1], Minimum: 0, Maximum: 2 }),
            $"{test} properties, defaults and ranges");
        float[] defaults = [1, 1, 1, 1, 1, test.Grayscale ? 0 : 1, 0, 0];
        Check(info.CreateMaterialDefaults().AsSpan().SequenceEqual(MemoryMarshal.AsBytes(defaults.AsSpan())),
            $"{test} exact material bytes including padding");
    }

    private static void CheckArchive(string stem)
    {
        var path = stem + ".variants";
        var data = File.ReadAllBytes(path);
        // T3DVAR02 rows reference pass, properties, two layouts and two code records, in that order.
        const int columns = 6;
        const int rowBytes = columns * sizeof(long) + SHA256.HashSizeInBytes;
        using var reader = new BinaryReader(new MemoryStream(data, writable: false));
        Check(reader.ReadBytes(8).AsSpan().SequenceEqual("T3DVAR02"u8), "triangle archive format");
        int headerSize = reader.ReadInt32();
        long table = reader.BaseStream.Position + headerSize + SHA256.HashSizeInBytes;
        var rows = new long[Cases.Length][];
        foreach (var test in Cases)
        {
            reader.BaseStream.Position = table + test.Index * rowBytes;
            rows[test.Index] = Enumerable.Range(0, columns).Select(_ => reader.ReadInt64()).ToArray();
        }
        int[] counts = [1, 2, 1, 2, 1, 6];
        for (int column = 0; column < columns; column++)
            Check(rows.Select(entry => entry[column]).Distinct().Count() == counts[column], $"unique offsets in column {column}");
        foreach (var test in Cases)
        {
            int reference = test.Grayscale ? 2 : 0;
            Check(rows[test.Index][1] == rows[reference][1] && rows[test.Index][3] == rows[reference][3],
                $"{test} shares the correct parameter and layout records");
        }

        var last = Cases[^1];
        int row = checked((int)table + last.Index * rowBytes);
        var bad = data.ToArray();
        foreach (long offset in new long[] { -1, table, data.Length, long.MaxValue })
        {
            BitConverter.GetBytes(offset).CopyTo(bad, row);
            File.WriteAllBytes(path, bad);
            Reject(() => ShaderVariant.Load(stem, last.Keywords), $"invalid record offset {offset}");
        }
        File.WriteAllBytes(path, data.AsSpan(0, row + 1));
        Reject(() => ShaderVariant.Load(stem, last.Keywords), "truncated index row");
        data.CopyTo(bad, 0);
        bad[row + columns * sizeof(long)] ^= 1;
        File.WriteAllBytes(path, bad);
        Check(ShaderVariant.Load(stem).IsDefault, "unselected row corruption is isolated");
        Reject(() => ShaderVariant.Load(stem, last.Keywords), "selected index checksum");
        File.WriteAllBytes(path, data);
        var item = ShaderVariant.Load(stem, last.Keywords);
        Reject<ArgumentException>(() => item.ReadVertex(new uint[item.VertexBytes / 4 - 1]), "undersized vertex destination");
        Reject<ArgumentException>(() => item.ReadFragment(new uint[item.FragmentBytes / 4 + 1]), "oversized fragment destination");

        var fragment = new uint[item.FragmentBytes / 4];
        item.ReadFragment(fragment);
        var payload = MemoryMarshal.AsBytes(fragment.AsSpan());
        int end = data.AsSpan().IndexOf(payload) + payload.Length;
        Check(end >= payload.Length, "non-default fragment stored in archive");
        File.WriteAllBytes(path, data.AsSpan(0, end - 1));
        var deferred = ShaderVariant.Load(stem, last.Keywords);
        deferred.ReadVertex(new uint[deferred.VertexBytes / 4]);
        Reject(() => deferred.ReadFragment(fragment), "truncated code detected only when read");
        File.WriteAllBytes(path, data);
        deferred.ReadFragment(fragment);

        File.Delete(stem + ".frag.spv");
        var noDefault = ShaderVariant.Load(stem);
        item.ReadFragment(fragment);
        Reject<FileNotFoundException>(() => noDefault.ReadFragment(new uint[noDefault.FragmentBytes / 4]),
            "missing default fragment is not needed by other combinations");
        var vertexFile = stem + ".vert.spv";
        var vertex = File.ReadAllBytes(vertexFile);
        vertex[^1] ^= 1;
        File.WriteAllBytes(vertexFile, vertex);
        Reject(() => item.ReadVertex(new uint[item.VertexBytes / 4]), "shared vertex changed after selection");
    }
}
