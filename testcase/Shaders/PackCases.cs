using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Silk.NET.Vulkan;
using Toy3D.Shaders;
using static ShaderChecks;

internal static class PackCases
{
    internal static void ReadVariants()
    {
        Layouts();
        Selection();
        Defaults();
        const int trials = 2048;
        foreach (string shader in new[] { "mesh", "coastObject", "ui" })
        {
            string stem = Path.Combine(AppContext.BaseDirectory, "resources", shader);
            var source = ShaderVariant.Load(stem);
            var definition = source.Interface.Definition;
            var keys = Enumerable.Range(0, definition.VariantCount).Select(i => definition.Variant(i).EnabledKeywords).ToArray();
            for (int i = 0; i < keys.Length; i++)
            {
                var selected = ShaderVariant.Load(stem, keys[i]);
                Check(selected.Index == i && selected.IsDefault == (i == source.Index), $"resolve {shader} variant {i}");
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            int hits = 0;
            for (int i = 0; i < trials; ++i)
            {
                int index = i % keys.Length;
                if (ShaderVariant.Load(stem, keys[index]).Index == index) hits++;
            }
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"[Shader load] {shader} {hits} selections, {ms:F2} ms, {bytes / trials} B/load");
            Check(hits == trials, $"all {shader} selections");
        }
    }

    private static void Selection()
    {
        var sets = Enumerable.Range(0, 10).Select(i => new ShaderKeywordSet(
            i % 2 == 0 ? ShaderKeywordKind.MultiCompile : ShaderKeywordKind.ShaderFeature,
            i % 3 == 0 ? [$"K{i}", "_"] : ["_", $"K{i}"])).ToArray();
        var definition = new ShaderDefinition("Selection", [], sets, "Pass", "main", "main");
        definition.Validate();
        ValidateNames(definition);
        var rows = Enumerable.Range(0, definition.VariantCount).Select(definition.Variant).ToArray();
        var active = rows.Select(row => row.EnabledKeywords).ToArray();
        Check(rows.Length == 1024, "full keyword range");
        for (int i = 0; i < rows.Length; i++)
        {
            var expected = sets.Select((set, j) => set.Keywords[i >> (9 - j) & 1]).Where(key => key != "_").ToArray();
            Check(active[i].SequenceEqual(expected), "macro order");
            Check(definition.VariantIndex(expected.Reverse()) == i, "enumerable selection");
            Array.Reverse(active[i]);
            Check(definition.VariantIndex(active[i]) == i, "unordered selection");
        }
        Reject(() => definition.VariantIndex(new[] { "K1", "K1" }), "duplicate switch");
        Reject(() => definition.VariantIndex(new[] { "K0", "K9", "k9" }), "unknown switch");
        Reject(() => definition.VariantIndex(new[] { "_" }), "explicit off keyword");

        foreach (int length in new[] { 0, 1, 15, 16, 17, 48 })
        {
            var required = Enumerable.Range(0, length).Select(i =>
                new ShaderKeywordSet(ShaderKeywordKind.MultiCompile, [$"ACTIVE_{i}"])).ToArray();
            var single = definition with { KeywordSets = required };
            single.Validate();
            if (length > 0)
            {
                var colliding = new ShaderProperty("ACTIVE_0", "Collision", PropertyKind.Float, [0]);
                Reject(() => (single with { Properties = [colliding] }).Validate(), "property reuses a keyword");
                Reject(() => (single with { KeywordSets = [.. required, required[^1]] }).Validate(),
                    "duplicate keyword across groups");
            }
            var options = required.Select(set => set.Keywords[0]).ToArray();
            Check(single.EnabledKeywords.SequenceEqual(options) && single.VariantIndex(options) == 0 &&
                single.VariantIndex(options.ToList()) == 0 && single.VariantIndex(Array.Empty<string>()) == 0,
                "required macro sets across the mask threshold");
            if (length < 2) continue;
            options[^1] = options[0];
            Reject(() => single.VariantIndex(options), "required duplicate");
            Reject(() => single.VariantIndex(options.ToList()), "required list duplicate");
        }

        const int trials = 65536;
        Check(SwitchRows(definition, active, trials) == trials, "warm shader selection");
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        int hits = SwitchRows(definition, active, trials);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Shader index] {hits} switches, {ms:F2} ms, {bytes} B");
        Check(hits == trials && bytes == 0, "no temporary allocations while switching shader rows");

