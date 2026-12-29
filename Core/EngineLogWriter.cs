using System.Text;
using System.Text.Json;

namespace Toy3D.Core;

/// <summary>One JSON record per line. The optional sink also receives the structured entry.</summary>
public sealed class EngineLogWriter : IDisposable
{
    private readonly Lock _gate = new();
    private readonly StreamWriter? _file;
    private readonly Action<EngineLog>? _sink;
    private bool _disposed;
    public LogSeverity Minimum { get; set; } = LogSeverity.Info;

    public EngineLogWriter(string? path = null, Action<EngineLog>? sink = null)
    {
        _sink = sink;
        if (path != null)
            _file = new StreamWriter(path, append: true, new UTF8Encoding(false)) { AutoFlush = true };
    }

    public void Write(EngineLog entry)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (entry.Severity < Minimum) return;
            _file?.WriteLine(JsonSerializer.Serialize(new
            {
                Time = DateTimeOffset.UtcNow, Severity = entry.Severity.ToString(), entry.Category,
                entry.Message, Error = entry.Error?.GetType().Name,
            }));
            _sink?.Invoke(entry);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _file?.Dispose();
        }
    }
}
