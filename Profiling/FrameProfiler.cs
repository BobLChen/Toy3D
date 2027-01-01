using System.Diagnostics;

namespace RuntimeProfiling;

/// <summary>Optional frame and event-loop counters for a single rendering thread.</summary>
public sealed class FrameProfiler(Profiler profiler)
{
    private long _eventsTicks;
    private long _updateTicks;
    private long _polls;
    private int _collections;

    public Profiler Profiler { get; } = profiler;
    public long FrameId => Profiler.Session?.FrameId ?? 0;

    // Polling can be far more frequent than rendering. Only publish the per-frame totals.
    public Timer MeasureEvents() => Profiler.Recording != null ? new Timer(this, update: false) : default;
    public Timer MeasureUpdate() => Profiler.Recording != null ? new Timer(this, update: true) : default;

    public readonly ref struct Timer
    {
        private readonly FrameProfiler? _owner;
        private readonly bool _update;
        private readonly long _start;

        internal Timer(FrameProfiler owner, bool update)
        {
            _owner = owner;
            _update = update;
            _start = Stopwatch.GetTimestamp();
        }

        public void Dispose()
        {
            if (_owner == null)
            {
                return;
            }
            long elapsed = Stopwatch.GetTimestamp() - _start;
            if (_update)
            {
                _owner._updateTicks += elapsed;
                _owner._polls++;
            }
            else
            {
                _owner._eventsTicks += elapsed;
            }
        }
    }

    public Profiler.Scope BeginFrame()
    {
        if (!Profiler.IsEnabled)
        {
            return default;
        }

        var session = Profiler.Session!;
        long frame = Interlocked.Increment(ref session.FrameId);
        if (!session.IsRecording) return Profiler.Begin("Frame");
        session.Events.Pump(_polls, _eventsTicks, _updateTicks);
        _polls = _eventsTicks = _updateTicks = 0;
        int collections = GC.CollectionCount(0);
        if (_collections != collections)
        {
            _collections = collections;
            var memory = GC.GetGCMemoryInfo();
            session.Events.HeapAfterGc(memory.Index, memory.Generation, memory.HeapSizeBytes, memory.FragmentedBytes,
                memory.TotalCommittedBytes, memory.PauseDurations[0].Ticks + memory.PauseDurations[1].Ticks);
        }
        session.Events.Frame(frame, GC.GetTotalAllocatedBytes(), Stopwatch.Frequency);
        return Profiler.Begin("Frame");
    }

    /// <summary>Nonnegative result codes indicate a successful presentation.</summary>
    public void ReportPresentation(long image, long result)
    {
        if (Profiler.Recording is { } session)
        {
            if (result >= 0)
            {
                session.Presented++;
            }
            session.Events.Presented(FrameId, image, result);
        }
    }
}
