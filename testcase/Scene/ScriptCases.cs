using System.Diagnostics;
using System.Runtime.CompilerServices;
using Toy3D.Core;
using Toy3D.Core.Entities;
using Toy3D.Core.Reflection;
using Toy3D.Scenes;
using static Tests;

internal static class ScriptCases
{
    internal static void Run()
    {
        SchemaIsolation();
        HostOwnership();
        BusyWorld();
        Disposal();
        Mutations();
        StopFailure();
        InstanceIdentity();
        BranchChanges();
        foreach (int depth in new[] { 2, 16, 128 }) MeasureActivation(depth);
        BatchDeactivate();
        Dispatch();
        var schema = new SceneSchema();
        schema.Types.Register<Counter>();
        using var world = new SceneWorld(schema);
        var parent = world.Create("Actors");
        var agents = new Counter[256];
        for (int i = 0; i < 16384; i++)
        {
            var node = world.Create("Prop", parent);
            if (i % 64 == 0) agents[i / 64] = world.Add<Counter>(node);
        }
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(world));
        engine.Start();
        foreach (bool toggle in new[] { false, true })
        {
            const int steps = 256;
            void Tick(int step)
            {
                if (toggle) agents[0].Enabled = (step & 1) != 0;
                engine.Tick(0);
            }
            for (int i = 0; i < 8; i++) Tick(i);
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < steps; i++) Tick(i);
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"[scripts] {world.Nodes.Count} nodes, {agents.Length} scripts, toggle {toggle}, {steps} updates {ms:F3} ms, {allocated} B");
            Check(allocated == 0);
            Check(agents[0].Updates == (toggle ? 396 : 264));
            Check(agents[1].Updates == (toggle ? 528 : 264));
        }
        Check(agents[0] is { Starts: 133, Stops: 132 });
        parent.Active = false;
        engine.Tick(0);
        Check(agents.All(a => a.Stops == a.Starts));
        parent.Active = true;
        engine.Tick(0);
        Check(agents.All(a => a.Starts == a.Stops + 1));
    }

    private static void SchemaIsolation()
    {
        var first = new SceneSchema();
        int count = first.Types.Count;
        first.Types.Register<ScriptProbe>();
        const int samples = 32;
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        var schemas = new SceneSchema[samples];
        for (int i = 0; i < samples; i++) schemas[i] = new SceneSchema();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Schema] {count} types, {samples} schemas {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2} ms, {bytes / samples} B/schema");
        Check(bytes < 32768 * samples);
        foreach (var schema in schemas)
        {
            Check(schema.Types.Get<Transform>() == first.Types.Get<Transform>() && schema.Scripts == first.Scripts);
            Check(schema.Types != first.Types && schema.Serializer != first.Serializer && schema.Types.Count == count);
            Reject<InvalidOperationException>(() => schema.Types.Get<ScriptProbe>());
        }
        using var world = new SceneWorld(first);
        var probe = world.Add<ScriptProbe>(world.Create("Local only"));
        var saved = world.Serialize();
        Reject<InvalidDataException>(() => SceneWorld.Deserialize(saved, schemas[0]));
        schemas[0].Types.Register<ScriptProbe>();
        using var copy = SceneWorld.Deserialize(saved, schemas[0]);
        Check(copy.Find<ScriptProbe>(probe.Id) is { IsAlive: true });
        Reject<InvalidOperationException>(() => schemas[1].Types.Get<ScriptProbe>());
#if DEBUG
        var handlers = typeof(SceneSchema).Assembly.GetCustomAttributes(
            typeof(System.Reflection.Metadata.MetadataUpdateHandlerAttribute), false);
        var handler = handlers.Cast<System.Reflection.Metadata.MetadataUpdateHandlerAttribute>()
            .Single(h => h.HandlerType == typeof(SceneSchema));
        handler.HandlerType.GetMethod("ClearCache")!.Invoke(null, [null]);
