using System.Diagnostics;

namespace RuntimeProfiling;

// One provider per process. Only the owner creates and closes it. Callers get a non-owning handle.
public sealed class ProfileSession : IDisposable
{
    private static int s_active;
    private readonly RuntimeGcListener? _listener;
    private int _disposed;

    internal ProfileEvents Events { get; }
    internal bool Tracing { get; }
    internal Action<StageMeasurement>? OnStage { get; }
    internal long FrameId;
    internal long Presented;
    internal long Errors;

    public Profiler Profiler { get; }

    /// <param name="onStage">Optional synchronous callback on the measured thread.</param>
    /// <param name="collectGc">Forward runtime GC samples when an event recorder is attached.</param>
    public ProfileSession(Action<StageMeasurement>? onStage = null, bool collectGc = true)
    {
        if (Interlocked.Exchange(ref s_active, 1) != 0)
        {
            throw new InvalidOperationException("A profiling session is already active.");
        }

        try
        {
            Events = new ProfileEvents();
            Tracing = Events.IsEnabled();
            OnStage = onStage;
            if (Tracing || onStage != null)
            {
                Profiler = new Profiler(this);
            }
            if (Tracing)
            {
                Events.Session(Stopwatch.Frequency);
                if (collectGc)
                {
                    _listener = new RuntimeGcListener(Events);
                }
            }
        }
        catch
        {
            Events?.Dispose();
            Volatile.Write(ref s_active, 0);
            throw;
        }
    }

    internal bool IsEnabled => Volatile.Read(ref _disposed) == 0 && (OnStage != null || Tracing && Events.IsEnabled());
    internal bool IsRecording => Tracing && Volatile.Read(ref _disposed) == 0 && Events.IsEnabled();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        try
        {
            _listener?.Dispose();
            if (Tracing && Events.IsEnabled())
            {
                Events.CaptureFinished(Presented, GC.GetTotalAllocatedBytes(), Errors);
            }
        }
        finally
        {
            Events.Dispose();
            Volatile.Write(ref s_active, 0);
        }
    }
}
