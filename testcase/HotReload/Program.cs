using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Toy3D.HotReload;

if (args is []) ProjectCoverage.Check();

var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
    "Documents", "Codex", $"Toy3D-HotReload-{Guid.NewGuid():N}");
Directory.CreateDirectory(directory);
Console.WriteLine($"Test sources: {directory}");
var source = Path.Combine(directory, "Entry.cs");
var helper = Path.Combine(directory, "Value.cs");
var staging = Path.Combine(directory, "Entry.tmp");
using var queue = new BlockingCollection<Action>();
var contexts = new List<WeakReference>();
Func<int>? current = null;
string? message = null;
bool error = false;

try
{
    if (args is [] or ["--scan"]) SourceScanCases.Run(directory);
    if (args is ["--scan"]) return;
    Exercise();
    for (int i = 0; i < 10 && contexts.Any(c => c.IsAlive); i++)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }
    if (contexts.Any(c => c.IsAlive)) throw new Exception("Retired script context is still rooted.");
    Console.WriteLine($"PASS · {contexts.Count} versions activated and collected.");
}
finally
{
    File.Delete(staging);
    File.Delete(source);
    File.Delete(helper);
    Directory.Delete(directory);
}

// Let the JIT release all temporary delegate references before testing collection.
[MethodImpl(MethodImplOptions.NoInlining)]
void Exercise()
{
    Save("Value.Number");
    File.WriteAllText(helper, "static class Value { public const int Number = 1; }");
    using var module = new LiveModule<Func<int>>(directory, "Entry", "Run", queue.Add, Install, Report);
    Expect(1, "2 files changed");

    // Replacing a file, touching it again and saving a burst must not publish duplicate versions.
    File.WriteAllText(staging, Code("Value.Number + 1"));
    File.Move(staging, source, overwrite: true);
    Expect(2, "1 file changed");
    Save("Value.Number + 1");
    if (queue.TryTake(out _, 350)) throw new Exception("Unchanged source was recompiled.");
    for (int i = 3; i <= 25; i++) Save(i.ToString());
    Expect(25, "1 file changed");

    Save("missing");
    Expect(25, "Entry.cs(", failure: true);
    Save("throw new System.Exception(\"invalid control\")");
    Expect(25, "invalid control", failure: true);
    Save("Value.Number + 30");
    Expect(31, "1 file changed");
    File.Delete(helper);
    Expect(31, "CS0103", failure: true);
    File.WriteAllText(helper, "static class Value { public static int Number => 12; }");
    Expect(42, "1 file changed");

    // Leave a successful build waiting on the host while another file changes.
    File.WriteAllText(helper, "static class Value { public const int Number = 14; }");
    if (!queue.TryTake(out var skipped, 10000)) throw new Exception("Missing postponed update.");
    Save("Value.Number + 40");
    if (!queue.TryTake(out var latest, 10000)) throw new Exception("Missing subsequent update.");
    skipped();
    if (current!() != 42) throw new Exception("A superseded build was installed.");
    latest();
    if (current!() != 54 || message?.Contains("2 files changed") != true)
        throw new Exception($"Lost edits across skipped builds: {message}");

    File.WriteAllText(helper, "static class Value { public const int Number = Unknown; }");
    Expect(54, "CS0103", failure: true);
    Save("Value.Number + 50");
    Expect(54, "CS0103", failure: true);
    File.WriteAllText(helper, "static class Value { public const int Number = 15; }");
    Expect(65, "2 files changed");

    Save("Value.Number > 0 ? throw new System.Exception(\"install failed\") : 70");
    Expect(65, "install failed", failure: true);
    File.WriteAllText(helper, "static class Value { public const int Number = -1; }");
    Expect(70, "2 files changed");

    Save("123");
    if (!queue.TryTake(out var late, 10000)) throw new Exception("Missing queued update.");
    module.Dispose();
    late();
    if (current!() != 70 || contexts.Count != 8) throw new Exception("Unexpected activation after shutdown.");
    current = null;
}

static string Code(string expression) => $"public static class Entry {{ public static int Run() => {expression}; }}";
void Save(string expression) => File.WriteAllText(source, Code(expression));

void Install(Func<int> next)
{
    _ = next(); // Simulate the inspector constructing controls before committing the change.
    contexts.Add(new WeakReference(AssemblyLoadContext.GetLoadContext(next.Method.Module.Assembly)));
    current = next;
}

void Report(string text, bool failed)
{
    message = text;
    error = failed;
    Console.WriteLine(text);
}

void Expect(int value, string contains, bool failure = false)
{
    message = null;
    if (!queue.TryTake(out var apply, 15000)) throw new TimeoutException($"No update for {contains}.");
    apply();
    if (error != failure || message?.Contains(contains) != true || current?.Invoke() != value)
        throw new Exception($"Expected '{contains}' and result {value}, got '{message}' and {current?.Invoke()}.");
}