#endif
        Parallel.For(0, samples, i => schemas[i] = new SceneSchema());
        var updated = schemas[0].Types.Get<Transform>();
        Check(schemas.All(schema => schema.Types.Get<Transform>() == updated && schema.Types.Count == count));
#if DEBUG
        Check(updated != first.Types.Get<Transform>() && schemas[0].Scripts != first.Scripts);
        Check(world.Serialize().AsSpan().SequenceEqual(saved));
#endif
    }

    private static void HostOwnership()
    {
        var schema = new SceneSchema();
        schema.Types.Register<Counter>();
        using var world = new SceneWorld(schema);
        var counter = world.Add<Counter>(world.Create("Owner"));
        world.Add<Collider>(counter.Node);
        using var engine = new EngineHost();
        var simulation = new SceneSimulation(world);
        engine.Add(simulation);
        engine.Start();
        var store = world.Entities;
        var id = store.Create();
        Reject<InvalidOperationException>(world.Dispose);
        Check(counter.IsAlive && world.Physics.Loaded && store.Alive(id));
        foreach (var duplicate in new[] { new SceneSimulation(world), simulation })
        {
            using var second = new EngineHost();
            second.Add(duplicate);
            Reject<InvalidOperationException>(second.Start);
            Check(second.State == EngineState.Stopped && world.EntityCount == 1 && store.Alive(id));
            Check(counter.Starts == 1 && counter.Stops == 0);
            engine.Tick(1.0 / 60);
        }
        Check(counter.Updates == 2 && counter.Fixed == 2 && world.Physics.Steps == 2);
        engine.Dispose();
        Check(counter.Stops == 1 && world.EntityCount == 0 && !world.Physics.Loaded);
        using var restart = new EngineHost();
        restart.Add(simulation);
        restart.Start();
        restart.Tick(0);
        Check(counter.Starts == 2 && counter.Updates == 3);
    }

    private readonly record struct CheckJob(Action Check) : IEntityJob
    {
        public void Execute(EntityChunk chunk) => Check();
    }

    private static void BusyWorld()
    {
        var schema = new SceneSchema();
        schema.Types.Register<ScriptProbe>();
        using var world = new SceneWorld(schema);
        var node = world.Create("Busy");
        world.Add<Collider>(node);
        var script = world.Add<ScriptProbe>(node);
        var store = world.Entities;
        var entity = store.Create();
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(world));
        engine.Start();
        var ran = false;
        engine.Post(() => ran = true);
        int attempts = 0;
        void CheckBusy()
        {
            attempts++;
            Reject<InvalidOperationException>(() => engine.Tick(0));
            Reject<InvalidOperationException>(engine.Dispose);
            Check(engine.State == EngineState.Running && !engine.Stopping.IsCancellationRequested);
            Check(!ran && engine.Time.Frame == 0);
            Check(world.Physics.Loaded);
        }
        store.Run(store.Query, new CheckJob(CheckBusy));
        script.Destroying = CheckBusy;
        world.Remove(script);
        Check(attempts == 2 && store.Alive(entity));
        engine.Tick(0);
        Check(ran && engine.Time.Frame == 1);
        engine.Dispose();
        Check(engine.State == EngineState.Stopped && !world.Physics.Loaded && world.EntityCount == 0);

        using var other = new EngineHost();
        other.Add(new SceneSimulation(world));
        var next = world.Entities;
        var id = next.Create();
        next.Run(next.Query, new CheckJob(() => Reject<InvalidOperationException>(other.Start)));
        Check(other.State == EngineState.Stopped && !world.Physics.Loaded && next.Alive(id));
    }

    private static void Disposal()
    {
        var schema = new SceneSchema();
        schema.Types.Register<ScriptProbe>();
        using var world = new SceneWorld(schema);
        var retained = Populate(world);
        world.Dispose();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Console.WriteLine($"[World disposal] {world.Nodes.Count} nodes, camera alive {retained.Camera.IsAlive}, collider alive {retained.Collider.IsAlive}");
        Check(!retained.Camera.IsAlive && !retained.Collider.IsAlive);
        Check(world.Nodes.Count == 0 && world.ActiveCamera == null && world.EntityCount == 0);
        Reject<ObjectDisposedException>(() => _ = world.Entities);
        Reject<ObjectDisposedException>(() => world.Create("Too late"));
        Reject<ObjectDisposedException>(world.Validate);
        using var host = new EngineHost();
        host.Add(new SceneSimulation(world));
        Reject<ObjectDisposedException>(host.Start);
        Check(host.State == EngineState.Stopped && !world.Physics.Loaded);
        GC.KeepAlive(world);

        using var failing = new SceneWorld(schema);
        var probe = failing.Add<ScriptProbe>(failing.Create("During removal"));
        var handle = failing.Entities.Create();
        probe.Destroying = () => Reject<InvalidOperationException>(failing.Dispose);
        failing.Remove(probe);
        Check(failing.Entities.Alive(handle));
        probe = failing.Add<ScriptProbe>(failing.Create("During disposal"));
        probe.Destroying = () =>
        {
            failing.Dispose();
            Reject<ObjectDisposedException>(() => _ = failing.Entities);
            throw new IOException("Destroy failed");
        };
        failing.Settings.MainCamera = failing.Add<Camera>(probe.Node);
        Reject<AggregateException>(failing.Dispose);
        Check(!probe.IsAlive && failing.EntityCount == 0 && failing.Nodes.Count == 0 && failing.ActiveCamera == null);
        failing.Dispose();

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (WeakReference Camera, WeakReference Collider) Populate(SceneWorld world)
        {
            world.Settings.MainCamera = world.Add<Camera>(world.Create("Camera"));
            var body = world.Add<Collider>(world.Create("Body"));
            world.Entities.Create();
            return (new(world.Settings.MainCamera), new(body));
        }
    }

    private static void Dispatch()
    {
        const int count = 16384, stride = 64, frames = 64;
        var schema = new SceneSchema();
        schema.Types.Register<EqualScript>();
        schema.Types.Register<DispatchProbe>();
        using var world = new SceneWorld(schema);
        var probes = new DispatchProbe[count / stride];
        for (int i = 0; i < count; i++)
        {
            var node = world.Create("Actor");
            if (i % stride == 0) probes[i / stride] = world.Add<DispatchProbe>(node);
            else world.Add<EqualScript>(node);
        }
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(world));
        engine.Start();
        const double delta = 1.0 / 60;
        for (int i = 0; i < 8; i++) engine.Tick(delta);
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        for (int i = 0; i < frames; i++) engine.Tick(delta);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Script dispatch] {count} scripts, {probes.Length} updating, {frames} fixed + render ticks, {ms:F2} ms, {bytes} B");
        Check(bytes == 0 && probes.All(p => p.Fixed == frames + 8 && p.Updates == p.Fixed && p.Late == p.Fixed));