        before = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        int names = 0;
        for (int i = 0; i < trials; i++) names += rows[i % rows.Length].EnabledKeywords.Length;
        ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Shader names] {names} keywords, {ms:F2} ms, {bytes} B");
        Check(names == 5 * trials, "expanded keyword count");
    }

    // Keep the tier transition of the benchmark loop out of the thread allocation sample.
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private static int SwitchRows(ShaderDefinition definition, string[][] active, int trials)
    {
        int hits = 0;
        for (int i = 0; i < trials; i++)
            if (definition.VariantIndex(active[i % active.Length]) == i % active.Length) hits++;
        return hits;
    }

    private static void ValidateNames(ShaderDefinition definition)
    {
        const int trials = 65536;
        Measure(definition, trials);
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        Measure(definition, trials);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Shader validate] {trials} definitions, {ms:F2} ms, {bytes} B");

        Check(bytes == 0, "small definition validation stays allocation free");

        ShaderDefinition Group(params string[] names) =>
            definition with { KeywordSets = [new(ShaderKeywordKind.ShaderFeature, names)] };
        Group("_", "_2", "a", "A", "_3_WORD").Validate();
        foreach (string? name in new string?[] { null, "", "_", "__", "9a", "é", "a b", "x.", "F" })
            Reject(() => Group("_", "F", name!).Validate(), "invalid or duplicate macro");
        Reject(() => Group("_").Validate(), "only disabled option");
        Reject(() => Group(null!).Validate(), "missing keywords");
        Reject(() => (definition with { KeywordSets = null! }).Validate(), "missing keyword groups");
        Reject(() => (definition with { Properties = null! }).Validate(), "missing properties");

        [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
        static void Measure(ShaderDefinition definition, int trials)
        {
            for (int i = 0; i < trials; i++) definition.Validate();
        }
    }

    private static void Defaults()
    {
        const ShaderStageFlags vs = ShaderStageFlags.VertexBit, fs = ShaderStageFlags.FragmentBit;
        const int fields = 128, iterations = 4096;
        var properties = Enumerable.Range(0, fields).Select(i =>
            new ShaderProperty($"k{i}", $"Value {i}", i % 2 == 0 ? PropertyKind.Int : PropertyKind.Float, [i])).ToArray();
        var definition = new ShaderDefinition("Defaults", properties, [], "Pass", "main", "main");
        var reflected = properties.Select((p, i) =>
            new ShaderField(p.Name, i % 2 == 0 ? "int" : "float", (uint)i * 8, 4)).Reverse().ToArray();
        var material = new ShaderBinding("material", 0, 0, DescriptorType.UniformBuffer, 1, fs, fields * 8, reflected);
        var vertex = new ShaderStageInfo(vs, [], [], [], [], "");
        var fragment = new ShaderStageInfo(fs, [], [], [material], [], "");
        var layout = new ShaderInterface(definition, vertex, fragment);
        for (int i = 0; i < 32; i++) layout.CreateMaterialDefaults();
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        int sum = 0;
        for (int i = 0; i < iterations; i++)
            sum += layout.CreateMaterialDefaults()[16];
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Material defaults] {iterations} blocks, {fields} fields, {ms:F2} ms, {bytes} B");
        Check(sum == iterations * 2, "material value at reflected offset");
        var data = layout.CreateMaterialDefaults();
        var storage = new byte[data.Length + 2];
        storage.AsSpan().Fill(0xff);
        layout.WriteMaterialDefaults(storage.AsSpan(1, data.Length));
        Check(storage[0] == 0xff && storage[^1] == 0xff && storage.AsSpan(1, data.Length).SequenceEqual(data),
            "only the selected material slice is cleared and filled");
        Reject<ArgumentException>(() => layout.WriteMaterialDefaults(storage), "oversized material destination");
        Reject<ArgumentException>(() => layout.WriteMaterialDefaults(storage.AsSpan(2, data.Length - 1)), "short material destination");
        before = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        for (int i = 0; i < iterations; i++) layout.WriteMaterialDefaults(data);
        ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Material reuse] {iterations} blocks, {fields} fields, {ms:F2} ms, {bytes} B");
        Check(bytes == 0, "no allocations in repeated material uploads");
        for (int i = 0; i < fields; i++)
        {
            Check((i % 2 == 0 ? BitConverter.ToInt32(data, i * 8) : BitConverter.ToSingle(data, i * 8)) == i,
                "integer and float defaults");
            Check(BitConverter.ToInt32(data, i * 8 + 4) == 0, "uniform padding");
        }
        void Invalid(ShaderField[] altered) => Reject(() =>
            new ShaderInterface(definition, vertex, fragment with { Bindings = [material with { Fields = altered }] }),
            "invalid material reflection");
        Invalid([.. reflected, reflected[0]]);
        Invalid([.. reflected, new("other", "float", reflected[0].Offset, 4)]);
        Invalid([.. reflected[1..], reflected[0] with { Offset = 5 }]);
        Invalid([.. reflected[1..], reflected[0] with { Offset = uint.MaxValue - 3 }]);
        Invalid([.. reflected[1..], reflected[0] with { Size = 8 }]);
        var range = properties[0] with { Kind = PropertyKind.Range, Minimum = -1, Maximum = double.PositiveInfinity };
        Reject(() => (definition with { Properties = [range] }).Validate(), "non-finite slider limit");
    }

    private static void Layouts()
    {
        const ShaderStageFlags vs = ShaderStageFlags.VertexBit, fs = ShaderStageFlags.FragmentBit;
        var definition = new ShaderDefinition("Layout", [], [], "Pass", "main", "main");
        var position = new ShaderVariable("p", 0, Format.R32Sfloat);
        var high = position with { Location = 64 };
        var shared = new ShaderBinding("vertex", 1, 4, DescriptorType.UniformBuffer, 1, vs, 16, []);
        var range = new ShaderPushRange("push", 0, 16, vs, []);
        var vertex = new ShaderStageInfo(vs, [], [high, position], [shared, shared with { Binding = 8 }], [range], "");
        var other = shared with { Name = "fragment", Stages = fs };
        var fragment = new ShaderStageInfo(fs, [position, high], [], [other, other with { Set = 0 }],
            [range with { Offset = 16, Stages = fs }], "");
        var layout = new ShaderInterface(definition, vertex, fragment);
        Check(layout.Bindings is [{ Set: 0 }, { Set: 1, Binding: 4, Name: "vertex", Stages: vs | fs }, { Binding: 8 }] &&
            vertex.Bindings[0] == shared && fragment.Bindings[0] == other, "sorted merging preserves source layouts");
        Check(layout.PushConstants is [{ Offset: 0, Stages: vs }, { Offset: 16, Stages: fs }], "separate push ranges");
        Reject(() => new ShaderInterface(definition, vertex with { Bindings = [shared, shared] }, fragment),
            "repeated vertex binding");
        Reject(() => new ShaderInterface(definition, vertex, fragment with { Bindings = [other, other] }),
            "repeated fragment binding after merge");
        foreach (var bad in new[]
        {
            vertex with { Bindings = null! }, vertex with { PushConstants = null! },
            vertex with { Inputs = null! }, vertex with { Outputs = null! },
            vertex with { Bindings = [shared with { Fields = null! }] },
            vertex with { PushConstants = [range with { Fields = null! }] },
        })
            Reject(() => new ShaderInterface(definition, bad, fragment), "missing shader layout information");
        foreach (var item in new[] { position, high, high with { Location = uint.MaxValue } })
            Reject(() => new ShaderInterface(definition, vertex with { Inputs = [item, item] }, fragment),
                "duplicate input location");
    }

    internal static void Truncated(string stem, byte[] archive, int index)
    {
        const int prefix = 12, row = 6 * sizeof(long) + SHA256.HashSizeInBytes;
        int header = BinaryPrimitives.ReadInt32LittleEndian(archive.AsSpan(8));
        int selected = prefix + header + SHA256.HashSizeInBytes + index * row;
        int pass = checked((int)BinaryPrimitives.ReadInt64LittleEndian(archive.AsSpan(selected)));
        foreach (int length in new[] { 0, prefix - 1, prefix + header - 1, selected + row - 1, pass + 3, pass + 4 })
        {
            File.WriteAllBytes(stem + ".variants", archive.AsSpan(0, length));
            Reject(() => ShaderVariant.Load(stem), $"truncated archive at {length}");
        }
        File.WriteAllBytes(stem + ".variants", archive);
        Check(ShaderVariant.Load(stem).Index == index, "load succeeds after truncated records");
    }

    internal static void Publish(string stem)
    {
        var source = ShaderVariant.Load(Path.Combine(AppContext.BaseDirectory, "resources", "triangle"));
        var definition = source.Interface.Definition with { KeywordSets = [], SelectedVariant = 0 };
        var vs = new byte[source.VertexBytes];
        var fs = new byte[source.FragmentBytes];
        source.ReadVertex(MemoryMarshal.Cast<byte, uint>(vs));
        source.ReadFragment(MemoryMarshal.Cast<byte, uint>(fs));
        void Write(string name) => ShaderVariant.Pack(stem, definition with { Name = name }, selected =>
            (selected, new(source.Interface.Vertex, vs), new(source.Interface.Fragment, fs)));

        void ExpectBlocked()
        {
            try { Write("Test/Blocked"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
            throw new InvalidOperationException("Unexpected shader publication.");
        }

        string vertex = stem + ".vert.spv", fragment = stem + ".frag.spv", archive = stem + ".variants";
        Write("Test/FormerBuild");
        string[] paths = [vertex, fragment, archive];
        var original = paths.Select(File.ReadAllBytes).ToArray();
        using (new FileStream(stem + ".variants.publish.tmp", FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 1, FileOptions.DeleteOnClose))
        {
            Reject<IOException>(() => Write("Test/Competing"), "simultaneous publisher");
            Check(paths.Select((path, i) => File.ReadAllBytes(path).SequenceEqual(original[i])).All(same => same),
                "competing publisher left all previous files intact");
        }
        if (OperatingSystem.IsWindows())
        {
            foreach (string path in paths)
            {
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) ExpectBlocked();
                for (int i = 0; i < paths.Length; ++i)
                    Check(File.ReadAllBytes(paths[i]).SequenceEqual(original[i]), $"failed publish restored {paths[i]}");
            }
        }
        foreach (var path in paths) File.Delete(path);
        Directory.CreateDirectory(archive);
        try
        {
            ExpectBlocked();
            Check(!File.Exists(vertex) && !File.Exists(fragment), "failed first publish left no standalone files");
        }
        finally { Directory.Delete(archive); }
        Write("Test/Replacement");
        Check(ShaderProgram.Load(vertex, fragment).Interface.Definition.Name == "Test/Replacement" &&
            ShaderVariant.Load(stem).Interface.Definition.Name == "Test/Replacement", "publication succeeds after recovery");
        Check(Directory.GetFiles(Path.GetDirectoryName(stem)!).Length == 3, "no shader backups or locks left");
        ShaderVariant.VerifyArchive(stem);
        byte[] latest = File.ReadAllBytes(archive);
        Check(paths.Select((p, i) => new FileInfo(p).Length == original[i].Length).All(same => same),
            "old and new shader outputs have matching lengths");
        File.WriteAllBytes(archive, original[2]);
        try
        {
            Reject<InvalidDataException>(() => ShaderVariant.VerifyArchive(stem),
                "stale variant table with identical SPIR-V but different interface");
        }
        finally { File.WriteAllBytes(archive, latest); }
        Reject<OperationCanceledException>(() => ShaderVariant.VerifyArchive(stem, new CancellationToken(true)),
            "offline verification is cancelable");
        VerifyMany(stem, source, vs, fs);
    }

    private static void VerifyMany(string stem, ShaderVariant template, byte[] vs, byte[] fs)
    {
        const int count = ShaderDefinition.MaxVariants;
        var definition = template.Interface.Definition with
        {
            KeywordSets = Enumerable.Range(0, 10).Select(i =>
                new ShaderKeywordSet(ShaderKeywordKind.MultiCompile, ["_", $"FLAG_{i}"])).ToArray(),
            SelectedVariant = 517,
        };
        var alternate = vs.ToArray();
        alternate[8] ^= 1; // Generator version only.
        var other = new ShaderBytecode(template.Interface.Vertex with
            { CodeHash = Convert.ToHexString(SHA256.HashData(alternate)) }, alternate);
        var vertex = new ShaderBytecode(template.Interface.Vertex, vs);
        var fragment = new ShaderBytecode(template.Interface.Fragment, fs);
        var stats = ShaderVariant.Pack(stem, definition, selected =>
            (selected with { Pass = $"Pass{selected.SelectedVariant % 13}" },
                selected.SelectedVariant % 2 == 0 ? other : vertex, fragment));
        Check(stats.Variants == count && stats.UniqueStages == 3, "maximum archive with shared stages");
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        ShaderVariant.VerifyArchive(stem);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Verify] {count} rows, {stats.UniqueStages} stages, {ms:F2} ms, {bytes} B");
        var path = stem + ".variants";
        var data = File.ReadAllBytes(path);
        int first = 12 + BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8)) + SHA256.HashSizeInBytes;
        const int row = 6 * sizeof(long) + SHA256.HashSizeInBytes;
        foreach (int index in new[] { 0, 1, 511, definition.SelectedVariant, count - 1 })
        {
            int hash = first + index * row + row - 1;
            data[hash] ^= 1;
            File.WriteAllBytes(path, data);
            Reject(() => ShaderVariant.VerifyArchive(stem), $"distinct row digest {index}");
            if (index != definition.SelectedVariant)
                Check(ShaderVariant.Load(stem).IsDefault, "runtime still resolves only the requested variant");
            data[hash] ^= 1;
        }
        // Damage shared non-default bytecode without touching its location metadata.
        int record = checked((int)BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(first + 4 * sizeof(long))));
        int code = record + sizeof(int) + BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(record));
        data[code + 8] ^= 1;
        File.WriteAllBytes(path, data);
        Reject(() => ShaderVariant.VerifyArchive(stem), "damaged shared non-default stage");
        data[code + 8] ^= 1;
        File.WriteAllBytes(path, data);
        ShaderVariant.VerifyArchive(stem);
    }

    internal static void Run(string stem, ShaderVariant template, Action<ShaderVariant> verify)
    {
        const int unique = 96, count = 128;
        var keywords = Enumerable.Range(0, count).Select(i => $"MODE_{i}").ToArray();
        var definition = template.Interface.Definition with
        {
            KeywordSets = [new(ShaderKeywordKind.MultiCompile, keywords)],
            SelectedVariant = 0,
        };
        var vs = new uint[template.VertexBytes / 4];
        var fs = new uint[template.FragmentBytes / 4];
        template.ReadVertex(vs);
        template.ReadFragment(fs);
        var fragment = new ShaderBytecode(template.Interface.Fragment, MemoryMarshal.AsBytes(fs.AsSpan()).ToArray());
        // Enlarge a real vertex module with OpNop instructions inside its entry point.
        int at = Array.LastIndexOf(vs, (1u << 16) | 253u);
        Check(at > 5, "fixture vertex return");
        var words = new uint[vs.Length + 32768];
        vs.AsSpan(0, at).CopyTo(words);
        words.AsSpan(at, 32768).Fill(1u << 16);
        vs.AsSpan(at).CopyTo(words.AsSpan(at + 32768));
        var references = new List<WeakReference<byte[]>>();
        int retained = -1;
        var stats = ShaderVariant.Pack(stem, definition, selected =>
        {
            if (selected.SelectedVariant == count - 1)
            {
                GC.Collect(2, GCCollectionMode.Forced, true);
                retained = references.Count(r => r.TryGetTarget(out _));
            }
            // Keep the generator ID, vary only its tool version. Last 32 rows reuse earlier stages.
            words[2] = (words[2] & 0xffff0000u) | (uint)(selected.SelectedVariant % unique);
            var bytes = MemoryMarshal.AsBytes(words.AsSpan()).ToArray();
            references.Add(new(bytes));
            var info = template.Interface.Vertex with { CodeHash = Convert.ToHexString(SHA256.HashData(bytes)) };
            return (selected, new ShaderBytecode(info, bytes), fragment);
        });
        Console.WriteLine($"[Pack] {count} rows, {stats.UniqueStages} stages, {retained} vertex buffers reachable before final row, {retained * words.Length * 4L} B");
        Check(retained is >= 0 and <= 3, "completed variant bytecode is no longer rooted by the packer");
        Check(stats.Variants == count && stats.UniqueStages == unique + 1, "late stage deduplication");
        Check(stats.UniqueBytes == unique * words.Length * 4L + fragment.Code.Length, "packed stage bytes");
        ShaderVariant.VerifyArchive(stem);
        foreach (int i in new[] { 0, 1, 95, 96, 127 })
        {
            var variant = ShaderVariant.Load(stem, [keywords[i]]);
            verify(variant);
            variant.ReadVertex(words);
            Check((words[2] & 65535) == i % unique, "random access after duplicate or unique record");
        }
    }
}
