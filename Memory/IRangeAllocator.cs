namespace BufferRanges;

/// <summary>One address space. An offset is valid until it is returned to the same allocator.</summary>
public interface IRangeAllocator : IDisposable
{
    bool TryAllocate(ulong size, ulong alignment, out ulong offset);
    void Free(ulong offset);
}

/// <summary>Creates independent allocation state for each new block.</summary>
public sealed class AllocationStrategy
{
    private readonly Func<ulong, IRangeAllocator> _create;

    public AllocationStrategy(string name, Func<ulong, IRangeAllocator> create)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(create);
        Name = name;
        _create = create;
    }

    public string Name { get; }

    public IRangeAllocator Create(ulong capacity)
    {
        ArgumentOutOfRangeException.ThrowIfZero(capacity);
        return _create(capacity);
    }
}
