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

    [System.Runtime.CompilerServices.InlineArray(3)]
    private struct StageFields
    {
        private EventData _first;
    }

    [Event(ProfileProtocol.StageStart, Task = (EventTask)1, Opcode = EventOpcode.Start, ActivityOptions = EventActivityOptions.Disable)]
    public unsafe void StageStart(Guid relatedActivityId, string Name, long FrameId, string ScopeLabelField)
    {
        fixed (char* name = Name, label = ScopeLabelField)
        {
            var data = new StageFields();
            data[0] = new() { DataPointer = (nint)name, Size = (Name.Length + 1) * sizeof(char) };
            data[1] = new() { DataPointer = (nint)(&FrameId), Size = sizeof(long) };
            data[2] = new() { DataPointer = (nint)label, Size = (ScopeLabelField.Length + 1) * sizeof(char) };
            WriteEventWithRelatedActivityIdCore(ProfileProtocol.StageStart, &relatedActivityId, 3, (EventData*)&data);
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
    public void HeapAfterGc(long Index, int Generation, long HeapBytes, long FragmentedBytes,
        long CommittedBytes, long Pause100ns) =>
        WriteEvent(ProfileProtocol.HeapAfterGc, Index, Generation, HeapBytes, FragmentedBytes, CommittedBytes, Pause100ns);

    [Event(ProfileProtocol.DeviceMemory)]
    public void DeviceMemory(string Operation, ulong MemoryObjectId, ulong Bytes, int Heap,
        int ObjectType, ulong Handle, long FrameId) =>
        WriteEvent(ProfileProtocol.DeviceMemory, Operation, MemoryObjectId, Bytes, Heap, ObjectType, Handle, FrameId);

    [Event(ProfileProtocol.HeapBudget)]
    public void HeapBudget(long Heap, long UsageBytes, long BudgetBytes) =>
        WriteEvent(ProfileProtocol.HeapBudget, Heap, UsageBytes, BudgetBytes);

    [Event(ProfileProtocol.CaptureFinished)]
    public void CaptureFinished(long Frames, long AllocatedBytes, long Errors) =>
        WriteEvent(ProfileProtocol.CaptureFinished, Frames, AllocatedBytes, Errors);

    [Event(ProfileProtocol.Presented)]
    public void Presented(long FrameId, long Image, long Result) => WriteEvent(ProfileProtocol.Presented, FrameId, Image, Result);

    [Event(ProfileProtocol.AllocationSample)]
    public void AllocationSample(long UtcTicks, long ThreadId, long SampledBytes, string TypeName) =>
        WriteEvent(ProfileProtocol.AllocationSample, UtcTicks, ThreadId, SampledBytes, TypeName);

    [Event(ProfileProtocol.RuntimeGc)]
    public void RuntimeGc(long UtcTicks, long ThreadId, string Phase) =>
        WriteEvent(ProfileProtocol.RuntimeGc, UtcTicks, ThreadId, Phase);

    [Event(ProfileProtocol.Session)]
    public void Session(long QpcFrequency) => WriteEvent(ProfileProtocol.Session, QpcFrequency);
}
