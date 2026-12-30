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
        Check(store.Count == 0 && store.BufferBytes == 0 && store.Chunks == 0);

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