#if DEBUG
        // Exercise the registered handler between frames. The new schedule must not
        // drop or double-dispatch existing instances when no membership has changed.
        var handlers = typeof(SceneSimulation).Assembly.GetCustomAttributes(
            typeof(System.Reflection.Metadata.MetadataUpdateHandlerAttribute), false);
        var handler = handlers.Cast<System.Reflection.Metadata.MetadataUpdateHandlerAttribute>()
            .Single(h => h.HandlerType.Name == "ScriptSchedule");
        handler.HandlerType.GetMethod("ClearCache")!.Invoke(null, [null]);
#endif
        var first = probes[0];
        var last = probes[^1];
        first.DuringUpdate = () => last.Enabled = false;
        engine.Tick(delta);
        Check(last.Fixed == frames + 9 && last.Updates == frames + 8 && last.Late == frames + 8);
        engine.Tick(delta);
        Check(last.Fixed == frames + 9 && last.Late == frames + 8);
        first.DuringUpdate = null;
        last.Enabled = true;
        last.DuringUpdate = () => first.Enabled = false;
        engine.Tick(delta);
        Check(last.Fixed == frames + 10 && last.Updates == frames + 9 && last.Late == frames + 9);
        Check(first.Fixed == frames + 11 && first.Updates == frames + 11 && first.Late == frames + 10);
    }

    private static void BatchDeactivate()
    {
        const int count = 32768;
        var schema = new SceneSchema();
        schema.Types.Register<ScriptProbe>();
        using var world = new SceneWorld(schema);
        var scripts = new ScriptProbe[count];
        var updates = new List<int>(count);
        var stops = new List<int>(count);
        for (int i = 0; i < count; i++)
        {
            int index = i;
            var script = scripts[i] = world.Add<ScriptProbe>(world.Create("Actor"));
            script.Stopping = () => stops.Add(index);
            script.Updating = () => updates.Add(index);
        }
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(world));
        engine.Start();
        engine.Tick(0);
        updates.Clear();
        for (int i = 0; i < count; i += 2) scripts[i].Enabled = false;
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        engine.Tick(0);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Script stops] {count / 2} of {count} interleaved, {ms:F2} ms, {bytes} B");
        Check(bytes == 0 && stops.Count == count / 2 && updates.Count == count / 2);
        for (int i = 0; i < count / 2; i++)
            Check(stops[i] == count - 2 - i * 2 && updates[i] == i * 2 + 1);

        stops.Clear();
        updates.Clear();
        foreach (var script in scripts) script.Enabled = true;
        engine.Tick(0);
        engine.Dispose();
        Check(stops.Count == count && updates.Count == count);
        for (int i = 0; i < count; i++)
        {
            int expected = i < count / 2 ? i * 2 + 1 : (i - count / 2) * 2;
            Check(updates[i] == expected && stops[count - 1 - i] == expected);
        }
    }

    private static void InstanceIdentity()
    {
        var schema = new SceneSchema();
        schema.Types.Register<EqualScript>();
        using var world = new SceneWorld(schema);
        schema.Types.Register<OtherEqualScript>();
        var first = world.Add<EqualScript>(world.Create("A"));
        var other = world.Add<EqualScript>(world.Create("B"));
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(world));
        engine.Start();
        first.Enabled = false;
        engine.Tick(0);
        Check(first is { Starts: 1, Stops: 1 } && other is { Starts: 1, Stops: 0 });
        first.Enabled = true;
        engine.Tick(0);
        engine.Dispose();
        Check(first is { Starts: 2, Stops: 2 } && other is { Starts: 1, Stops: 1 });

        var sibling = world.Add<OtherEqualScript>(first.Node);
        Check(first.Equals(sibling) && sibling.Equals(first));
        world.Remove(sibling);
        Check(first.IsAlive && !sibling.IsAlive && first.Node.Get<EqualScript>() == first);
        Check(first.Node.Get<OtherEqualScript>() == null && first.Node.Components.Count == 2);
        sibling = world.Add<OtherEqualScript>(first.Node);
        world.Remove(first);
        Check(!first.IsAlive && sibling.IsAlive && sibling.Node.Get<OtherEqualScript>() == sibling);
        using var restored = SceneWorld.Deserialize(world.Serialize(), schema);
        Check(restored.Find<OtherEqualScript>(sibling.Id) != null && restored.Find<EqualScript>(first.Id) == null);
    }

    private static void StopFailure()
    {
        var schema = new SceneSchema();
        schema.Types.Register<ScriptProbe>();
        using var world = new SceneWorld(schema);
        var scripts = new ScriptProbe[8];
        var stops = new List<int>();
        for (int i = 0; i < scripts.Length; i++)
        {
            int index = i;
            var script = scripts[i] = world.Add<ScriptProbe>(world.Create("Actor"));
            script.Stopping = () =>
            {
                stops.Add(index);
                if (index == 6) scripts[4].Enabled = false;
                if (index == 4) throw new ApplicationException("Failed during deactivation.");
            };
        }
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(world));
        engine.Start();
        scripts[6].Enabled = false;
        Reject<ApplicationException>(() => engine.Tick(0));
        Check(engine.State == EngineState.Stopped && stops.SequenceEqual([6, 4, 7, 5, 3, 2, 1, 0]));
    }

    private static void BranchChanges()
    {
        using var scene = new SceneWorld();
        var nodes = new GameObject[129];
        for (int i = 0; i < nodes.Length; ++i) nodes[i] = scene.Create($"Actor {i}", i == 0 ? null : nodes[(i - 1) / 2]);
        var alternate = scene.Create("Alternate");
        var random = new Random(222);
        for (int i = 0; i < 512; i++)
        {
            var node = nodes[random.Next(1, nodes.Length)];
            var parent = i % 7 == 0 ? alternate : nodes[random.Next(nodes.Length)];
            if (i % 3 == 0) node.Active = !node.Active;
            else if (!SceneWorld.IsDescendant(parent, node)) scene.Reparent(node, parent, false);
            if (i % 23 == 0) alternate.Active = !alternate.Active;
            if (i % 13 == 0) nodes[0].Active = !nodes[0].Active;
            foreach (var current in nodes) Check(current.ActiveInHierarchy == Expected(current));
        }
        using var restored = SceneWorld.Deserialize(scene.Serialize());
        foreach (var node in restored.Nodes)
            Check(node.ActiveInHierarchy == Expected(scene.Find<GameObject>(node.Id)!));
        foreach (var node in restored.Nodes) node.Active = true;
        var retired = restored.Nodes.ToArray();
        Parallel.For(0, 16, _ =>
        {
            foreach (var node in retired)
                if (!node.ActiveInHierarchy) throw new Exception("Inconsistent shared branch activation.");
        });
        restored.DeleteMany(retired);
        Check(retired.All(n => !n.ActiveInHierarchy));

        static bool Expected(GameObject item)
        {
            for (var node = item; node != null; node = node.Parent)
                if (!node.Active || !node.IsAlive) return false;
            return true;
        }
    }

    private static void MeasureActivation(int depth)
    {
        using var scene = new SceneWorld();
        var root = scene.Create("Root");
        var parent = root;
        for (int i = 2; i < depth; ++i) parent = scene.Create("Branch", parent);
        var leaves = new GameObject[4096];
        for (int i = 0; i < leaves.Length; ++i) leaves[i] = scene.Create("Leaf", parent);
        foreach (bool toggle in new[] { false, true })
        {
            const int warmup = 64, frames = 256;
            foreach (var leaf in leaves) Check(leaf.ActiveInHierarchy);
            // Warm the exact loop first. An on-stack JIT transition on the test
            // thread can otherwise appear in the per-thread allocation counter.
            Check(CountActive(root, leaves, toggle, warmup) == leaves.Length * (toggle ? warmup / 2 : warmup));
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            int active = CountActive(root, leaves, toggle, frames);
            var elapsed = Stopwatch.GetElapsedTime(start);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"[Activation] {frames} frames, {leaves.Length} leaves, depth {depth}, toggle {toggle}, {elapsed.TotalMilliseconds:F3} ms, {allocated} B");
            Check(active == leaves.Length * (toggle ? frames / 2 : frames));
            Check(allocated == 0);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int CountActive(GameObject root, GameObject[] leaves, bool toggle, int frames)
    {
        int active = 0;
        for (int i = 0; i < frames; ++i)
        {
            if (toggle) root.Active = (i & 1) != 0;
            foreach (var leaf in leaves) if (leaf.ActiveInHierarchy) active++;
        }
        return active;
    }

    private static void Mutations()
    {
        var schema = new SceneSchema();
        schema.Types.Register<Counter>();
        schema.Types.Register<ScriptProbe>();
        using var world = new SceneWorld(schema);
        var parent = world.Create("Parent");
        var branch = world.Create("Branch", parent);
        var target = world.Create("Target", branch);
        var inactive = world.Create("Hidden");
        inactive.Active = false;
        var probe = world.Add<ScriptProbe>(parent);
        Counter? spawned = null, replacement = null;
        probe.Starting = () => spawned = world.Add<Counter>(target);
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(world));
        engine.Start();
        Check(spawned is { Starts: 0 });
        engine.Tick(0);
        Check(spawned is { Starts: 1, Updates: 1 });

        // Stop runs in reverse order. Removing an already visited script must
        // still retire it on the next boundary, even with no other edits.
        probe.Stopping = () =>
        {
            world.Remove(spawned!);
            replacement = world.Add<Counter>(target);
        };
        probe.Enabled = false;
        engine.Tick(0);
        Check(spawned is { IsAlive: false, Updates: 1 } && replacement is { Starts: 1, Updates: 1 });
        engine.Tick(0);
        Check(spawned!.Stops == 1 && replacement!.Updates == 2);

        world.Reparent(branch, inactive, false);
        engine.Tick(0);
        Check(replacement is { Stops: 1, Updates: 2 });
        world.Reparent(branch, null, false);
        engine.Tick(0);
        Check(replacement is { Starts: 2, Updates: 3 });
        var copied = world.Duplicate(branch).Children[0].Get<Counter>()!;
        engine.Tick(0);
        Check(copied is { Starts: 1, Updates: 1 });
        world.Delete(copied.Node.Parent!);
        engine.Tick(0);
        Check(copied is { Stops: 1, Updates: 1, IsAlive: false });

        probe.Starting = () => probe.Enabled = false;
        probe.Stopping = () => probe.Stopping = null;
        probe.Enabled = true;
        engine.Tick(0);
        Check(!probe.Enabled && probe.Stopping != null);
        engine.Tick(0);
        Check(probe.Stopping == null);
        probe.Starting = null;
        probe.Updating = () => replacement!.Enabled = false;
        probe.Enabled = true;
        engine.Tick(0);
        Check(!replacement!.Enabled && replacement.Stops == 1);
        engine.Tick(0);
        Check(replacement.Stops == 2);
        world.Remove(probe);
        engine.Tick(0);
        replacement.Enabled = true;
        engine.Tick(1.0 / 60);
        Check(replacement is { Fixed: 1, Starts: 3 });
    }
}

