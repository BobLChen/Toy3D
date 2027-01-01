namespace Toy3D.Core.Entities;

public interface IEntityInitializer
{
    void Initialize(EntityBatch batch);
}

/// <summary>Only the new rows in one chunk, valid for the current initialization call.</summary>
public readonly ref struct EntityBatch
{
    private readonly EntityStore _store;
    private readonly EntityStore.Block _block;
    private readonly int _row;

    /// <summary>Zero-based offset within this creation request, independent of chunk boundaries.</summary>
    public int First { get; }
    public int Count => _block.Count - _row;
    public ReadOnlySpan<EntityId> Entities => _block.Entities.AsSpan(_row, Count);

    internal EntityBatch(EntityStore store, EntityStore.Block block, int row, int first) =>
        (_store, _block, _row, First) = (store, block, row, first);

    public Span<T> Values<T>() where T : unmanaged
    {
        if (_block.Data[_store.ColumnOf<T>()] is not T[] column)
            throw new InvalidOperationException("Declare each column with With<T>().");
        return column.AsSpan(_row, Count);
    }
}

public sealed partial class EntityStore
{
    /// <summary>
    /// Create rows in order on the owning thread. If an initializer throws, discard the new
    /// rows and invalidate every issued handle. External side effects remain the caller's responsibility.
    /// </summary>
    public void Create<T>(EntityQuery archetype, int count, T initializer) where T : struct, IEntityInitializer, allows ref struct
    {
        ValidateCreation(archetype);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (count == 0) return;
        if (count > MaxEntities - Count - _retired) throw new InvalidOperationException("Entity limit reached.");

        var layout = GetLayout(archetype.Required);
        int original = layout.Count, chunks = layout.Blocks.Count;
        int required = (original + count + layout.Capacity - 1) / layout.Capacity;
        if (required > chunks && BufferBytes + (long)(required - chunks) * layout.Bytes > MaxBuffers)
            throw new InvalidOperationException("Component buffer limit reached. Trim unused chunks or remove entities.");
        var originalSlots = _slots;
        int slots = Count + _retired + count;
        if (slots > _slots.Length) GrowSlots(SlotCapacity(slots));

        _running = true;
        try
        {
            for (int first = 0; first < count;)
            {
                var block = NextBlock(layout);
                int start = block.Count;
                int rows = Math.Min(count - first, layout.Capacity - start);
                InitializeRange(block, start);
                for (int row = start; row < start + rows; row++)
                {
                    int index = _free < 0 ? _next : _free;
                    ref var slot = ref _slots[index];
                    if (_free < 0) _next++;
                    else _free = slot.Row;
                    slot.Row = row;
                    slot.Block = block;
                    block.Entities[row] = new(_identity, index, slot.Generation);
                }
                block.Count += rows;
                layout.Count += rows;
                Count += rows;
                initializer.Initialize(new(this, block, start, first));
                first += rows;
            }
        }
        catch
        {
            // Restore the original free-list order, advancing generations even
            // for handles the initializer exposed before it failed.
            while (layout.Count > original)
            {
                int index = --layout.Count / layout.Capacity;
                var block = layout.Blocks[index];
                int row = --block.Count;
                Recycle(block.Entities[row].Slot);
                if (index < chunks) ClearColumns(block, row, 1);
            }
            int added = layout.Blocks.Count - chunks;
            layout.Blocks.RemoveRange(chunks, added);
            Chunks -= added;
            BufferBytes -= (long)added * layout.Bytes;
            if (chunks == 0) _layouts.Remove(layout.Mask);
            if (_slots != originalSlots && _retiredEnd <= originalSlots.Length) ShrinkSlots(originalSlots);
            throw;
        }
        finally { _running = false; }
    }
}
