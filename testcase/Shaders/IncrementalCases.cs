using Toy3D.Shaders;
using Toy3D.Shaders.Compiler;
using static ShaderChecks;

internal static class IncrementalCases
{
    internal static void Run(string root, Action<string> validate)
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
            File.WriteAllLines(list, ["revision-c", first, second, first]);
            Reject(() => Build(), "validate every output name before publishing");
            File.WriteAllLines(list, ["revision-b", first, second]);
            Check(Build() == 0, "duplicate output leaves every earlier stamp intact");
            Kernels(dir, validate);
            Check(!File.Exists(PathOf(".shaderbuild.lock")), "build lock released");
        }
        finally
        {
            foreach (string path in Directory.GetFiles(dir)) File.Delete(path);
            Directory.Delete(dir);
        }
    }

    private static void Kernels(string dir, Action<string> validate)
    {
        string PathOf(string file) => Path.Combine(dir, file);
        string list = PathOf("kernels.list");
        string compute = PathOf("sample.comp.glsl");
        string mesh = PathOf("sample.mesh.glsl");
        string binary = PathOf("sample.comp.spv");
        string nested = PathOf("offset.inc");
        int Build() => ShaderBuild.Run(list, dir, "glslc", kernels: true);
        File.WriteAllLines(list, ["revision-a", compute, mesh]);
        File.WriteAllText(compute, """
            #version 460
            #include "kernel.glsl"
            layout(local_size_x = 1) in;
            layout(binding = 0) buffer Data { uint result; };
            void main() { result = OFFSET; }
            """);
        File.WriteAllText(mesh, """
            #version 460
            #extension GL_EXT_mesh_shader : require
            layout(local_size_x = 1) in;
            layout(points, max_vertices = 1, max_primitives = 1) out;
            void main() { SetMeshOutputsEXT(0, 0); }
            """);
        File.WriteAllText(PathOf("kernel.glsl"), "#include \"offset.inc\"");
        File.WriteAllText(nested, "#define OFFSET 1");
        Check(Build() == 2 && Build() == 0, "compute and mesh outputs with the same base name");
        validate(binary);
        validate(PathOf("sample.mesh.spv"));
        var previous = File.ReadAllBytes(binary);
        var timestamp = File.GetLastWriteTimeUtc(nested);
        File.WriteAllText(nested, "#define OFFSET 2");
        File.SetLastWriteTimeUtc(nested, timestamp);
        Check(Build() == 1 && !previous.SequenceEqual(File.ReadAllBytes(binary)), "kernel dependency content");
        var good = File.ReadAllBytes(binary);
        File.WriteAllBytes(binary, previous);
        Check(Build() == 1 && good.SequenceEqual(File.ReadAllBytes(binary)), "repair outdated valid kernel");
        File.Delete(binary);
        Check(Build() == 1 && good.SequenceEqual(File.ReadAllBytes(binary)), "repair missing kernel");
        File.WriteAllText(nested, "#error invalid");
        Reject(() => Build(), "bad kernel");
        Check(good.SequenceEqual(File.ReadAllBytes(binary)), "failed compilation preserves kernel");
        File.Delete(nested);
        Reject<FileNotFoundException>(() => Build(), "missing kernel include");
        File.WriteAllText(nested, "#define OFFSET 2");
        Check(Build() == 0, "restore kernel input");
        File.WriteAllLines(list, ["revision-b", compute, mesh]);
        Check(Build() == 2 && Build() == 0, "kernel toolchain change");
        var siblings = Enumerable.Range(0, 8).Select(i => PathOf($"sibling-{i}.comp.glsl")).ToArray();
        foreach (var path in siblings) File.WriteAllText(path, File.ReadAllText(compute));
        File.WriteAllLines(list, ["revision-b", compute, mesh, .. siblings]);
        Check(Build() == siblings.Length && Build() == 0, "shared includes in a larger batch");
        for (int i = 0; i < siblings.Length; i++)
            Check(good.SequenceEqual(File.ReadAllBytes(PathOf($"sibling-{i}.comp.spv"))), "identical independent outputs");

        File.WriteAllText(siblings[1], "#version 460\n#error invalid\n");
        File.Delete(siblings[6]);
        Reject<InvalidDataException>(() => Build(), "first failure in manifest order");
        File.WriteAllLines(list, ["revision-b", .. siblings.Reverse()]);
        Reject<FileNotFoundException>(() => Build(), "first failure after reversing the manifest");
        Check(!File.Exists(PathOf(".shaderbuild.lock")) && Directory.GetFiles(dir, "*.tmp").Length == 0,
            "failed batch releases writers");
        File.WriteAllText(siblings[1], File.ReadAllText(compute));
        File.WriteAllText(siblings[6], File.ReadAllText(compute));
        Check(Build() == 0, "failed parallel jobs preserve previously verified results");
        File.WriteAllLines(list, ["revision-b", PathOf("sample.frag.glsl")]);
        Reject(() => Build(), "unknown kernel stage");
    }
}
