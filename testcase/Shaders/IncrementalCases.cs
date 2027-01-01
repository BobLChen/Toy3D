using Toy3D.Shaders;
using Toy3D.Shaders.Compiler;
using static ShaderChecks;

internal static class IncrementalCases
{
    internal static void Run(string root)
    {
        var dir = Directory.CreateDirectory(Path.Combine(root, "增量 build")).FullName;
        string PathOf(string file) => Path.Combine(dir, file);
        var list = PathOf("build.list");
        var first = PathOf("primary.shader");
        var second = PathOf("other.shader");
        var nested = PathOf("color.glsl");
        var stem = PathOf("primary");
        const string source = """
            Shader "Test/Build" {
                Pass "Main" {
                    Vertex { void main() { gl_Position = vec4(1.0); } }
                    Fragment {
                        #include "shared.inc"
                        layout(location=0) out vec4 c;
                        void main() { c = shade(); }
                    }
                }
            }
            """;
        const string red = "vec4 shade() { return vec4(1, 0, 0, 1); }";
        const string blue = "vec4 shade() { return vec4(0, 0, 1, 1); }";
        int Build() => ShaderBuild.Run(list, dir, "glslc");
        string FragmentHash() => ShaderVariant.Load(stem).Interface.Fragment.CodeHash;
        try
        {
            File.WriteAllLines(list, ["revision-a", first, second]);
            File.WriteAllText(first, source);
            File.WriteAllText(second, source.Replace("#include \"shared.inc\"", red));
            File.WriteAllText(PathOf("shared.inc"), "#include \"color.glsl\"");
            File.WriteAllText(nested, red);
            Check(Build() == 2 && Build() == 0, "cold and warm batch");
            string original = FragmentHash();
            var unchanged = File.GetLastWriteTimeUtc(PathOf("other.variants"));
            var stamp = File.GetLastWriteTimeUtc(nested);
            File.WriteAllText(nested, blue);
            File.SetLastWriteTimeUtc(nested, stamp);
            Check(Build() == 1 && FragmentHash() != original && File.GetLastWriteTimeUtc(PathOf("other.variants")) == unchanged,
                "nested include content changed without a timestamp change");
            File.Delete(nested);
            Reject<FileNotFoundException>(() => Build(), "a deleted include cannot use stale output");
            File.WriteAllText(nested, blue);
            Check(Build() == 0, "restoring identical input reuses the last good result");
            var previous = File.ReadAllBytes(stem + ".variants");
            File.WriteAllText(nested, "invalid shader body");
            Reject(() => Build(), "invalid shader update");
            Check(previous.SequenceEqual(File.ReadAllBytes(stem + ".variants")), "failed update preserved archive");
            File.WriteAllText(nested, blue);
            Check(Build() == 0, "failed update preserved its previous signature");
            foreach (var suffix in new[] { ".variants", ".vert.spv", ".frag.spv", ".inputs" })
            {
                var path = stem + suffix;
                var good = File.ReadAllBytes(path);
                var broken = good.ToArray();
                broken[^1] ^= 1;
                File.WriteAllBytes(path, broken);
                Check(Build() == 1 && good.SequenceEqual(File.ReadAllBytes(path)), $"repair damaged {suffix}");
                File.Delete(path);
                Check(Build() == 1 && good.SequenceEqual(File.ReadAllBytes(path)), $"repair missing {suffix}");
            }
            File.WriteAllLines(list, ["revision-b", first, second]);
            Check(Build() == 2 && Build() == 0, "toolchain change invalidates every shader once");
            Check(!File.Exists(PathOf(".shaderbuild.lock")), "build lock released");
        }
        finally
        {
            foreach (string path in Directory.GetFiles(dir)) File.Delete(path);
            Directory.Delete(dir);
        }
    }
}
