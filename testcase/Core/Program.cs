using System.Diagnostics;
using System.Runtime.CompilerServices;

var suites = new Dictionary<string, Action>(StringComparer.OrdinalIgnoreCase)
{
    ["core"] = CoreCases.Run,
    ["entities"] = EntityCases.Run,
    ["geometry"] = GeometryCases.Run,
    ["services"] = ServiceCases.Run,
    ["objects"] = ObjectCases.Run,
    ["reflection"] = ReflectionCases.Run,
    ["serialization"] = SerializationCases.Run,
    ["integration"] = IntegrationCases.Run,
};
if (args.Any(arg => !suites.ContainsKey(arg)))
    throw new ArgumentException($"Expected one or more of: {string.Join(", ", suites.Keys)}");
foreach (var (name, run) in suites)
{
    if (args.Length != 0 && !args.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
    int before = Verify.Count;
    long start = Stopwatch.GetTimestamp();
    run();
    Console.WriteLine($"PASS · {name} · {Verify.Count - before} checks · {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms");
}
Console.WriteLine($"PASS · {Verify.Count} checks");

internal static class Verify
{
    public static int Count { get; private set; }

    public static void Check(bool passed, [CallerArgumentExpression(nameof(passed))] string? what = null)
    {
        if (!passed) throw new InvalidOperationException($"Failed: {what}");
        Count++;
    }

    public static T Throws<T>(Action action, [CallerArgumentExpression(nameof(action))] string? what = null) where T : Exception
    {
        try { action(); }
        catch (T expected) { Count++; return expected; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}: {what}");
    }
}
