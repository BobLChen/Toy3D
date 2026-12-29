using System.Diagnostics;
using System.Reflection;

namespace Toy3D.HotReload;

public static class DevelopmentSession
{
    private const string SessionKey = "TOY3D_WATCH_SESSION";

    // F5 and dotnet watch already own the runtime's edit session. A plain Debug
    // launch delegates project discovery and delta generation to the SDK.
    public static int? Run(string[] args)
    {
        if (Environment.GetEnvironmentVariable("DOTNET_WATCH") == "1")
        {
            if (Environment.GetEnvironmentVariable(SessionKey) is { } id && Guid.TryParseExact(id, "N", out _))
            {
                AppDomain.CurrentDomain.ProcessExit += (_, _) =>
                    Console.WriteLine($"[Toy3D:{id}] {Environment.ExitCode}");
                AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                {
                    if (e.IsTerminating) Console.WriteLine($"[Toy3D:{id}] 1");
                };
            }
            return null;
        }

        if (Debugger.IsAttached || !ScriptSources.Native ||
            Environment.GetEnvironmentVariable("DOTNET_MODIFIABLE_ASSEMBLIES") == "debug" ||
            args.Contains("--smoke-test") || args.Contains("--profile-frames"))
            return null;

        var project = Assembly.GetEntryAssembly()!.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "DevelopmentProject").Value!;
        if (!File.Exists(project)) return null;

        // The launcher still has the original apphost and assemblies open on Windows.
        // Each executable gets its own incremental SDK output, even when both are running.
        var artifacts = Path.Combine(Path.GetDirectoryName(project)!, "obj", "watch");
        var session = Guid.NewGuid().ToString("N");
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            ArgumentList = { "watch", "--project", project, "--artifacts-path", artifacts, "--" },
            Environment = { [SessionKey] = session },
        };
        foreach (var argument in args) start.ArgumentList.Add(argument);

        using var watch = Process.Start(start)!;
        // dotnet watch normally waits for the next edit after the app exits.
        // Preserve dotnet run's lifetime and exit code for a regular window close.
        var prefix = $"[Toy3D:{session}] ";
        try
        {
            while (watch.StandardOutput.ReadLine() is { } line)
            {
                if (line.StartsWith(prefix, StringComparison.Ordinal) &&
                    int.TryParse(line.AsSpan(prefix.Length), out int exitCode))
                    return exitCode;
                Console.WriteLine(line);
            }
            watch.WaitForExit();
            return watch.ExitCode;
        }
        finally
        {
            if (!watch.HasExited) watch.Kill(entireProcessTree: true);
            watch.WaitForExit();
        }
    }
}
