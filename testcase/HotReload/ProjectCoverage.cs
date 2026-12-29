using System.Diagnostics;
using System.Text.Json;

internal static class ProjectCoverage
{
    // Compare the actual Debug build graph against the SDK watch list. Do not
    // maintain a second list of folders or libraries when adding projects.
    public static void Check()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Toy3D.slnx"))) root = root.Parent;
        if (root == null) throw new DirectoryNotFoundException("Run the test from a Toy3D checkout.");

        var paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var cache = new Dictionary<string, (string[] Sources, string[] References)>(paths);
        foreach (var project in new[] { "Toy3D.csproj", "Editor/Toy3D.Editor.csproj" })
        {
            var projects = new HashSet<string>(paths);
            var sources = new HashSet<string>(paths);
            var entry = Path.GetFullPath(project, root.FullName);
            Visit(entry);
            var watched = Run("watch", "--project", entry, "--list")
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).ToHashSet(paths);
            var missing = projects.Concat(sources).Where(path => !watched.Contains(path)).ToArray();
            if (missing.Length != 0)
                throw new Exception($"{project} missing from dotnet watch: {string.Join(", ", missing)}");
            Console.WriteLine($"PASS · {project} · {projects.Count} projects · {sources.Count} C# files watched.");

            void Visit(string path)
            {
                if (!projects.Add(path)) return;
                if (!cache.TryGetValue(path, out var items))
                {
                    using var json = JsonDocument.Parse(Run("msbuild", path, "-nologo",
                        "-property:Configuration=Debug", "-getItem:Compile,ProjectReference"));
                    string[] Paths(string group) => json.RootElement.GetProperty("Items").GetProperty(group)
                        .EnumerateArray().Select(item => item.GetProperty("FullPath").GetString()!).ToArray();
                    cache[path] = items = (Paths("Compile"), Paths("ProjectReference"));
                }
                sources.UnionWith(items.Sources);
                foreach (var reference in items.References) Visit(reference);
            }
        }

        string Run(params string[] arguments)
        {
            var start = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = root.FullName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
            };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var tool = Process.Start(start)!;
            var output = tool.StandardOutput.ReadToEnd();
            tool.WaitForExit();
            if (tool.ExitCode != 0) throw new Exception($"dotnet {arguments[0]} failed: {output}");
            return output;
        }
    }
}
