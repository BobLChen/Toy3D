using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Channels;

namespace Toy3D.HotReload;

// The host owns the state and dispatches all activation and disposal on its UI or frame thread.
public sealed class LiveAssembly : IDisposable
{
    private readonly FileSystemWatcher _watcher;
    private readonly Channel<bool> _changes = Channel.CreateBounded<bool>(1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private readonly string _name;
    private readonly Action<Action> _post;
    private readonly Action<Assembly, IReadOnlySet<string>> _install;
    private readonly Action<string, bool> _report;
    private AssemblyLoadContext? _active;
    private IReadOnlyDictionary<string, ImmutableArray<byte>> _activeSources = ImmutableDictionary<string, ImmutableArray<byte>>.Empty;
    private readonly Lock _publication = new();
    private Action? _pending;
    private long _revision;
    private bool _disposed;

    public LiveAssembly(string directory, string name, Action<Action> post,
        Action<Assembly, IReadOnlySet<string>> install, Action<string, bool> report)
    {
        _name = name;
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
                    Publish(() => _report($"{_name}  ·  {ex.Message}", true));
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void Publish(Action apply)
    {
        // Queued callbacks keep only a revision. A busy UI thread must not retain
        // the DLL, PDB and source snapshot of every superseded compilation.
        long revision;
        lock (_publication)
        {
            revision = ++_revision;
            _pending = apply;
        }
        _post(() =>
        {
            Action? latest;
            lock (_publication)
            {
                if (revision != _revision) return;
                latest = _pending;
                _pending = null;
            }
            if (!_disposed) latest?.Invoke();
        });
    }

    private void Activate(ModuleImage image, long milliseconds)
    {
        var changed = image.ChangesSince(_activeSources);
        var next = new AssemblyLoadContext(_name, isCollectible: true);
        try
        {
            using var dll = new MemoryStream(image.Dll);
            using var pdb = new MemoryStream(image.Pdb);
            var assembly = next.LoadFromStream(dll, pdb);
            _install(assembly, changed);
        }
        catch (Exception ex)
        {
            next.Unload();
            _report($"{_name}  ·  {ex.Message}", true);
            return;
        }

        _active?.Unload();
        _active = next;
        _activeSources = image.Sources;
        var files = changed.Count == 1 ? "1 file" : $"{changed.Count} files";
        _report($"{_name}  ·  {files} changed  ·  {milliseconds} ms", false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _watcher.Dispose();
        _stop.Cancel();
        _worker.GetAwaiter().GetResult();
        _stop.Dispose();
        _pending = null;
        _active?.Unload();
        _active = null;
        _activeSources = ImmutableDictionary<string, ImmutableArray<byte>>.Empty;
    }
}
