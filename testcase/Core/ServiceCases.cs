using System.Text.Json;
using Toy3D.Core;
using Toy3D.Core.Memory;
using static Verify;

internal static class ServiceCases
{
    public static void Run()
    {
        JobCases.Run();
        using var arena = new FrameArena<int>(64);
        var first = arena.Allocate(10);
        first.Fill(19);
        arena.Allocate(54).Fill(23);
        Check(first[9] == 19 && arena.Used == 64);
        Throws<ArgumentOutOfRangeException>(() => arena.Allocate(1));
        Throws<ArgumentOutOfRangeException>(() => arena.Allocate(-1));
        arena.Reset();
        Check(arena.Used == 0 && arena.Peak == 64);
        arena.Dispose();
        Throws<ObjectDisposedException>(() => arena.Reset());

        var pool = new ObjectPool<List<int>>(1, list => list.Clear());
        var a = pool.Rent();
        var b = pool.Rent();
        a.Add(3);
        Check(a != b && pool.Live == 2);
        pool.Return(a);
        pool.Return(b);
        Check(pool.Retained == 1 && pool.Live == 0);
        Throws<ArgumentException>(() => pool.Return(b));
        Throws<ArgumentException>(() => pool.Return([]));
        var next = pool.Rent();
        Check(next == a && next.Count == 0);
        pool.Return(next);

        using var host = new EngineHost();
        host.Start();
        var result = 0;
        var firstJob = host.Schedule(_ => result = 6);
        var secondJob = host.Schedule(_ => host.Post(() => result *= 7), firstJob);
        secondJob.GetAwaiter().GetResult();
        Check(result == 6);
        host.Tick(0);
        Check(result == 42);
        var broken = host.Schedule(_ => throw new FormatException());
        var skipped = host.Schedule(_ => result = -1, broken);
        Throws<FormatException>(() => skipped.GetAwaiter().GetResult());
        var wait = new TaskCompletionSource();
        var canceled = host.Schedule(_ => result = -1, wait.Task);
        host.Dispose();
        Throws<OperationCanceledException>(() => canceled.GetAwaiter().GetResult());
        Check(result == 42);

        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents", "Codex");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, $"Toy3D-Log-{Guid.NewGuid():N}.jsonl");
        Console.WriteLine($"Test log: {path}");
        try
        {
            List<EngineLog> entries = [];
            using (var log = new EngineLogWriter(path, entries.Add))
            using (var engine = new EngineHost(log: log.Write))
            {
                engine.Log(LogSeverity.Trace, "Ignored", "trace");
                engine.Log(LogSeverity.Warning, "IO", "one\ntwo");
                Throws<InvalidOperationException>(() => engine.Require(false, "bad state"));
                Check(entries is [{ Category: "IO" }, { Severity: LogSeverity.Error, Category: "Assertion" }]);
            }
            var lines = File.ReadAllLines(path);
            Check(lines.Length == 2);
            using var json = JsonDocument.Parse(lines[0]);
            Check(json.RootElement.GetProperty("Message").GetString() == "one\ntwo");
        }
        finally { File.Delete(path); }
    }
}