public abstract class DispatchBase : ScriptComponent
{
    public int Fixed, Updates;
    internal Action? DuringUpdate;
    public override void FixedUpdate(in FrameTime time) => Fixed++;
    public override void Update(in FrameTime time)
    {
        Updates++;
        DuringUpdate?.Invoke();
    }
}

[EngineType("DispatchProbe")]
public sealed class DispatchProbe : DispatchBase
{
    public int Late;
    public new void Update(in FrameTime time) => throw new InvalidOperationException("Hidden callback is not a virtual override.");
    public override void LateUpdate(in FrameTime time) => Late++;
}

[EngineType("EqualScript")]
public sealed class EqualScript : ScriptComponent
{
    public int Starts, Stops;
    public override void Start() => Starts++;
    public override void Stop() => Stops++;
    public override bool Equals(object? obj) => obj is EqualScript or OtherEqualScript;
    public override int GetHashCode() => 0;
}

[EngineType("OtherEqualScript")]
public sealed class OtherEqualScript : ScriptComponent
{
    public override bool Equals(object? obj) => obj is EqualScript or OtherEqualScript;
    public override int GetHashCode() => 0;
}

[EngineType("ScriptProbe")]
public sealed class ScriptProbe : ScriptComponent
{
    internal Action? Starting, Stopping, Updating, Destroying;
    protected override void OnDestroyed() => Destroying?.Invoke();
    public override void Start() => Starting?.Invoke();
    public override void Stop() => Stopping?.Invoke();
    public override void Update(in FrameTime time) => Updating?.Invoke();
}
