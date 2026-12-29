namespace RuntimeProfiling;

public enum MemoryOperation
{
    Allocate,
    Free,
    Import,
    Unimport,
    AllocationFailed,
}

/// <summary>Tracks one device's opaque allocation IDs, including releases without a size.</summary>
public sealed class DeviceMemoryTracker(Profiler profiler)
{
    private readonly Dictionary<ulong, (ulong Bytes, int Heap)> _allocations = [];

    public (ulong Bytes, int Heap) Record(MemoryOperation operation, ulong id, ulong bytes = 0,
        int heap = -1, int objectType = 0, ulong handle = 0)
    {
        lock (_allocations)
        {
            switch (operation)
            {
                case MemoryOperation.Allocate:
                case MemoryOperation.Import:
                    if (!_allocations.TryAdd(id, (bytes, heap)))
                    {
                        profiler.RecordError();
                    }
                    break;
                case MemoryOperation.Free:
                case MemoryOperation.Unimport:
                    if (!_allocations.Remove(id, out var allocation))
                    {
                        allocation = (0, -1);
                        profiler.RecordError();
                    }
                    (bytes, heap) = allocation;
                    break;
                case MemoryOperation.AllocationFailed:
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(operation));
            }

            if (profiler.IsEnabled)
            {
                var session = profiler.Session!;
                session.Events.DeviceMemory(operation.ToString(), id, bytes, heap, objectType, handle,
                    Volatile.Read(ref session.FrameId));
            }
            return (bytes, heap);
        }
    }

    public void ReportBudget(int heap, long usageBytes, long budgetBytes)
    {
        if (profiler.IsEnabled)
        {
            profiler.Session!.Events.HeapBudget(heap, usageBytes, budgetBytes);
        }
    }
}
