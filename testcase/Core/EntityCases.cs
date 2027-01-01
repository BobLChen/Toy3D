using System.Diagnostics;
using System.Numerics;
using Toy3D.Core.Entities;
using static Verify;

internal static class EntityCases
{
    private readonly record struct Position(Vector3 Value);
    private readonly record struct Velocity(Vector3 Value);
    private readonly record struct Weight(int Value);
    private readonly record struct Paused;

    public static void Run()
    {
        using var store = new EntityStore();
        using var other = new EntityStore();
        var id = store.Create();
        var foreign = other.Create();
        Check(store.Alive(id) && !store.Alive(foreign) && !store.Alive(default));
        Throws<ArgumentException>(() => store.Destroy(foreign));
        Throws<ArgumentException>(() => store.Create(other.Query));
        Throws<ArgumentException>(() => store.Run(other.Query, new Delete()));
        Throws<ArgumentException>(() => store.Query.With<Velocity>().Without<Velocity>());
        Throws<ArgumentException>(() => store.Create(store.Query.Without<Position>()));
        Throws<ArgumentOutOfRangeException>(() => store.Run(store.Query, new Delete(), -1));
        Throws<InvalidOperationException>(() => store.Get<Position>(id));
        Check(!store.Has<Position>(id) && !store.Remove<Velocity>(id));
        store.Set(id, new Position(new(2, 3, 4)));
        store.Set(id, new Weight(5));
        Check(store.Get<Position>(id).Value.X == 2 && store.Has<Weight>(id));
        Check(store.Remove<Weight>(id) && !store.Has<Weight>(id) && store.Get<Position>(id).Value.Z == 4);
        store.Destroy(id);
        var replacement = store.Create(store.Query.With<Position>().With<Weight>());
        Check(replacement.Slot == id.Slot && replacement.Generation != id.Generation && !store.Alive(id));
        Check(store.Get<Weight>(replacement) == default && store.Get<Position>(replacement) == default);
        Throws<ArgumentException>(() => store.Set(id, new Weight(3)));
        Throws<ArgumentException>(() => store.Get<Position>(id));
        Throws<ArgumentException>(() => store.Destroy(id));
        Throws<InvalidOperationException>(() => store.Run(store.Query, new BadRead()));
        Throws<InvalidOperationException>(() => store.Run(store.Query, new Structural(store)));
        Throws<ArgumentOutOfRangeException>(() => store.Run(store.Query, new BadIndex()));
        Throws<InvalidOperationException>(() => Task.Run(() => store.Create()).GetAwaiter().GetResult());
        store.Destroy(replacement);
        store.TrimExcess();
        Check(store.Count == 0 && store.BufferBytes == 0 && store.Chunks == 0 && store.Archetypes == 0);

        const int size = 32768;
        var items = new EntityId[size];
        var prototype = store.Query.With<Position>().With<Weight>();
        for (int i = 0; i < size; i++)
        {
            var item = items[i] = store.Create(prototype);
            store.Set(item, new Position(new(i, 2, 3)));
            store.Set(item, new Weight(i));
        }
        // Arbitrary moves across full and partially filled chunks must repair the swapped row.
        var random = new Random(84);
        for (int i = 0; i < 100000; i++)
        {
            var entity = items[random.Next(size)];
            if (random.Next(2) == 1) store.Set(entity, new Velocity(Vector3.One));
            else store.Remove<Velocity>(entity);
        }
        var active = prototype.Without<Paused>();
        for (int i = 0; i < items.Length; i++)
        {
            if (i % 4 == 0) store.Set(items[i], new Paused());
            Check(store.Get<Weight>(items[i]).Value == i && store.Get<Position>(items[i]).Value.X == i);
        }
        Throws<InvalidOperationException>(() => store.Run(active, new Failed(), 8));
        Check(store.Count == size && items.All(store.Alive));
        Check(store.Run(active, new Visit(), 8) == 24576 && store.LastChunks > 10 && store.LastWorkers == 8);
        Check(store.Count == size);
        Check(store.Run(prototype, new Delete(), 8) == size);
        int survivors = 0;
        for (int i = 0; i < size; i++)
        {
            if (i % 3 == 0) { Check(!store.Alive(items[i])); continue; }
            survivors++;
            Check(store.Get<Weight>(items[i]).Value == i);
            Check(store.Get<Position>(items[i]).Value == new Vector3(i, i % 4 == 0 ? 2 : 3, 3));
        }
        Check(survivors == store.Count && store.Chunks > 0);
        long before = store.BufferBytes;
        store.TrimExcess();
        Check(store.BufferBytes < before);
        Check(store.Run(store.Query, new Clear()) == survivors && store.Count == 0);
        store.TrimExcess();
        Check(store.Chunks == 0 && store.BufferBytes == 0);
        store.Dispose();
        Throws<ObjectDisposedException>(() => store.Create());

        MeasureArchetypes();
        StructuralChanges();
        BulkDelete();
        BatchRollback();
        TrimSlots();

        const int population = 262144;
        using var serial = new EntityStore();
        using var parallel = new EntityStore();
        var a = Populate(serial);
        var b = Populate(parallel);
        int lanes = Math.Clamp(Environment.ProcessorCount, 2, 8);
        MeasureRun(serial, 1);
        MeasureRun(parallel, lanes);
        for (int i = 0; i < population; i++)
        {
            Check(serial.Get<Position>(a[i]) == parallel.Get<Position>(b[i]));
            Check(serial.Get<Velocity>(a[i]) == parallel.Get<Velocity>(b[i]));
        }

        static EntityId[] Populate(EntityStore entities)
        {
            var layout = entities.Query.With<Position>().With<Velocity>();
            var handles = new EntityId[population];
            for (int i = 0; i < handles.Length; i++)
            {
                var handle = handles[i] = entities.Create(layout);
                entities.Set(handle, new Position(new(i % 512, 2, i / 512)));
                entities.Set(handle, new Velocity(new(i % 3 - 1, 1, 0)));
            }
            return handles;
        }

        static void MeasureRun(EntityStore entities, int workers)
        {
            var query = entities.Query.With<Position>().With<Velocity>();
            const int loops = 96;
            for (int i = 0; i < 16; i++) entities.Run(query, new Step(1f / 60), workers);
            long bytes = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
            for (int i = 0; i < loops; i++) entities.Run(query, new Step(1f / 60), workers);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds / loops;
            Console.WriteLine($"[Entities] {entities.Count} rows · {entities.LastChunks} chunks · {workers} lanes · " +
                $"{ms:F3} ms/step · {entities.BufferBytes / 1048576.0:F2} MB buffers · {allocated} B on caller / {loops} steps");
            if (workers == 1) Check(allocated == 0);
        }
    }

