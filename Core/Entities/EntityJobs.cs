using System.Runtime.ExceptionServices;

namespace Toy3D.Core.Entities;

public interface IEntityJob
{
    void Execute(EntityChunk chunk);
}

/// <summary>Valid for a single invocation. Columns have the same row order as Entities.</summary>
public readonly ref struct EntityChunk
{
    private readonly EntityStore.Block _block;
    private readonly EntityQuery _query;

    internal EntityChunk(EntityStore.Block block, EntityQuery query) => (_block, _query) = (block, query);

    public int Count => _block.Count;
    public ReadOnlySpan<EntityId> Entities => _block.Entities.AsSpan(0, Count);

    public Span<T> Values<T>() where T : unmanaged
    {
        int column = _query.Store.ColumnOf<T>();
        if ((_query.Required & (1UL << column)) == 0) throw new InvalidOperationException("Declare each column with With<T>().");
        return ((T[])_block.Data[column]!).AsSpan(0, Count);
    }

    /// <summary>Defer removal until all chunks finish. Repeated requests for one row are idempotent.</summary>
    public void Destroy(int row)
    {
        if ((uint)row >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(row));
        _block.Deleted[row] = _block.HasDeletes = true;
    }
}

public sealed partial class EntityStore
{
    private readonly List<Block> _work = [];
    private readonly Dictionary<Type, object> _jobs = [];
    private readonly List<LayoutFilter> _filters = [];
    private int _nextFilter;

    private sealed class LayoutFilter
    {
        public ulong Required, Excluded;
        public int Scanned;
        public readonly List<Layout> Matches = [];
    }

    // Layouts are append-only between trims. Cache the matches, never the row counts or blocks.
    private List<Layout> Match(EntityQuery query)
    {
        LayoutFilter? filter = null;
        foreach (var cached in _filters)
        {
            if (cached.Required != query.Required || cached.Excluded != query.Excluded) continue;
            if (cached.Scanned == _layouts.Count) return cached.Matches;
            filter = cached;
            break;
        }

        if (filter == null)
        {
            const int capacity = 16;
            if (_filters.Count < capacity) _filters.Add(filter = new());
            else
            {
                filter = _filters[_nextFilter];
                _nextFilter = (_nextFilter + 1) % capacity;
            }
            filter.Required = query.Required;
            filter.Excluded = query.Excluded;
        }
        filter.Matches.Clear();
        foreach (var layout in _layouts.Values)
            if ((layout.Mask & query.Required) == query.Required && (layout.Mask & query.Excluded) == 0)
                filter.Matches.Add(layout);
        filter.Scanned = _layouts.Count;
        return filter.Matches;
    }

    public int LastWorkers { get; private set; }
    public int LastChunks { get; private set; }

    /// <summary>Execute disjoint chunks and join before returning. Zero selects automatic concurrency, one runs inline.</summary>
    public int Run<T>(EntityQuery query, T job, int workers = 0) where T : struct, IEntityJob
    {
        Own();
        if (query.Store != this) throw new ArgumentException("Use a query from this store.");
        if (workers is < 0 or > 64) throw new ArgumentOutOfRangeException(nameof(workers));
        int rows = 0;
        foreach (var layout in Match(query))
        {
            if (layout.Count == 0) continue;
            rows += layout.Count;
            foreach (var block in layout.Blocks)
            {
                if (block.Count == 0) break;
                _work.Add(block);
            }
        }
        LastChunks = _work.Count;
        LastWorkers = Math.Min(LastChunks, workers > 0 ? workers :
            Math.Min(Math.Min(Environment.ProcessorCount, 16), 1 + rows / 4096));
        _running = true;
        bool completed = false;
        try
        {
            if (LastWorkers <= 1)
            {
                foreach (var block in _work)
                {
                    var instance = job;
                    instance.Execute(new(block, query));
                }
            }
            else
            {
                if (!_jobs.TryGetValue(typeof(T), out var task))
                    _jobs.Add(typeof(T), task = new Dispatch<T>());
                ((Dispatch<T>)task).Run(query, job, LastWorkers);
            }
            completed = true;
            return rows;
        }
        finally
        {
            // Last-row swaps can only move already visited survivors when traversing backwards.
            for (int i = _work.Count - 1; i >= 0; i--)
            {
                var block = _work[i];
                if (!block.HasDeletes) continue;
                for (int row = block.Count - 1; row >= 0; row--)
                {
                    if (!block.Deleted[row]) continue;
                    block.Deleted[row] = false;
                    if (!completed) continue;
                    int index = block.Entities[row].Slot;
                    Destroy(ref _slots[index], index);
                }
                block.HasDeletes = false;
            }
            _work.Clear();
            _running = false;
        }
    }

    // One reusable dispatcher per job type. The caller processes chunks too and joins every
    // worker before a command can move rows or a later job can reuse its columns.
    private sealed class Dispatch<T> : IThreadPoolWorkItem where T : struct, IEntityJob
    {
        private EntityQuery _query;
        private T _job;
        private int _cursor, _pending;
        private ExceptionDispatchInfo? _failure;
        private readonly object _gate = new();

        internal void Run(EntityQuery query, T job, int workers)
        {
            _query = query;
            _job = job;
            _cursor = -1;
            try
            {
                lock (_gate)
                {
                    for (int i = 1; i < workers; i++)
                        if (ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false)) _pending++;
                }
                Process();
            }
            finally
            {
                lock (_gate)
                    while (_pending != 0) Monitor.Wait(_gate);
                _job = default;
                _query = default;
            }
            var failure = _failure;
            _failure = null;
            failure?.Throw();
        }

        public void Execute()
        {
            try { Process(); }
            finally
            {
                lock (_gate)
                    if (--_pending == 0) Monitor.Pulse(_gate);
            }
        }

        private void Process()
        {
            try
            {
                var blocks = _query.Store._work;
                while (Volatile.Read(ref _failure) == null)
                {
                    int i = Interlocked.Increment(ref _cursor);
                    if (i >= blocks.Count) break;
                    var instance = _job;
                    instance.Execute(new(blocks[i], _query));
                }
            }
            catch (Exception e) { Interlocked.CompareExchange(ref _failure, ExceptionDispatchInfo.Capture(e), null); }
        }
    }
}
