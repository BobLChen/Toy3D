using System.Diagnostics.Tracing;

namespace RuntimeProfiling;

[EventSource(Name = "RuntimeProfiling", Guid = ProfileProtocol.ProviderGuid)]
internal sealed class ProfileEvents : EventSource
{
    private long _operation;

    [NonEvent]
    public Guid BeginStage(string name, long frame)
    {
        long id = Interlocked.Increment(ref _operation);
        // Synchronous scopes only. Avoid allocating an AsyncLocal activity per marker.
        var activity = new Guid(Environment.ProcessId, 0, 0, (byte)id, (byte)(id >> 8),
            (byte)(id >> 16), (byte)(id >> 24), (byte)(id >> 32), (byte)(id >> 40),
            (byte)(id >> 48), (byte)(id >> 56));
        SetCurrentThreadActivityId(activity, out var parent);
        try
        {
            StageStart(parent, name, frame, "Name");
            return parent;
        }
        catch
        {
            SetCurrentThreadActivityId(parent);
            throw;
        }
    }

    [NonEvent]
    public void EndStage(Guid parent, long start, long elapsed, long allocated)
    {
        try
        {
            StageStop(start, elapsed, allocated);
        }
        finally
        {
            SetCurrentThreadActivityId(parent);
        }
    }

    // Avoid the params-array overload for mixed payloads. The descriptors are
    // consumed synchronously while the values and pinned UTF-16 strings are live.
    [NonEvent]
    private static unsafe EventData Field<T>(T* value) where T : unmanaged =>
        new() { DataPointer = (nint)value, Size = sizeof(T) };

    [NonEvent]
    private static unsafe EventData Text(char* value, int length) =>
        new() { DataPointer = (nint)value, Size = checked((length + 1) * sizeof(char)) };

    [Event(ProfileProtocol.StageStart, Task = (EventTask)1, Opcode = EventOpcode.Start, ActivityOptions = EventActivityOptions.Disable)]
    public unsafe void StageStart(Guid relatedActivityId, string Name, long FrameId, string ScopeLabelField)
    {
        fixed (char* name = Name, label = ScopeLabelField)
        {
            EventData* data = stackalloc EventData[3] { Text(name, Name.Length), Field(&FrameId), Text(label, ScopeLabelField.Length) };
            WriteEventWithRelatedActivityIdCore(ProfileProtocol.StageStart, &relatedActivityId, 3, data);
        }
    }

    [Event(ProfileProtocol.StageStop, Task = (EventTask)1, Opcode = EventOpcode.Stop, ActivityOptions = EventActivityOptions.Disable)]
    public void StageStop(long StartQpc, long ElapsedQpc, long ThreadAllocatedBytes) =>
        WriteEvent(ProfileProtocol.StageStop, StartQpc, ElapsedQpc, ThreadAllocatedBytes);

    [Event(ProfileProtocol.Frame)]
    public void Frame(long FrameId, long AllocatedBytes, long QpcFrequency) =>
        WriteEvent(ProfileProtocol.Frame, FrameId, AllocatedBytes, QpcFrequency);

    [Event(ProfileProtocol.Pump)]
    public void Pump(long Polls, long DoEventsQpc, long DoUpdateQpc) =>
        WriteEvent(ProfileProtocol.Pump, Polls, DoEventsQpc, DoUpdateQpc);

    [Event(ProfileProtocol.HeapAfterGc)]
    public unsafe void HeapAfterGc(long Index, int Generation, long HeapBytes, long FragmentedBytes,
        long CommittedBytes, long Pause100ns)
    {
        EventData* data = stackalloc EventData[6]
        {
            Field(&Index), Field(&Generation), Field(&HeapBytes), Field(&FragmentedBytes), Field(&CommittedBytes), Field(&Pause100ns),
        };
        WriteEventCore(ProfileProtocol.HeapAfterGc, 6, data);
    }

    [Event(ProfileProtocol.DeviceMemory)]
    public unsafe void DeviceMemory(string Operation, ulong MemoryObjectId, ulong Bytes, int Heap,
        int ObjectType, ulong Handle, long FrameId)
    {
        fixed (char* operation = Operation)
        {
            EventData* data = stackalloc EventData[7]
            {
                Text(operation, Operation.Length), Field(&MemoryObjectId), Field(&Bytes), Field(&Heap),
                Field(&ObjectType), Field(&Handle), Field(&FrameId),
            };
            WriteEventCore(ProfileProtocol.DeviceMemory, 7, data);
        }
    }

    [Event(ProfileProtocol.HeapBudget)]
    public void HeapBudget(long Heap, long UsageBytes, long BudgetBytes) =>
        WriteEvent(ProfileProtocol.HeapBudget, Heap, UsageBytes, BudgetBytes);

    [Event(ProfileProtocol.CaptureFinished)]
    public void CaptureFinished(long Frames, long AllocatedBytes, long Errors) =>
        WriteEvent(ProfileProtocol.CaptureFinished, Frames, AllocatedBytes, Errors);

    [Event(ProfileProtocol.Presented)]
    public void Presented(long FrameId, long Image, long Result) => WriteEvent(ProfileProtocol.Presented, FrameId, Image, Result);

    [Event(ProfileProtocol.AllocationSample)]
    public unsafe void AllocationSample(long UtcTicks, long ThreadId, long SampledBytes, string TypeName)
    {
        fixed (char* type = TypeName)
        {
            EventData* data = stackalloc EventData[4]
            {
                Field(&UtcTicks), Field(&ThreadId), Field(&SampledBytes), Text(type, TypeName.Length),
            };
            WriteEventCore(ProfileProtocol.AllocationSample, 4, data);
        }
    }

    [Event(ProfileProtocol.RuntimeGc)]
    public unsafe void RuntimeGc(long UtcTicks, long ThreadId, string Phase)
    {
        fixed (char* phase = Phase)
        {
            EventData* data = stackalloc EventData[3] { Field(&UtcTicks), Field(&ThreadId), Text(phase, Phase.Length) };
            WriteEventCore(ProfileProtocol.RuntimeGc, 3, data);
        }
    }

    [Event(ProfileProtocol.Session)]
    public void Session(long QpcFrequency) => WriteEvent(ProfileProtocol.Session, QpcFrequency);
}
