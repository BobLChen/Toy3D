using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;

namespace Toy3D.Shaders.Compiler;

internal static class ShaderBuild
{
    // The build writes a toolchain signature followed by absolute shader paths. File names
    // stay out of the command shell, including paths from projects outside the engine.
    internal static int Run(string manifest, string directory, string tool, bool kernels = false)
    {
        Directory.CreateDirectory(directory);
        using var guard = new FileStream(Path.Combine(directory, ".shaderbuild.lock"), FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        using var input = File.OpenText(manifest);
        var revision = input.ReadLine() ?? throw new InvalidDataException("Missing shader toolchain signature.");
        string executable = ResolveTool(tool);
        byte[] toolchain = SHA256.HashData(Encoding.UTF8.GetBytes(revision + "|" + Digest(executable)));
        var compiler = new ShaderCompiler(executable);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var jobs = new List<(string Path, string Name, string Stage)>();
        while (input.ReadLine() is { } path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            string stage = kernels ? Path.GetExtension(name).ToLowerInvariant() : "";
            string extension = kernels ? ".glsl" : ".shader";
            if (!Path.IsPathFullyQualified(path) || !path.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ||
                name.Length <= stage.Length || (kernels && stage is not (".comp" or ".mesh")) || !names.Add(name))
                throw new InvalidDataException($"Invalid or duplicate shader path '{path}'.");
            jobs.Add((path, name, stage));
        }

        // No two jobs may publish the same stem. Check the whole manifest first,
        // then limit concurrent glslc processes and per-shader stage caches.
        var results = new (string? Report, ExceptionDispatchInfo? Failure)[jobs.Count];
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) };
        Parallel.For(0, jobs.Count, options, (i, loop) =>
        {
            try { results[i].Report = Build(jobs[i]); }
            catch (Exception failure)
            {
                results[i].Failure = ExceptionDispatchInfo.Capture(failure);
                loop.Break();
            }
        });

        // All writers have finished before the directory lock can be released.
        // Preserve manifest order and the original error type for callers.
        int built = 0;
        foreach (var result in results)
        {
            result.Failure?.Throw();
            if (result.Report == null) continue;
            Console.WriteLine(result.Report);
            built++;
        }
        Console.WriteLine($"Toy3D {(kernels ? "kernels" : "shaders")} built {built} of {names.Count}");
        return built;

        string? Build((string Path, string Name, string Stage) job)
        {
            var (path, name, stage) = job;
            string stem = Path.Combine(directory, name);
            string stamp = stem + ".inputs";
            string[] outputs = kernels ? [stem + ".spv"] : [stem + ".vert.spv", stem + ".frag.spv", stem + ".variants"];
            string source = ShaderSource.Read(path);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(toolchain);
            hash.AppendData(Encoding.ASCII.GetBytes(stage));
            hash.AppendData(Encoding.UTF8.GetBytes(source));
            string key = Convert.ToHexString(hash.GetHashAndReset());
            if (Current(outputs, stamp, key)) return null;
            string report;

            // Compile exactly the expanded text we measured, even if an include changes during a build.
            if (kernels)
            {
                var code = compiler.CompileKernel(path, source, stage[1..]);
                Publish(outputs[0], code);
                report = $"{Path.GetFileName(path)}: {code.Length} bytes.";
            }
            else
            {
                report = Summary(path, compiler.CompileExpanded(path, source, directory));
            }
            Publish(stamp, Encoding.ASCII.GetBytes(Fingerprint(outputs, key)));
            return report;
        }
    }

    private static void Publish(string path, byte[] data)
    {
        string pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(pending, data);
            File.Move(pending, path, overwrite: true);
        }
        finally { File.Delete(pending); }
    }

    private static bool Current(string[] outputs, string stamp, string key)
    {
        if (!File.Exists(stamp) || new FileInfo(stamp).Length != (1 + outputs.Length) * SHA256.HashSizeInBytes * 2 ||
            !outputs.All(File.Exists))
            return false;
        string previous = File.ReadAllText(stamp);
        return previous.StartsWith(key, StringComparison.Ordinal) && previous == Fingerprint(outputs, key);
    }

    private static string Fingerprint(string[] outputs, string key) =>
        key + string.Concat(outputs.Select(Digest));

    private static string Digest(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string ResolveTool(string tool)
    {
        if (OperatingSystem.IsWindows() && !Path.HasExtension(tool)) tool += ".exe";
        if (Path.GetFileName(tool) != tool) return Path.GetFullPath(tool);
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string path = Path.Combine(folder.Trim('"'), tool);
            if (Path.IsPathFullyQualified(path) && File.Exists(path)) return path;
        }
        throw new FileNotFoundException($"Cannot find shader compiler '{tool}' in PATH.");
    }

    internal static void Report(string path, ShaderVariantStats stats) => Console.WriteLine(Summary(path, stats));

    private static string Summary(string path, ShaderVariantStats stats) =>
        $"{Path.GetFileName(path)}: {stats.Variants} variants, " +
            $"{stats.UniqueStages}/{stats.Variants * 2} unique stages, " +
            $"{stats.PropertySets} property sets, {stats.StageLayouts} stage layouts, SPIR-V {stats.TotalBytes} -> {stats.UniqueBytes} bytes.";
}
