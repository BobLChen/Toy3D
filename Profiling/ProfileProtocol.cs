namespace RuntimeProfiling;

// Stable event IDs and payloads allow offline readers to decode existing captures.
public static class ProfileProtocol
{
    public const string ProviderGuid = "d154c54d-372b-4553-974c-0b60977cc042";
    public const int StageStart = 1;
    public const int StageStop = 2;
    public const int Frame = 3;
    public const int Pump = 4;
    public const int HeapAfterGc = 5;
    public const int DeviceMemory = 6;
    public const int HeapBudget = 7;
    public const int CaptureFinished = 8;
    public const int Presented = 9;
    public const int AllocationSample = 10;
    public const int RuntimeGc = 11;
    public const int Session = 12;

    public static bool IsValidLabel(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 256)
        {
            return false;
        }
        foreach (char c in name)
        {
            if (char.IsControl(c))
            {
                return false;
            }
        }
        return true;
    }
}
