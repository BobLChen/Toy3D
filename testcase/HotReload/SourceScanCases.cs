using System.Diagnostics;
using System.Text;
using Toy3D.HotReload;

internal static class SourceScanCases
{
    public static void Run(string directory)
    {
        const int count = 192, runs = 16;
        var paths = Enumerable.Range(0, count).Select(i => Path.Combine(directory, $"Class{i}.cs")).ToArray();
        var compiler = new ModuleCompiler(directory);
        try
        {
            var comment = "// " + new string('x', 8192);
            for (int i = 0; i < count; i++)
                File.WriteAllText(paths[i], $"public class C{i} {{ }}\n{comment}", i % 2 == 0 ? Encoding.UTF8 : Encoding.Unicode);

            var first = compiler.Compile(default) ?? throw new Exception("Missing initial compilation.");
            if (first.Sources.Count != count || compiler.Compile(default) != null)
                throw new Exception("Unstable initial source snapshot.");
            long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
            for (int i = 0; i < runs; ++i)
                if (compiler.Compile(default) != null) throw new Exception("Unchanged sources triggered an emit.");
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"[Live scan] {count} sources, {runs} scans, {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2} ms, {bytes} B");

            var stamp = File.GetLastWriteTimeUtc(paths[0]);
            File.WriteAllText(paths[0], $"public class B0 {{ }}\n{comment}", Encoding.UTF8);
            File.SetLastWriteTimeUtc(paths[0], stamp);
            File.Delete(paths[3]);
            var next = compiler.Compile(default) ?? throw new Exception("Missed a same-length edit or deletion.");
            if (!next.ChangesSince(first.Sources).SetEquals([paths[0], paths[3]]))
                throw new Exception("Wrong source delta.");
            if (compiler.Compile(default) != null) throw new Exception("Unexpected repeated emit.");
            Console.WriteLine("PASS · Source scanning, mixed encodings and restored file timestamps.");
        }
        finally
        {
            foreach (string path in paths) File.Delete(path);
        }
    }
}
