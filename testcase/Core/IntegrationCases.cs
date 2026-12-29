using Toy3D.Core;
using Toy3D.Core.Objects;
using Toy3D.Core.Reflection;
using Toy3D.Core.Serialization;
using static Verify;

internal static class IntegrationCases
{
    [EngineType("counter")]
    private sealed class Counter : EngineObject
    {
        [EngineProperty(Minimum = 0)] public int Value { get; set; }
        [EngineProperty] public Counter? Next { get; set; }
        public static int Active;
        protected override void OnCreated()
        {
            Active++;
            if (Value == 13) throw new InvalidOperationException("Activation failed.");
        }
        protected override void OnDestroyed() => Active--;
    }

    private sealed class Simulation : IEngineModule
    {
        private readonly TypeRegistry _types = new();
        public ObjectStore Objects { get; private set; } = new();
        public ObjectSerializer Codec { get; private set; } = null!;

        public void Start(EngineHost engine)
        {
            _types.Register<Counter>();
            Codec = new ObjectSerializer(_types);
        }

        public void FixedUpdate(in FrameTime time)
        {
            foreach (var counter in Objects.Objects.Cast<Counter>()) counter.Value++;
        }

        public void Restore(byte[] data)
        {
            var previous = Objects;
            Objects = Codec.Deserialize(data);
            previous.Dispose();
        }

        public void Stop() => Objects.Dispose();
    }

    public static void Run()
    {
        using var host = new EngineHost(0.5);
        var simulation = new Simulation();
        host.Add(simulation);
        host.Start();
        var nodes = Enumerable.Range(0, 2048).Select(i => simulation.Objects.Create<Counter>("object-" + i)).ToArray();
        for (int i = 0; i < nodes.Length; i++) nodes[i].Next = nodes[(i + 1) % nodes.Length];
        var old = new ObjectHandle<Counter>(nodes[0]);
        host.Tick(1);
        Check(nodes.All(x => x.Value == 2));
        nodes[512].Value = 13;
        var bad = simulation.Codec.Serialize(simulation.Objects);
        Throws<InvalidDataException>(() => simulation.Restore(bad));
        Check(old.Resolve() == nodes[0] && Counter.Active == nodes.Length);
        nodes[512].Value = 2;
        var saved = simulation.Codec.Serialize(simulation.Objects);
        for (int i = 0; i < 5; i++) simulation.Restore(saved);
        Check(!old.IsAlive && Counter.Active == nodes.Length);
        Check(simulation.Codec.Serialize(simulation.Objects).SequenceEqual(saved));
        var first = simulation.Objects.Find<Counter>(old.Id)!;
        var current = first;
        foreach (var node in nodes)
        {
            if (current.Id != node.Id || current == node) throw new Exception("Incorrect graph identity.");
            current = current.Next!;
        }
        Check(current == first);
        host.Paused = true;
        host.Step();
        Check(first.Value == 3);
        host.Dispose();
        Check(Counter.Active == 0 && !first.IsAlive);
    }
}
