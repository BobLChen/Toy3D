using System.Diagnostics;
using Toy3D.Core;
using Toy3D.Core.Reflection;
using Toy3D.Scenes;
using static Tests;

internal static class ScriptCases
{
    internal static void Run()
    {
        Mutations();
        BranchChanges();
        foreach (int depth in new[] { 2, 16, 128 }) MeasureActivation(depth);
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
            int active = 0;
            const int frames = 64;
            foreach (var leaf in leaves) Check(leaf.ActiveInHierarchy);
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < frames; ++i)
            {
                if (toggle) root.Active = (i & 1) != 0;
                foreach (var leaf in leaves) if (leaf.ActiveInHierarchy) active++;
            }
            var elapsed = Stopwatch.GetElapsedTime(start);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Check(active == leaves.Length * (toggle ? frames / 2 : frames) && allocated == 0);
            Console.WriteLine($"[Activation] {frames} frames, {leaves.Length} leaves, depth {depth}, toggle {toggle}, {elapsed.TotalMilliseconds:F3} ms, {allocated} B");
        }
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

[EngineType("ScriptProbe")]
public sealed class ScriptProbe : ScriptComponent
{
    internal Action? Starting, Stopping, Updating;
    public override void Start() => Starting?.Invoke();
    public override void Stop() => Stopping?.Invoke();
    public override void Update(in FrameTime time) => Updating?.Invoke();
}
