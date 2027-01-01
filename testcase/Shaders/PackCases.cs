using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Toy3D.Shaders;
using static ShaderChecks;

internal static class PackCases
{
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
        Write("Test/Previous");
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
        foreach (int i in new[] { 0, 1, 95, 96, 127 })
        {
            var variant = ShaderVariant.Load(stem, [keywords[i]]);
            verify(variant);
            variant.ReadVertex(words);
            Check((words[2] & 65535) == i % unique, "random access after duplicate or unique record");
        }
    }
}
