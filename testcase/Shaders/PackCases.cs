using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Toy3D.Shaders;
using static ShaderChecks;

internal static class PackCases
{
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
