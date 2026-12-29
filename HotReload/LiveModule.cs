using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Channels;

namespace Toy3D.HotReload;

public static class ScriptSources
{
    // Exactly one owner of each edit. The CLI or VS manages its own metadata/IL/PDB deltas.
    public static bool Native { get; } = Environment.GetEnvironmentVariable("DOTNET_WATCH") == "1" ||
        Environment.GetEnvironmentVariable("TOY3D_HOT_RELOAD") != "scripts";

    public static string Root { get; } = typeof(ScriptSources).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "ScriptsRoot").Value!;
}

// The host owns the state and dispatches all activation and disposal on its UI or frame thread.
public sealed class LiveModule<T> : IDisposable where T : Delegate
{
    private readonly FileSystemWatcher _watcher;
    private readonly Channel<bool> _changes = Channel.CreateBounded<bool>(1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private readonly string _type;
    private readonly string _method;
    private readonly Action<Action> _post;
    private readonly Action<T> _install;
    private readonly Action<string, bool> _report;
    private AssemblyLoadContext? _active;
    private long _revision;
    private bool _disposed;

    public LiveModule(string directory, string type, string method, Action<Action> post,
        Action<T> install, Action<string, bool> report)
    {
        _type = type;
        _method = method;
        _post = post;
        _install = install;
        _report = report;
        _watcher = new FileSystemWatcher(Path.GetFullPath(directory))
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size,
        };
        _watcher.Changed += Changed;
        _watcher.Created += Changed;
        _watcher.Deleted += Changed;
        _watcher.Renamed += Changed;
        _watcher.Error += (_, _) => _changes.Writer.TryWrite(true);
        try { _watcher.EnableRaisingEvents = true; }
        catch
        {
            _watcher.Dispose();
            _stop.Dispose();
            throw;
        }
        _changes.Writer.TryWrite(true);
        var compiler = new ModuleCompiler(_watcher.Path);
        _worker = Task.Run(() => WatchAsync(compiler, _stop.Token));
    }

    private void Changed(object sender, FileSystemEventArgs args)
    {
        // Folder moves can add or remove many sources in one notification.
        if (args.ChangeType != WatcherChangeTypes.Changed ||
            args.FullPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            _changes.Writer.TryWrite(true);
    }

    private async Task WatchAsync(ModuleCompiler compiler, CancellationToken token)
    {
        var reader = _changes.Reader;
        try
        {
            while (await reader.WaitToReadAsync(token))
            {
                // Editors frequently save via a temporary file followed by a rename.
                do
                {
                    reader.TryRead(out _);
                    await Task.Delay(120, token);
                } while (reader.TryPeek(out _));

                var elapsed = Stopwatch.StartNew();
                try
                {
                    ModuleImage? image;
                    for (int attempt = 0; ; attempt++)
                    {
                        try { image = compiler.Compile(token); break; }
                        catch (IOException) when (attempt < 3) { await Task.Delay(60, token); }
                    }
                    long milliseconds = elapsed.ElapsedMilliseconds;
                    if (image != null) Publish(() => Activate(image, milliseconds));
                }
                catch (Exception ex)
                {
                    token.ThrowIfCancellationRequested();
                    Publish(() => _report($"{_type}  ·  {ex.Message}", true));
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void Publish(Action apply)
    {
        long revision = Interlocked.Increment(ref _revision);
        _post(() =>
        {
            if (!_disposed && revision == Interlocked.Read(ref _revision)) apply();
        });
    }

    private void Activate(ModuleImage image, long milliseconds)
    {
        var next = new AssemblyLoadContext(_type, isCollectible: true);
        try
        {
            using var dll = new MemoryStream(image.Dll);
            using var pdb = new MemoryStream(image.Pdb);
            var assembly = next.LoadFromStream(dll, pdb);
            var type = assembly.GetType(_type, throwOnError: true)!;
            var method = type.GetMethod(_method, BindingFlags.Public | BindingFlags.Static)
                ?? throw new MissingMethodException(_type, _method);
            _install(method.CreateDelegate<T>());
        }
        catch (Exception ex)
        {
            next.Unload();
            _report($"{_type}  ·  {ex.Message}", true);
            return;
        }

        _active?.Unload();
        _active = next;
        var files = image.ChangedFiles == 1 ? "1 file" : $"{image.ChangedFiles} files";
        _report($"{_type}  ·  {files} changed  ·  {milliseconds} ms", false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _watcher.Dispose();
        _stop.Cancel();
        _worker.GetAwaiter().GetResult();
        _stop.Dispose();
        _active?.Unload();
        _active = null;
    }
}