    private static void StructuralChanges()
    {
        const int count = 65536;
        using var store = new EntityStore();
        var layout = store.Query.With<Position>().With<Velocity>().With<Weight>().With<Vector4>()
            .With<Matrix4x4>().With<Quaternion>().With<ulong>().With<double>();
        var ids = new EntityId[count];
        void Fill()
        {
            for (int i = 0; i < count; ++i)
            {
                var id = ids[i] = store.Create(layout);
                store.Set(id, new Weight(i));
                store.Set(id, new Velocity(new(i, -i, 0)));
                store.Set(id, Matrix4x4.CreateTranslation(i, i, 0));
            }
        }
        void Migrate()
        {
            for (int i = 0; i < count; ++i) store.Set(ids[i], new Paused());
            for (int i = count - 1; i >= 0; --i) store.Remove<Paused>(ids[i]);
        }
        void Erase() => store.Run(layout, new Clear(), 1);
        Fill();
        Migrate();
        Erase();
        void Batch() => store.Create(layout, count, new Populate(ids));
        Batch();
        store.Run(layout, new WholeChunks(), 1);
        Time("create and set", Fill);
        Erase();
        Time("batch create and set", Batch);
        Time("add and remove", Migrate);
        for (int i = 0; i < count; ++i)
            Check(store.Get<Weight>(ids[i]).Value == i && store.Get<Velocity>(ids[i]).Value == new Vector3(i, -i, 0) &&
                store.Get<Matrix4x4>(ids[i]).Translation == new Vector3(i, i, 0) && !store.Has<Paused>(ids[i]));
        Time("erase every third", () => store.Run(layout, new Delete(), 1));
        Time("erase remaining", Erase);
        Check(store.Count == 0);
        Fill();
        Time("erase all", Erase);
        Fill();
        Time("whole chunks", () => store.Run(layout, new WholeChunks(), 1));
        for (int i = 0; i < count; ++i)
        {
            var id = store.Create(layout);
            Check(!store.Alive(ids[i]) && store.Get<Weight>(id) == default &&
                store.Get<Velocity>(id) == default && store.Get<Matrix4x4>(id) == default);
        }

        void Time(string label, Action action)
        {
            long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
            action();
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"[Structural] {count} entities, {label}, {ms:F3} ms, {bytes} B");
            Check(bytes == 0);
        }
    }

    private readonly ref struct Populate(Span<EntityId> ids, bool fail = false) : IEntityInitializer
    {
        private readonly Span<EntityId> _ids = ids;

        public void Initialize(EntityBatch batch)
        {
            batch.Entities.CopyTo(_ids[batch.First..]);
            var weights = batch.Values<Weight>();
            var velocities = batch.Values<Velocity>();
            var transforms = batch.Values<Matrix4x4>();
            for (int row = 0; row < batch.Count; ++row)
            {
                int i = batch.First + row;
                weights[row] = new(i);
                velocities[row] = new(new(i, -i, 0));
                transforms[row] = Matrix4x4.CreateTranslation(i, i, 0);
            }
            if (fail && batch.First >= 500) throw new ApplicationException("Abort initialization.");
        }
    }

    private readonly record struct Reenter(EntityStore Store) : IEntityInitializer
    {
        public void Initialize(EntityBatch batch) => Store.Create();
    }

    private readonly struct Defaults : IEntityInitializer
    {
        public void Initialize(EntityBatch batch)
        {
            foreach (var value in batch.Values<Weight>()) Check(value == default);
            foreach (var value in batch.Values<Velocity>()) Check(value == default);
            foreach (var value in batch.Values<Matrix4x4>()) Check(value == default);
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Size = 4096)]
    private struct Large { }

    private static void BatchRollback()
    {
        using var store = new EntityStore();
        using var foreign = new EntityStore();
        var layout = store.Query.With<Weight>().With<Velocity>().With<Matrix4x4>();
        const int count = 2048;
        var leaked = new EntityId[count];
        store.Create(layout, 0, new Reenter(store));
        Throws<ArgumentException>(() => store.Create(foreign.Query, count, new Defaults()));
        Throws<ArgumentException>(() => store.Create(layout.Without<Paused>(), count, new Defaults()));
        Throws<ArgumentOutOfRangeException>(() => store.Create(layout, -1, new Defaults()));
        Throws<InvalidOperationException>(() => store.Create(layout, int.MaxValue, new Populate(leaked)));
        Throws<InvalidOperationException>(() => store.Create(layout.With<Large>(), 200000, new Populate(leaked)));
        Check(leaked.All(id => id == default) && store.Count == 0 && store.Chunks == 0);
        Throws<InvalidOperationException>(() => store.Create(layout, 1, new Reenter(store)));
        Throws<InvalidOperationException>(() => store.Create(store.Query.With<Weight>(), 1, new Defaults()));
        Throws<ApplicationException>(() => store.Create(layout, count, new Populate(leaked, true)));
        Check(store.Count == 0 && store.BufferBytes == 0 && store.Chunks == 0 && store.Archetypes == 0);
        Check(store.SlotBytes == 0 && leaked[500] != default && !leaked.Any(store.Alive));
        var keep = store.Create(layout);
        store.Set(keep, new Weight(-7));
        store.Create(layout, count, new Defaults());
        Check(!leaked.Any(store.Alive));
        store.Run(layout, new ClearExceptFirst(keep), 1);
        Check(store.Count == 1 && store.Get<Weight>(keep).Value == -7);
        store.TrimExcess();
        long before = store.ReservedBytes;
        int chunks = store.Chunks;
        Throws<ApplicationException>(() => store.Create(layout, count, new Populate(leaked, true)));
        Check(store.Count == 1 && store.ReservedBytes == before && store.Chunks == chunks &&
            store.Get<Weight>(keep).Value == -7 && !leaked.Any(store.Alive));
        store.Create(layout, count, new Defaults());
        Check(store.Count == count + 1 && store.Get<Weight>(keep).Value == -7 && !leaked.Any(store.Alive));
        store.Run(layout, new WholeChunks(), 1);
        var ids = new EntityId[count];
        store.Create(layout, count, new Populate(ids));
        for (int i = 0; i < count; ++i)
            Check(store.Get<Weight>(ids[i]).Value == i && store.Get<Matrix4x4>(ids[i]).Translation == new Vector3(i, i, 0));
    }

    private readonly record struct ClearExceptFirst(EntityId Keep) : IEntityJob
    {
        public void Execute(EntityChunk chunk)
        {
            for (int i = 0; i < chunk.Count; i++)
                if (chunk.Entities[i] != Keep) chunk.Destroy(i);
        }
    }

    private static void TrimSlots()
    {
        const int count = 262144;
        using var store = new EntityStore();
        var layout = store.Query.With<Weight>();
        var ids = new EntityId[count];
        for (int i = 0; i < count; i++) ids[i] = store.Create(layout);
        store.Set(ids[127], new Weight(17));
        long peak = store.SlotBytes;
        var original = ids[^1];
        for (int i = 0; i < 16; i++)
        {
            store.Destroy(ids[^1]);
            ids[^1] = store.Create(layout);
        }
        for (int i = 129; i < count - 1; i++) store.Destroy(ids[i]);
        store.TrimExcess();
        Check(store.SlotBytes == peak && store.Alive(ids[^1]));
        store.Destroy(ids[3]);
        store.Destroy(ids[^1]);
        store.Destroy(ids[9]);
        store.Destroy(ids[128]);
        store.TrimExcess();
        Console.WriteLine($"[Slot trim] {peak} B to {store.SlotBytes} B for {store.Count} live entities");
        Check(store.SlotBytes * count == peak * 128 && store.Get<Weight>(ids[127]).Value == 17);
        Check(store.Create(layout).Slot == 9 && store.Create(layout).Slot == 3);
        for (int i = 128; i < count; i++) Check(store.Create(layout).Slot == i);
        Check(!store.Alive(original) && !store.Alive(ids[3]) && !store.Alive(ids[9]));
        for (int i = 128; i < count; i++) Check(!store.Alive(ids[i]));
        for (int cycle = 0; cycle < 4; cycle++)
        {
            store.Run(layout, new WholeChunks(), 4);
            store.TrimExcess();
            Check(store.ReservedBytes == 0 && store.Count == 0 && !ids.Any(store.Alive));
            var old = ids[0];
            ids[0] = store.Create(layout);
            Check(ids[0].Slot == 0 && !store.Alive(old));
            for (int i = 1; i < count; i++) store.Create(layout);
            Check(!store.Alive(original) && !store.Alive(ids[^1]) && store.Count == count);
        }
    }

    private static void BulkDelete()
    {
        using var store = new EntityStore();
        using var reference = new EntityStore();
        const int count = 5011;
        var flags = new bool[count];
        var ids = new EntityId[count];
        var serial = new EntityId[count];
        var query = store.Query.With<Weight>();
        var plain = reference.Query.With<Weight>();
        for (int i = 0; i < count; ++i)
        {
            ids[i] = store.Create(query);
            serial[i] = reference.Create(plain);
            store.Set(ids[i], new Weight(i));
            reference.Set(serial[i], new Weight(i));
        }
        Throws<InvalidOperationException>(() => store.Run(query, new DeletePattern(null), 4));
        Check(store.Count == count && ids.All(store.Alive));
        Check(store.Run(query, new DeletePattern(flags), 4) == count);
        for (int i = count - 1; i >= 0; --i)
            if (flags[i]) reference.Destroy(serial[i]);
        Check(store.Count == reference.Count && store.Count > 0);
        for (int i = 0; i < count; ++i)
        {
            Check(store.Alive(ids[i]) == !flags[i]);
            if (!flags[i]) Check(store.Get<Weight>(ids[i]) == reference.Get<Weight>(serial[i]));
        }
        while (store.Count < count)
        {
            var a = store.Create(query);
            var b = reference.Create(plain);
            Check(a.Slot == b.Slot && a.Generation == b.Generation && store.Get<Weight>(a) == default);
        }
        // Migrated rows must be initialized before a plain creation can expose them.
        for (int i = 0; i < count; i++)
        {
            var handle = store.Create(query);
            store.Set(handle, new Weight(-1));
            store.Set(handle, new Paused());
            var next = store.Create(query);
            Check(store.Get<Weight>(next) == default && store.Get<Weight>(handle).Value == -1);
        }
        store.Run(query, new WholeChunks(), 4);
        Check(store.Count == 0);
    }

    private readonly record struct DeletePattern(bool[]? Flags) : IEntityJob
    {
        public void Execute(EntityChunk chunk)
        {
            if (Flags == null)
            {
                chunk.DestroyAll();
                throw new InvalidOperationException("Discard whole-chunk deletes.");
            }
            bool all = chunk.Entities[0].Slot % 2048 == 0;
            if (all) { chunk.Destroy(0); chunk.DestroyAll(); chunk.Destroy(0); }
            for (int i = 0; i < chunk.Count; ++i)
            {
                int at = chunk.Entities[i].Slot;
                if (!all && at % 3 != 0) continue;
                Flags[at] = true;
                if (!all) { chunk.Destroy(i); chunk.Destroy(i); }
            }
        }
    }

    private readonly struct WholeChunks : IEntityJob
    {
        public void Execute(EntityChunk chunk) => chunk.DestroyAll();
    }

    private readonly struct NoOp : IEntityJob
    {
        public void Execute(EntityChunk chunk) { }
    }

    private static void MeasureArchetypes()
    {
        using var store = new EntityStore();
        EntityQuery Layout(int mask)
        {
            var q = store.Query;
            if ((mask & 1) != 0) q = q.With<byte>();
            if ((mask & 2) != 0) q = q.With<sbyte>();
            if ((mask & 4) != 0) q = q.With<short>();
            if ((mask & 8) != 0) q = q.With<ushort>();
            if ((mask & 16) != 0) q = q.With<int>();
            if ((mask & 32) != 0) q = q.With<uint>();
            if ((mask & 64) != 0) q = q.With<long>();
            if ((mask & 128) != 0) q = q.With<ulong>();
            if ((mask & 256) != 0) q = q.With<float>();
            if ((mask & 512) != 0) q = q.With<double>();
            if ((mask & 1024) != 0) q = q.With<Vector2>();
            if ((mask & 2048) != 0) q = q.With<Vector3>();
            return q;
        }

        const int count = 4096;
        var sparse = Layout(1023).Without<Vector3>();
        Check(store.Run(sparse, new NoOp(), 1) == 0);
        var ids = new EntityId[count];
        for (int i = 0; i < count; ++i) ids[i] = store.Create(Layout(i));
        var overflow = store.Query.With<Paused>();
        Throws<InvalidOperationException>(() => store.Create(overflow));
        Check(store.Archetypes == count && store.Count == count);
        Throws<InvalidOperationException>(() => store.Set(ids[1023], new Paused()));
        Check(!store.Has<Paused>(ids[1023]) && store.Alive(ids[1023]));
        Check(store.Run(sparse, new NoOp(), 1) == 2 && store.LastChunks == 2);
        const int loops = 8192;
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        int visited = 0;
        for (int i = 0; i < loops; i++) visited += store.Run(sparse, new NoOp(), 1);
        var elapsed = Stopwatch.GetElapsedTime(start);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Check(visited == loops * 2 && allocated == 0);
        Console.WriteLine($"[Archetypes] {loops} queries across {count} layouts in {elapsed.TotalMilliseconds:F2} ms, {allocated} B");
        for (int i = 0; i < 96; i++)
        {
            int mask = (i * 231) & 2047;
            var query = Layout(mask).Without<Vector3>();
            Check(store.Run(query, new NoOp(), 1) == (2048 >> BitOperations.PopCount((uint)mask)));
        }
        Check(store.Run(sparse, new NoOp(), 1) == 2);
        for (int i = 0; i < count; i++) if (i != 1023) store.Destroy(ids[i]);
        Check(store.Run(sparse, new NoOp(), 1) == 1);
        var recreated = store.Create(Layout(2047));
        Check(!store.Alive(ids[2047]) && store.Run(sparse, new NoOp(), 1) == 2);
        store.Destroy(recreated);
        store.TrimExcess();
        Console.WriteLine($"[Archetypes] {store.Archetypes} layouts retained for {store.Count} live row");
        Check(store.Archetypes == 1 && store.Chunks == 1 && store.Alive(ids[1023]));
        Check(store.Run(sparse, new NoOp(), 1) == 1);
        var next = store.Create(overflow);
        Check(store.Has<Paused>(next) && store.Run(sparse, new NoOp(), 1) == 1);
        var newcomer = store.Create(Layout(2047));
        Check(store.Run(sparse, new NoOp(), 1) == 2);
        store.Set(newcomer, Vector3.UnitX);
        Check(store.Run(sparse, new NoOp(), 1) == 1);
        store.Remove<Vector3>(newcomer);
        Check(store.Run(sparse, new NoOp(), 1) == 2);
        Check(store.Run(sparse, new Clear(), 2) == 2);
        store.TrimExcess();
        Check(store.Archetypes == 1 && store.Count == 1 && store.Run(sparse, new NoOp(), 1) == 0);
        Check(store.Run(overflow, new Clear()) == 1);
        store.TrimExcess();
        Check(store.Archetypes == 0 && store.BufferBytes == 0 && store.Run(overflow, new NoOp()) == 0);
        store.Create(overflow);
        Check(store.Run(overflow, new NoOp(), 1) == 1);
    }

    private readonly record struct Step(float Delta) : IEntityJob
    {
        public void Execute(EntityChunk chunk)
        {
            var p = chunk.Values<Position>();
            var v = chunk.Values<Velocity>();
            for (int i = 0; i < p.Length; i++)
            {
                var velocity = v[i].Value - p[i].Value * (0.35f * Delta);
                v[i] = new(velocity);
                p[i] = new(p[i].Value + velocity * Delta);
            }
        }
    }

    private readonly struct Visit : IEntityJob
    {
        public void Execute(EntityChunk chunk)
        {
            var positions = chunk.Values<Position>();
            for (int i = 0; i < chunk.Count; i++) positions[i] = new(positions[i].Value + Vector3.UnitY);
        }
    }

    private readonly struct Delete : IEntityJob
    {
        public void Execute(EntityChunk chunk)
        {
            var values = chunk.Values<Weight>();
            for (int i = 0; i < chunk.Count; i++)
                if (values[i].Value % 3 == 0) { chunk.Destroy(i); chunk.Destroy(i); }
        }
    }

    private readonly struct Clear : IEntityJob
    {
        public void Execute(EntityChunk chunk)
        {
            for (int i = 0; i < chunk.Count; i++) chunk.Destroy(i);
        }
    }

    private readonly struct Failed : IEntityJob
    {
        public void Execute(EntityChunk chunk)
        {
            chunk.Destroy(0);
            if (chunk.Entities.Length > 1) throw new InvalidOperationException("Expected test failure");
        }
    }

    private readonly record struct Structural(EntityStore Store) : IEntityJob
    {
        public void Execute(EntityChunk chunk) => Store.Destroy(chunk.Entities[0]);
    }

    private readonly struct BadRead : IEntityJob
    {
        public void Execute(EntityChunk chunk) => _ = chunk.Values<Position>();
    }

    private readonly struct BadIndex : IEntityJob
    {
        public void Execute(EntityChunk chunk) => chunk.Destroy(chunk.Count);
    }
}
