using System.Numerics;
using System.Runtime.CompilerServices;

namespace Toy3D.Core.Entities;

/// <summary>Stable only while the entity lives in its original store. Row indices may change on every edit.</summary>
public readonly record struct EntityId(long Store, int Slot, uint Generation);

public readonly struct EntityQuery
{
    internal readonly EntityStore Store;
    internal readonly ulong Required, Excluded;

    internal EntityQuery(EntityStore store, ulong required = 0, ulong excluded = 0) =>
        (Store, Required, Excluded) = (store, required, excluded);

    public EntityQuery With<T>() where T : unmanaged => Include<T>(true);
    public EntityQuery Without<T>() where T : unmanaged => Include<T>(false);

    private EntityQuery Include<T>(bool required) where T : unmanaged
    {
        if (Store == null) throw new InvalidOperationException("Begin with the store's Query.");
        ulong bit = 1UL << Store.Register<T>();
        if (((required ? Excluded : Required) & bit) != 0)
            throw new ArgumentException("A component cannot be both required and excluded.");
        return new(Store, required ? Required | bit : Required, required ? Excluded : Excluded | bit);
    }
}

/// <summary>Dense, typed component columns grouped by archetype. All structural edits belong to the owning thread.</summary>
public sealed partial class EntityStore : IDisposable
{
    private const int MaxEntities = 1_048_576;
    private const long MaxBuffers = 512L * 1024 * 1024;
    private static long _sequence;
    private readonly long _identity = Interlocked.Increment(ref _sequence);
    private readonly int _owner = Environment.CurrentManagedThreadId;
    private readonly Dictionary<Type, int> _ids = [];
    private readonly List<Column> _columns = [];
    private readonly Dictionary<ulong, Layout> _layouts = [];
    private Slot[] _slots = [];
    private int _next, _retired, _retiredEnd, _free = -1;
    private uint _futureGeneration;
    private bool _disposed, _running;
    public int Count { get; private set; }
    public int Archetypes => _layouts.Count;
    public int Chunks { get; private set; }
    public long BufferBytes { get; private set; }
    public long SlotBytes => _slots.LongLength * Unsafe.SizeOf<Slot>();
    /// <summary>Reserved column, entity ID, deletion flag and slot payloads, excluding managed object headers.</summary>
    public long ReservedBytes => BufferBytes + SlotBytes;
    public EntityQuery Query => new(this);

    private struct Slot
    {
        public Block? Block;
        public int Row;
        public uint Generation;
    }

    private readonly record struct Column(int Size, Func<int, Array> Allocate);

    internal sealed class Layout
    {
        internal readonly ulong Mask;
        internal readonly int Capacity;
        internal readonly int Bytes;
        internal readonly List<Block> Blocks = [];
        internal int Count;

        internal Layout(ulong mask, EntityStore store)
        {
            Mask = mask;
            int stride = Unsafe.SizeOf<EntityId>() + sizeof(bool);
            for (ulong bits = mask; bits != 0; bits &= bits - 1) stride = checked(stride + store._columns[BitOperations.TrailingZeroCount(bits)].Size);
            Capacity = Math.Clamp(32768 / stride, 1, 1024);
            Bytes = checked(stride * Capacity);
        }
    }

    internal sealed class Block
    {
        internal readonly Layout Layout;
        internal readonly EntityId[] Entities;
        internal readonly bool[] Deleted;
        internal int DeleteCount;
        internal int MovedEnd;
        internal readonly Array?[] Data = new Array[64];
        internal int Count;

        internal Block(Layout layout, EntityStore store)
        {
            Layout = layout;
            Entities = new EntityId[layout.Capacity];
            Deleted = new bool[layout.Capacity];
            for (ulong bits = layout.Mask; bits != 0; bits &= bits - 1)
            {
                int column = BitOperations.TrailingZeroCount(bits);
                Data[column] = store._columns[column].Allocate(layout.Capacity);
            }
        }
    }

