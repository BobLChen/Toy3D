using System.Diagnostics;

namespace RuntimeProfiling;

public readonly record struct StageMeasurement(string Name, TimeSpan Elapsed, long ThreadAllocatedBytes);

/// <summary>Pass this handle to instrumented code. The default handle disables all probes.</summary>
public readonly struct Profiler
{
    internal ProfileSession? Session { get; }

    internal Profiler(ProfileSession session) => Session = session;

    public bool IsEnabled => Session?.IsEnabled == true;
    internal ProfileSession? Recording => Session is { IsRecording: true } session ? session : null;

    /// <summary>Measure elapsed time and managed bytes on the current thread. Close in LIFO order.</summary>
    public Scope Begin(string name)
    {
        if (!IsEnabled)
        {
            return default;
        }
        if (!ProfileProtocol.IsValidLabel(name))
        {
            throw new ArgumentException("Use a nonblank label of up to 256 characters without control characters.", nameof(name));
        }
        return new Scope(Session!, name);
    }

    public void RecordError()
    {
        if (IsEnabled)
        {
            Interlocked.Increment(ref Session!.Errors);
        }
    }

    public readonly ref struct Scope
    {
        private readonly ProfileSession? _session;
        private readonly string? _name;
        private readonly Guid _parent;
        private readonly bool _recording;
        private readonly long _allocated;
        private readonly long _start;

        internal Scope(ProfileSession session, string name)
        {
            _session = session;
            _name = name;
            _recording = session.IsRecording;
            _parent = _recording ? session.Events.BeginStage(name, Volatile.Read(ref session.FrameId)) : default;
            _allocated = GC.GetAllocatedBytesForCurrentThread();
            _start = Stopwatch.GetTimestamp();
        }

        public void Dispose()
        {
            if (_session == null)
            {
                return;
            }
            long end = Stopwatch.GetTimestamp();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - _allocated;
            if (_recording)
            {
                _session.Events.EndStage(_parent, _start, end - _start, allocated);
            }
            _session.OnStage?.Invoke(new StageMeasurement(_name!, Stopwatch.GetElapsedTime(_start, end), allocated));
        }
    }
}
