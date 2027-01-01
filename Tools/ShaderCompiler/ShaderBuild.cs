using System.Security.Cryptography;
using System.Text;

namespace Toy3D.Shaders.Compiler;

internal static class ShaderBuild
{
    // The build writes a toolchain signature followed by absolute shader paths. File names
    // stay out of the command shell, including paths from projects outside the engine.
    internal static int Run(string manifest, string directory, string tool)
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
        int built = 0;
        while (input.ReadLine() is { } path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (!Path.IsPathFullyQualified(path) || !path.EndsWith(".shader", StringComparison.OrdinalIgnoreCase) ||
                name.Length == 0 || !names.Add(name))
                throw new InvalidDataException($"Invalid or duplicate shader path '{path}'.");
            string stem = Path.Combine(directory, name);
            string stamp = stem + ".inputs";
            string source = ShaderSource.Read(path);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(toolchain);
            hash.AppendData(Encoding.UTF8.GetBytes(source));
            string key = Convert.ToHexString(hash.GetHashAndReset());
            if (Current(stem, stamp, key)) continue;

            // Compile exactly the expanded text we measured, even if an include changes during a build.
            var stats = compiler.CompileExpanded(path, source, directory);
            string pending = stamp + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(pending, Fingerprint(stem, key));
                File.Move(pending, stamp, overwrite: true);
            }
            finally { File.Delete(pending); }
            Report(path, stats);
            built++;
        }
        Console.WriteLine($"Toy3D shaders built {built} of {names.Count}");
        return built;
    }

    private static bool Current(string stem, string stamp, string key)
    {
        if (!File.Exists(stamp) || new FileInfo(stamp).Length != 4 * SHA256.HashSizeInBytes * 2 ||
            !File.Exists(stem + ".vert.spv") || !File.Exists(stem + ".frag.spv") || !File.Exists(stem + ".variants"))
            return false;
        string previous = File.ReadAllText(stamp);
        return previous.StartsWith(key, StringComparison.Ordinal) && previous == Fingerprint(stem, key);
    }

    private static string Fingerprint(string stem, string key) =>
        key + Digest(stem + ".vert.spv") + Digest(stem + ".frag.spv") + Digest(stem + ".variants");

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

    internal static void Report(string path, ShaderVariantStats stats) =>
        Console.WriteLine($"{Path.GetFileName(path)}: {stats.Variants} variants, " +
            $"{stats.UniqueStages}/{stats.Variants * 2} unique stages, " +
            $"{stats.PropertySets} property sets, {stats.StageLayouts} stage layouts, SPIR-V {stats.TotalBytes} -> {stats.UniqueBytes} bytes.");
}