    private void Own()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Environment.CurrentManagedThreadId != _owner || _running)
            throw new InvalidOperationException("Use the store on its owner thread between jobs.");
    }

    internal int Register<T>() where T : unmanaged
    {
        Own();
        if (_ids.TryGetValue(typeof(T), out int id)) return id;
        if (_columns.Count == 64 || Unsafe.SizeOf<T>() > 32768 || RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            throw new InvalidOperationException("Use at most 64 unmanaged component types of up to 32 KB each.");
        id = _columns.Count;
        _columns.Add(new(Unsafe.SizeOf<T>(), static n => new T[n]));
        _ids.Add(typeof(T), id);
        return id;
    }

    internal int ColumnOf<T>() where T : unmanaged => _ids.TryGetValue(typeof(T), out int value)
        ? value : throw new InvalidOperationException("Component not registered.");

    public EntityId Create() => Create(Query);

    private void ValidateCreation(EntityQuery archetype)
    {
        Own();
        if (archetype.Store != this || archetype.Excluded != 0)
            throw new ArgumentException("Create with the required components of this store.");
    }

    public EntityId Create(EntityQuery archetype)
    {
        ValidateCreation(archetype);
        int index = _free < 0 ? _next : _free;
        if (index == _slots.Length)
        {
            if (index >= MaxEntities) throw new InvalidOperationException("Entity limit reached.");
            GrowSlots(Math.Max(128, index * 2));
        }
        ref var slot = ref _slots[index];
        var entity = new EntityId(_identity, index, slot.Generation);
        var block = Append(archetype.Required, entity);
        InitializeRange(block, block.Count - 1);
        if (_free < 0) _next++;
        else _free = slot.Row;
        slot.Block = block;
        slot.Row = block.Count - 1;
        Count++;
        return entity;
    }

    // Migrations can leave nonzero data outside the live range. A new entity
    // observes default values even when reusing a migrated row.
    private static void InitializeRange(Block block, int row)
    {
        if (block.MovedEnd <= row) return;
        ClearColumns(block, row, block.MovedEnd - row);
        block.MovedEnd = 0;
    }

    private Layout GetLayout(ulong mask)
    {
        if (_layouts.TryGetValue(mask, out var layout)) return layout;
        if (_layouts.Count == 4096) throw new InvalidOperationException("Archetype limit reached. Trim unused archetypes first.");
        return new(mask, this);
    }

    private Block NextBlock(Layout layout)
    {
        int index = layout.Count / layout.Capacity;
        if (index < layout.Blocks.Count) return layout.Blocks[index];
        if (BufferBytes + layout.Bytes > MaxBuffers)
            throw new InvalidOperationException("Component buffer limit reached. Trim unused chunks or remove entities.");
        var block = new Block(layout, this);
        layout.Blocks.Add(block);
        if (index == 0) _layouts.Add(layout.Mask, layout);
        BufferBytes += layout.Bytes;
        Chunks++;
        return block;
    }

    private Block Append(ulong mask, EntityId entity)
    {
        var layout = GetLayout(mask);
        var block = NextBlock(layout);
        block.Entities[block.Count++] = entity;
        layout.Count++;
        return block;
    }

    public bool Alive(EntityId entity)
    {
        Own();
        return entity.Store == _identity && (uint)entity.Slot < (uint)_next &&
            _slots[entity.Slot].Generation == entity.Generation && _slots[entity.Slot].Block != null;
    }

    private ref Slot Locate(EntityId entity)
    {
        if (!Alive(entity)) throw new ArgumentException("Entity belongs to another store or has been destroyed.");
        return ref _slots[entity.Slot];
    }

    public bool Has<T>(EntityId entity) where T : unmanaged
    {
        ref var slot = ref Locate(entity);
        return _ids.TryGetValue(typeof(T), out int id) && slot.Block!.Data[id] != null;
    }

    public T Get<T>(EntityId entity) where T : unmanaged
    {
        ref var slot = ref Locate(entity);
        if (slot.Block!.Data[ColumnOf<T>()] is not T[] column) throw new InvalidOperationException("Missing component.");
        return column[slot.Row];
    }

    /// <summary>Adding or removing a component changes archetype without invalidating the entity handle.</summary>
    public void Set<T>(EntityId entity, in T value) where T : unmanaged
    {
        ref var slot = ref Locate(entity);
        int column = Register<T>();
        if (slot.Block!.Data[column] == null) Move(entity, ref slot, slot.Block.Layout.Mask | (1UL << column));
        ((T[])slot.Block!.Data[column]!)[slot.Row] = value;
    }

    public bool Remove<T>(EntityId entity) where T : unmanaged
    {
        ref var slot = ref Locate(entity);
        if (!_ids.TryGetValue(typeof(T), out int id) || slot.Block!.Data[id] == null) return false;
        Move(entity, ref slot, slot.Block.Layout.Mask & ~(1UL << id));
        return true;
    }

    private void Move(EntityId id, ref Slot slot, ulong mask)
    {
        var source = slot.Block!;
        var destination = Append(mask, id);
        int row = destination.Count - 1;
        Copy(source, slot.Row, destination, row, source.Layout.Mask & mask);
        // Every destination column is either copied or written by Set<T>. The
        // unmanaged source suffix can be overwritten directly by a later move.
        if (destination.Count == destination.MovedEnd) destination.MovedEnd = 0;
        var tail = Erase(source, slot.Row);
        tail.MovedEnd = Math.Max(tail.MovedEnd, tail.Count + 1);
        slot.Block = destination;
        slot.Row = row;
    }

    private static void Copy(Block source, int row, Block target, int at, ulong mask)
    {
        for (; mask != 0; mask &= mask - 1)
        {
            int column = BitOperations.TrailingZeroCount(mask);
            Array.Copy(source.Data[column]!, row, target.Data[column]!, at, 1);
        }
    }

    public void Destroy(EntityId entity)
    {
        ref var slot = ref Locate(entity);
        var tail = Erase(slot.Block!, slot.Row);
        ClearColumns(tail, tail.Count, 1);
        Recycle(entity.Slot);
    }

    private void Recycle(int index)
    {
        ref var slot = ref _slots[index];
        slot.Block = null;
        Count--;
        if (slot.Generation == uint.MaxValue)
        {
            _retired++;
            _retiredEnd = Math.Max(_retiredEnd, index + 1);
            return;
        }
        slot.Generation++;
        slot.Row = _free;
        _free = index;
    }

    private Block Erase(Block block, int row)
    {
        var layout = block.Layout;
        var tail = layout.Blocks[--layout.Count / layout.Capacity];
        int last = --tail.Count;
        if (block != tail || row != last)
        {
            var other = block.Entities[row] = tail.Entities[last];
            _slots[other.Slot].Block = block;
            _slots[other.Slot].Row = row;
            Copy(tail, last, block, row, layout.Mask);
        }
        return tail;
    }

    private static void ClearColumns(Block block, int start, int length)
    {
        for (ulong bits = block.Layout.Mask; bits != 0; bits &= bits - 1)
            Array.Clear(block.Data[BitOperations.TrailingZeroCount(bits)]!, start, length);
    }

    private static int SlotCapacity(int count) =>
        count == 0 ? 0 : (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(128, count));

    private void GrowSlots(int capacity)
    {
        int start = _slots.Length;
        Array.Resize(ref _slots, capacity);
        if (_futureGeneration != 0)
            _slots.AsSpan(start).Fill(new Slot { Generation = _futureGeneration });
    }

    private void ShrinkSlots(Slot[] smaller)
    {
        int keep = smaller.Length;
        Array.Copy(_slots, smaller, keep);
        if (_next > keep)
        {
            // Keep the reuse order of retained slots. Discarded slots already advanced
            // their generations on release, so regrowth must start at least that high.
            ref int link = ref _free;
            for (int i = _free; i >= 0; i = _slots[i].Row)
            {
                if (i >= keep)
                {
                    _futureGeneration = Math.Max(_futureGeneration, _slots[i].Generation);
                    continue;
                }
                link = i;
                link = ref smaller[i].Row;
            }
            link = -1;
            _next = keep;
        }
        _slots = smaller;
    }

    /// <summary>Release empty chunks, archetypes and unused slot capacity without moving live handles.</summary>
    public void TrimExcess()
    {
        Own();
        _filters.Clear();
        _nextFilter = 0;
        _work.TrimExcess();
        foreach (var layout in _layouts.Values)
        {
            while (layout.Blocks.Count > 0 && layout.Blocks[^1].Count == 0)
            {
                layout.Blocks.RemoveAt(layout.Blocks.Count - 1);
                Chunks--;
                BufferBytes -= layout.Bytes;
            }
            if (layout.Count == 0) _layouts.Remove(layout.Mask);
            else layout.Blocks.TrimExcess();
        }
        _layouts.TrimExcess();
        int end = _next;
        while (end > _retiredEnd && _slots[end - 1].Block == null) end--;
        int keep = SlotCapacity(end);
        if (keep < _slots.Length) ShrinkSlots(keep == 0 ? [] : new Slot[keep]);
    }

    internal void CheckCanDispose()
    {
        if (!_disposed) Own();
    }

    public void Dispose()
    {
        if (_disposed) return;
        Own();
        _disposed = true;
        _slots = [];
        _layouts.Clear();
        _filters.Clear();
        _jobs.Clear();
        _work.Clear();
        Count = Chunks = 0;
        BufferBytes = 0;
    }
}
