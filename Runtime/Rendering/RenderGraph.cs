using Toy3D.Scenes;

namespace Toy3D.Rendering;

public enum ResourceState
{
    Undefined, TransferDestination, VertexIndex, Sampled, Color, Depth, TransferSource, Present, External,
    StorageRead, StorageWrite, Indirect, ColorLoad,
}

public readonly record struct ResourceUse(string Name, ResourceState State);
public readonly record struct Transition(string Name, ResourceState From, ResourceState To, int Slot);
/// <summary>Immutable graph metadata without native resources or user callbacks.</summary>
public sealed record RenderGraphInfo(int Width, int Height, string Format, RenderPath Path, bool Composite,
    bool History, IReadOnlyList<RenderPassPlan> Passes);

public sealed record RenderPassPlan(string Name, IReadOnlyList<Transition> Transitions)
{
    /// <summary>All declared accesses, including repeated reads that need no state transition.</summary>
    public IReadOnlyList<ResourceUse> Uses { get; init; } = [];

    /// <summary>Techniques implemented by this pass, including shared work. Actual activation depends on the camera.</summary>
    public IReadOnlyList<RenderFeature> Techniques { get; init; } = [];

    /// <summary>Execution dependencies by index, including the last user of each recycled slot.</summary>
    public IReadOnlyList<int> Dependencies { get; init; } = [];
}

