using System.Diagnostics;
using System.Runtime.CompilerServices;

internal static class Tests
{
    private static int _count;

    public static void Check(bool success, [CallerArgumentExpression(nameof(success))] string? description = null)
    {
        if (!success) throw new InvalidOperationException($"Failed: {description}");
        _count++;
    }

    public static void Reject<T>(Action invalid, [CallerArgumentExpression(nameof(invalid))] string? description = null)
        where T : Exception
    {
        try { invalid(); }
        catch (T) { _count++; return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}: {description}");
    }

    public static void Measure(string name, Action test)
    {
        int before = _count;
        long time = Stopwatch.GetTimestamp();
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        test();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Console.WriteLine($"PASS · {name} · {_count - before} checks · {Stopwatch.GetElapsedTime(time).TotalMilliseconds:F1} ms · " +
            $"{allocated / 1024.0:F1} KB allocated on caller");
    }
}

internal sealed class TestDirectory : IDisposable
{
    private readonly string _parent = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Documents", "Codex");
    public string Root { get; }

    public TestDirectory()
    {
        Root = Path.Combine(_parent, $"Toy3D-Test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Root);
        Console.WriteLine($"Test inputs: {Root}");
    }

    public void Dispose()
    {
        var info = new DirectoryInfo(Root);
        if (info.Parent?.FullName != _parent || !info.Name.StartsWith("Toy3D-Test-", StringComparison.Ordinal) ||
            info.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Unexpected temporary directory.");
        info.Delete(recursive: true);
    }
}
