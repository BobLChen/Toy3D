using System.Globalization;
using System.Text.Json;
using MemoryProfiler.Core;

namespace Toy3D.Profile;

internal static class Program
{
    internal static readonly Guid Provider = new("d154c54d-372b-4553-974c-0b60977cc042");
    private static readonly string[] Modes = ["light", "cpu", "native", "managed"];

    public static async Task<int> Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            if (args is ["replay", var stream, var destination])
            {
                Replay.Process(Path.GetFullPath(stream), NewDirectory(destination));
                return 0;
            }
            if (args.Length is < 4 or > 5 || !Modes.Append("all").Contains(args[0]) ||
                !int.TryParse(args[3], out int frames) || frames is < 1 or > 216000 ||
                args.Length == 5 && args[4] != "--exercise")
            {
                throw new ArgumentException("Toy3D.Profile <light|cpu|native|managed|all> <Toy3D.exe> <new-directory> <frames> [--exercise]\nToy3D.Profile replay <capture.mstream> <new-directory>");
            }

            if (!WindowsCaptureAccess.IsAdministrator)
            {
                throw new UnauthorizedAccessException("Run the recorder as administrator for kernel ETW.");
            }
            string executable = Path.GetFullPath(args[1]);
            if (!File.Exists(executable) || !Path.GetFileName(executable).Equals("Toy3D.exe", StringComparison.OrdinalIgnoreCase))
            {
                throw new FileNotFoundException("Expected a built Toy3D.exe", executable);
            }
            string root = NewDirectory(args[2]);
            bool failed = false;
            foreach (var mode in args[0] == "all" ? Modes : [args[0]])
            {
                string folder = Path.Combine(root, mode);
                Directory.CreateDirectory(folder);
                try
                {
                    var result = await Record(mode, executable, folder, frames, args.Length == 5);
                    Replay.Process(result.Path, folder, frames, args.Length == 5);
                }
                catch (Exception error)
                {
                    failed = true;
                    await File.WriteAllTextAsync(Path.Combine(folder, "error.txt"), error.ToString());
                    Console.Error.WriteLine($"{mode}: {error.Message}");
                }
            }
            return failed ? 1 : 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static string NewDirectory(string path)
    {
        string directory = Path.GetFullPath(path);
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
        {
            throw new IOException("Output directory must be new or empty.");
        }
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static async Task<StreamingCaptureResult> Record(string mode, string executable, string folder, int frames, bool exercise)
    {
        string source = mode switch
        {
            "native" => CaptureSources.NativeMemory,
            "managed" => CaptureSources.PixMemory,
            _ => CaptureSources.EtwCpu,
        };
        var options = new CaptureOptions(executable, $"--profile-frames {frames}" + (exercise ? " --exercise" : ""),
            folder, MaximumSeconds: frames / 10.0 + 60, SourceId: source,
            CpuSampleIntervalMs: source == CaptureSources.EtwCpu ? 0 : null,
            CpuCounters: mode == "cpu" ? ["TotalCycles", "InstructionRetired", "DcacheMisses", "BranchMispredictions"] : null,
            CpuCacheMissInterval: mode == "cpu" ? CpuPmcSampling.Discover()?.CurrentInterval ??
                throw new NotSupportedException("CacheMisses not available.") : null)
        {
            EtwProviders = mode == "managed" ? [Provider, ManagedProvider] : [Provider],
        };

        // SuspendedLaunch inherits only this recorder's process environment. Restore it before the next mode.
        var previous = new Dictionary<string, string?>();
        try
        {
            if (mode == "managed")
            {
                var dll = Path.Combine(AppContext.BaseDirectory, "Toy3D.ClrProfiler.dll");
                if (!File.Exists(dll) || !File.Exists(Path.Combine(AppContext.BaseDirectory, "WinPixEventRuntime.dll")))
                {
                    throw new FileNotFoundException("Build Toy3D.ClrProfiler and supply the PIX runtime.");
                }
                Set("DOTNET_PROFILER", ManagedProvider.ToString("B"));
                Set("DOTNET_PROFILER_PATH_64", dll);
                Set("DOTNET_ENABLE_PROFILING", "1");
            }
            var result = await new StreamingCapture().RunAsync(options, new Status(mode));
            await File.WriteAllTextAsync(Path.Combine(folder, "recording.json"),
                JsonSerializer.Serialize(result, ProfileTrace.JsonOptions));
            if (result.Storage.DroppedRecords != 0 || result.Storage.Error != null || result.Metadata.StoppedEarly)
            {
                throw new IOException("Recording incomplete. See recording.json.");
            }
            return result;
        }
        finally
        {
            foreach (var (name, value) in previous)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }

        void Set(string name, string value)
        {
            previous.Add(name, Environment.GetEnvironmentVariable(name));
            Environment.SetEnvironmentVariable(name, value);
        }
    }

    internal static readonly Guid ManagedProvider = new("92fca961-9919-4b45-92d0-d22c7dbf03f1");

    private sealed class Status(string mode) : IProgress<RecordingProgress>
    {
        public void Report(RecordingProgress value) =>
            Console.WriteLine($"{mode} {value.Stage} {value.ElapsedSeconds:F2}s  {value.Storage.DiskBytes:N0} bytes  {value.Storage.Records:N0} records");
    }
}
