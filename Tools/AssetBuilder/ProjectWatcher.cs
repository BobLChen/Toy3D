namespace Toy3D.Assets.Build;

/// <summary>Coalesce file events and serialize rebuilds. Publication is dispatched by the caller.</summary>
public sealed class ProjectWatcher : IAsyncDisposable
{
    private readonly FileSystemWatcher _watcher;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private long _revision;

    public ProjectWatcher(ProjectBuilder builder, Action<BuildResult> publish, Action<Exception> report)
    {
        _watcher = new FileSystemWatcher(builder.Paths.Sources)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.DirectoryName | NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        _watcher.Changed += Changed;
        _watcher.Created += Changed;
        _watcher.Deleted += Changed;
        _watcher.Renamed += Changed;
        _watcher.Error += (_, _) => Interlocked.Increment(ref _revision);
        _watcher.EnableRaisingEvents = true;
        var token = _stop.Token;
        _worker = Task.Run(async () =>
        {
            long processed = 0;
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(125));
            while (await timer.WaitForNextTickAsync(token))
            {
                long current = Interlocked.Read(ref _revision);
                if (processed == current) continue;
                await Task.Delay(100, token);
                if (current != Interlocked.Read(ref _revision)) continue;
                processed = current;
                try
                {
                    var result = builder.Build(token);
                    if (!token.IsCancellationRequested) publish(result);
                }
                catch (Exception error) when (!token.IsCancellationRequested) { report(error); }
            }
        });
    }

    private void Changed(object sender, FileSystemEventArgs args)
    {
        if (!args.FullPath.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            Interlocked.Increment(ref _revision);
    }

    public async ValueTask DisposeAsync()
    {
        _watcher.Dispose();
        _stop.Cancel();
        try { await _worker.ConfigureAwait(false); }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        finally { _stop.Dispose(); }
    }
}
