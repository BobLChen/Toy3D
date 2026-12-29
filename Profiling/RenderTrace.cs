using System.Diagnostics;
using System.Diagnostics.Tracing;

namespace Toy3D;

// A single, stable GUID lets the recorder subscribe before the suspended process starts.
[EventSource(Name = "Toy3D-Rendering", Guid = "d154c54d-372b-4553-974c-0b60977cc042")]
internal sealed class RenderTrace : EventSource
{
    public static readonly RenderTrace Log = new();
    private long _frame;
    private long _operation;
    private int _collections;
    private long _eventsTicks;
    private long _updateTicks;
    private long _polls;
    private long _errors;

    public long Errors => Interlocked.Read(ref _errors);

    [NonEvent]
    public void RecordError() => Interlocked.Increment(ref _errors);

    // The window loop polls much faster than Render. Emit totals once per frame.
    [NonEvent]
    public void Poll(long start, long afterEvents)
    {
        _eventsTicks += afterEvents - start;
        _updateTicks += Stopwatch.GetTimestamp() - afterEvents;
        _polls++;
    }

    [NonEvent]
    public Scope BeginFrame()
    {
        if (!IsEnabled())
        {
            return default;
        }

        _frame++;
        Pump(_polls, _eventsTicks, _updateTicks);
        _polls = _eventsTicks = _updateTicks = 0;
        int collections = GC.CollectionCount(0);
        if (_collections != collections)
        {
            _collections = collections;
            var memory = GC.GetGCMemoryInfo();
            HeapAfterGc(memory.Index, memory.Generation, memory.HeapSizeBytes, memory.FragmentedBytes,
                memory.TotalCommittedBytes, memory.PauseDurations[0].Ticks + memory.PauseDurations[1].Ticks);
        }
        Frame(_frame, GC.GetTotalAllocatedBytes(), Stopwatch.Frequency);
        return Begin("Frame");
    }

    [NonEvent]
    public Scope Begin(string name) => IsEnabled() ? new Scope(this, name) : default;

    public readonly ref struct Scope
    {
        private readonly RenderTrace? _trace;
        private readonly Guid _parent;
        private readonly long _allocated;
        private readonly long _start;

        internal Scope(RenderTrace trace, string name)
        {
            _trace = trace;
            long id = Interlocked.Increment(ref trace._operation);
            // Synchronous scopes only. Avoid allocating an AsyncLocal activity per marker.
            var activity = new Guid(Environment.ProcessId, 0, 0, (byte)id, (byte)(id >> 8),
                (byte)(id >> 16), (byte)(id >> 24), (byte)(id >> 32), (byte)(id >> 40),
                (byte)(id >> 48), (byte)(id >> 56));
            SetCurrentThreadActivityId(activity, out _parent);
            trace.StageStart(_parent, name, trace._frame, "Name");
            _allocated = GC.GetAllocatedBytesForCurrentThread();
            _start = Stopwatch.GetTimestamp();
        }

        public void Dispose()
        {
            if (_trace == null)
            {
                return;
            }
            try
            {
                _trace.StageStop(_start, Stopwatch.GetTimestamp() - _start,
                    GC.GetAllocatedBytesForCurrentThread() - _allocated);
            }
            finally
            {
                SetCurrentThreadActivityId(_parent);
            }
        }
    }

    [Event(1, Task = (EventTask)1, Opcode = EventOpcode.Start, ActivityOptions = EventActivityOptions.Disable)]
    private unsafe void StageStart(Guid relatedActivityId, string Name, long FrameId, string ScopeLabelField)
    {
        fixed (char* name = Name, label = ScopeLabelField)
        {
            EventData* data = stackalloc EventData[3];
            data[0] = new() { DataPointer = (nint)name, Size = (Name.Length + 1) * sizeof(char) };
            data[1] = new() { DataPointer = (nint)(&FrameId), Size = sizeof(long) };
            data[2] = new() { DataPointer = (nint)label, Size = (ScopeLabelField.Length + 1) * sizeof(char) };
            WriteEventWithRelatedActivityIdCore(1, &relatedActivityId, 3, data);
        }
    }

    [Event(2, Task = (EventTask)1, Opcode = EventOpcode.Stop, ActivityOptions = EventActivityOptions.Disable)]
    private void StageStop(long StartQpc, long ElapsedQpc, long ThreadAllocatedBytes) =>
        WriteEvent(2, StartQpc, ElapsedQpc, ThreadAllocatedBytes);

    [Event(3)]
    private void Frame(long FrameId, long AllocatedBytes, long QpcFrequency) =>
        WriteEvent(3, FrameId, AllocatedBytes, QpcFrequency);

    [Event(4)]
    private void Pump(long Polls, long DoEventsQpc, long DoUpdateQpc) =>
        WriteEvent(4, Polls, DoEventsQpc, DoUpdateQpc);

    [Event(5)]
    private void HeapAfterGc(long Index, int Generation, long HeapBytes, long FragmentedBytes,
        long CommittedBytes, long Pause100ns) =>
        WriteEvent(5, Index, Generation, HeapBytes, FragmentedBytes, CommittedBytes, Pause100ns);

    [Event(6)]
    public void DeviceMemory(string Operation, ulong MemoryObjectId, ulong Bytes, int Heap,
        int ObjectType, ulong Handle, long FrameId) =>
        WriteEvent(6, Operation, MemoryObjectId, Bytes, Heap, ObjectType, Handle, FrameId);

    [Event(7)]
    public void HeapBudget(long Heap, long UsageBytes, long BudgetBytes) =>
        WriteEvent(7, Heap, UsageBytes, BudgetBytes);

    [Event(8)]
    public void CaptureFinished(long Frames, long AllocatedBytes, long Errors) =>
        WriteEvent(8, Frames, AllocatedBytes, Errors);

    [Event(9)]
    public void Presented(long FrameId, long Image, long Result) => WriteEvent(9, FrameId, Image, Result);

    [Event(10)]
    public void AllocationSample(long UtcTicks, long ThreadId, long SampledBytes, string TypeName) =>
        WriteEvent(10, UtcTicks, ThreadId, SampledBytes, TypeName);

    [Event(11)]
    public void RuntimeGc(long UtcTicks, long ThreadId, string Phase) =>
        WriteEvent(11, UtcTicks, ThreadId, Phase);

    [Event(12)]
    public void Session(long QpcFrequency) => WriteEvent(12, QpcFrequency);

    public long FrameId => Volatile.Read(ref _frame);
}
