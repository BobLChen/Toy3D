using System.Threading.Channels;

namespace Toy3D.Assets.Build;

/// <summary>Coalesce file events and serialize rebuilds. Publication is dispatched by the caller.</summary>
public sealed class ProjectWatcher : IAsyncDisposable
{
    private readonly FileSystemWatcher _watcher;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private readonly Channel<bool> _changes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.DropWrite,
    });
    private readonly Lazy<Task> _shutdown;

    public ProjectWatcher(ProjectBuilder builder, Action<BuildResult> publish, Action<Exception> report)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(publish);
        ArgumentNullException.ThrowIfNull(report);
        _watcher = new FileSystemWatcher(builder.Paths.Sources)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.DirectoryName | NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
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
        _shutdown = new(ShutdownAsync);
        var token = _stop.Token;
        _worker = Task.Run(async () =>
        {
            var reader = _changes.Reader;
            while (!token.IsCancellationRequested)
            {
                // A single pending signal covers any burst, including edits during a build.
                await reader.ReadAsync(token);
                do { await Task.Delay(100, token); } while (reader.TryRead(out _));
                try
                {
                    BuildResult result;
                    for (int retry = 0; ; retry++)
                    {
                        try { result = builder.Build(token); break; }
                        catch (IOException) when (retry < 3)
                        {
                            // Saving applications can hold an exclusive handle beyond the
                            // last notification. Closing it need not produce another event.
                            await Task.Delay(100 << retry, token);
                        }
                    }
                    if (!token.IsCancellationRequested) publish(result);
                }
                catch (Exception error)
                {
                    if (!token.IsCancellationRequested) report(error);
                }
            }
        });
    }

    private void Changed(object sender, FileSystemEventArgs args)
    {
        if (!Temporary(args.FullPath) || args is RenamedEventArgs renamed && !Temporary(renamed.OldFullPath))
            _changes.Writer.TryWrite(true);

        static bool Temporary(string path) => path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);
    }

    public ValueTask DisposeAsync() => new(_shutdown.Value);

    private async Task ShutdownAsync()
    {
        _watcher.Dispose();
        _stop.Cancel();
        try { await _worker.ConfigureAwait(false); }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        finally { _stop.Dispose(); }
    }
}