/// <summary>Single-writer resource versions. Compilation orders producers and aliases non-overlapping temporaries.</summary>
public sealed class RenderGraph
{
    private sealed record Resource(string? Type, ResourceState Initial);
    private sealed record Pass(string Name, ResourceUse[] Uses);
    private readonly Dictionary<string, Resource> _resources = new(StringComparer.Ordinal);
    private readonly List<Pass> _passes = [];
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);

    public void Import(string name, ResourceState initial = ResourceState.Undefined)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!Enum.IsDefined(initial)) throw new ArgumentOutOfRangeException(nameof(initial));
        _resources.Add(name, new(null, initial));
    }

    public void Temporary(string name, string allocationType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(allocationType);
        _resources.Add(name, new(allocationType, ResourceState.Undefined));
    }

    // The camera's last color version is backed by the caller's output image instead of the transient pool.
    internal void Export(string name) => _resources[name] = _resources[name] with { Type = null };

    public void Add(string name, params ResourceUse[] uses)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(uses);
        HashSet<string> seen = [];
        foreach (var use in uses)
        {
            if (string.IsNullOrWhiteSpace(use.Name) || !_resources.ContainsKey(use.Name) ||
                use.State == ResourceState.Undefined || !Enum.IsDefined(use.State) || !seen.Add(use.Name))
                throw new ArgumentException($"Invalid or repeated use of '{use.Name}' in '{name}'.", nameof(uses));
        }
        if (uses.Length == 0 || !_names.Add(name)) throw new ArgumentException($"Empty or duplicate pass '{name}'.");
        _passes.Add(new(name, [.. uses]));
    }

    public IReadOnlyList<RenderPassPlan> Compile() => Build([]);

    /// <summary>Keep the producers of these resource versions and their transitive inputs.</summary>
    public IReadOnlyList<RenderPassPlan> CompileFor(params string[] outputs)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        if (outputs.Length == 0) throw new ArgumentException("At least one output is required.", nameof(outputs));
        return Build(outputs);
    }

    private IReadOnlyList<RenderPassPlan> Build(string[] outputs)
    {
        Dictionary<string, int> producers = [];
        for (int i = 0; i < _passes.Count; i++)
        foreach (var use in _passes[i].Uses)
            if (Writes(use.State) && !producers.TryAdd(use.Name, i))
                throw new InvalidOperationException($"Multiple writers for {use.Name}. Use distinct versions.");

        // Iterative DFS keeps declaration order for independent work and allows arbitrarily deep graphs.
        var status = new byte[_passes.Count];
        var order = new List<int>(_passes.Count);
        Stack<(int Pass, int Next)> stack = [];
        if (outputs.Length == 0)
        {
            for (int i = 0; i < _passes.Count; i++) Visit(i);
        }
        else
        {
            foreach (var output in outputs)
            {
                if (string.IsNullOrWhiteSpace(output) || !_resources.ContainsKey(output))
                    throw new ArgumentException($"Unknown output '{output}'.", nameof(outputs));
                if (producers.TryGetValue(output, out int producer)) Visit(producer);
                else if (_resources[output].Initial == ResourceState.Undefined)
                    throw new InvalidOperationException($"Uninitialized output '{output}'.");
            }
        }

        var last = new Dictionary<string, int>();
        var indices = new int[_passes.Count];
        for (int i = 0; i < order.Count; i++)
        {
            indices[order[i]] = i;
            foreach (var use in _passes[order[i]].Uses) last[use.Name] = i;
        }
        // Exported versions outlive all commands in the compiled graph.
        foreach (var output in outputs) last[output] = order.Count;
        Dictionary<string, List<int>> readers = [];
        List<(string Type, int End, string Name)> slots = [];
        Dictionary<string, int> assigned = [];
        var states = _resources.ToDictionary(p => p.Key, p => p.Value.Initial);
        List<RenderPassPlan> plans = [];
        for (int i = 0; i < order.Count; i++)
        {
            var pass = _passes[order[i]];
            List<Transition> barriers = [];
            HashSet<int> dependencies = [];
            foreach (var use in pass.Uses)
            {
                var name = use.Name;
                if (!Writes(use.State) && producers.TryGetValue(name, out int producer))
                    dependencies.Add(indices[producer]);
                if (_resources[name].Type != null && !Writes(use.State))
                {
                    if (!readers.TryGetValue(name, out var uses)) readers.Add(name, uses = []);
                    uses.Add(i);
                }
                int slot = -1;
                if (_resources[name].Type is { } type && !assigned.TryGetValue(name, out slot))
                {
                    slot = slots.FindIndex(s => s.Type == type && s.End < i);
                    if (slot < 0)
                    {
                        slot = slots.Count;
                        slots.Add((type, last[name], name));
                    }
                    else
                    {
                        var previous = slots[slot];
                        // Independent readers can still overlap on the GPU. Reuse waits on all of them.
                        if (readers.TryGetValue(previous.Name, out var readersOfSlot)) dependencies.UnionWith(readersOfSlot);
                        else dependencies.Add(previous.End);
                        states[name] = states[previous.Name];
                        slots[slot] = (type, last[name], name);
                    }
                    assigned.Add(name, slot);
                }
                if (states[name] != use.State || Writes(use.State))
                    barriers.Add(new(name, states[name], use.State, slot));
                states[name] = use.State;
            }
            plans.Add(new(pass.Name, barriers.AsReadOnly())
            {
                Uses = Array.AsReadOnly(pass.Uses), Dependencies = Array.AsReadOnly(dependencies.Order().ToArray()),
            });
        }
        return plans.AsReadOnly();

        void Visit(int root)
        {
            if (status[root] == 2) return;
            stack.Push((root, 0));
            while (stack.TryPop(out var item))
            {
                var pass = _passes[item.Pass];
                status[item.Pass] = 1;
                int j = item.Next;
                for (; j < pass.Uses.Length; j++)
                {
                    var read = pass.Uses[j];
                    if (Writes(read.State)) continue;
                    if (!producers.TryGetValue(read.Name, out int writer))
                    {
                        if (_resources[read.Name].Initial == ResourceState.Undefined)
                            throw new InvalidOperationException($"Uninitialized read of '{read.Name}' in '{pass.Name}'.");
                        continue;
                    }
                    if (status[writer] == 2) continue;
                    if (status[writer] == 1)
                        throw new InvalidOperationException($"Cycle at '{pass.Name}' reading '{read.Name}' from '{_passes[writer].Name}'.");
                    stack.Push((item.Pass, j + 1));
                    stack.Push((writer, 0));
                    break;
                }
                if (j != pass.Uses.Length) continue;
                status[item.Pass] = 2;
                order.Add(item.Pass);
            }
        }
    }

    private static bool Writes(ResourceState state) =>
        state is ResourceState.TransferDestination or ResourceState.Color or ResourceState.Depth or ResourceState.StorageWrite;
}
