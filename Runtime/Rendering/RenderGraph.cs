namespace Toy3D.Rendering;

public enum ResourceState
{
    Undefined, TransferDestination, VertexIndex, Sampled, Color, Depth, TransferSource, Present, External,
    StorageRead, StorageWrite, Indirect,
}

public readonly record struct ResourceUse(string Name, ResourceState State);
public readonly record struct Transition(string Name, ResourceState From, ResourceState To, int Slot);
public sealed record RenderPassPlan(string Name, IReadOnlyList<Transition> Transitions);

/// <summary>Single-writer resource versions. Compilation orders producers and aliases non-overlapping temporaries.</summary>
public sealed class RenderGraph
{
    private sealed record Resource(string? Type, ResourceState Initial);
    private sealed record Pass(string Name, ResourceUse[] Uses);
    private readonly Dictionary<string, Resource> _resources = new(StringComparer.Ordinal);
    private readonly List<Pass> _passes = [];

    public void Import(string name, ResourceState initial = ResourceState.Undefined) =>
        _resources.Add(name, new(null, initial));

    public void Temporary(string name, string allocationType) =>
        _resources.Add(name, new(allocationType, ResourceState.Undefined));

    public void Add(string name, params ResourceUse[] uses)
    {
        if (uses.Length == 0 || _passes.Exists(p => p.Name == name) ||
            uses.Select(r => r.Name).Distinct().Count() != uses.Length ||
            uses.Any(r => !_resources.ContainsKey(r.Name) || r.State == ResourceState.Undefined || !Enum.IsDefined(r.State)))
            throw new ArgumentException("Invalid pass or resource use.");
        _passes.Add(new(name, [.. uses]));
    }

    public IReadOnlyList<RenderPassPlan> Compile()
    {
        var producers = new Dictionary<string, Pass>();
        foreach (var pass in _passes)
        foreach (var use in pass.Uses)
            if (Writes(use.State) && !producers.TryAdd(use.Name, pass))
                throw new InvalidOperationException($"Multiple writers for {use.Name}. Use distinct versions.");

        List<Pass> order = [];
        HashSet<Pass> done = [], pending = [];
        foreach (var pass in _passes) Visit(pass);
        var last = new Dictionary<string, int>();
        for (int i = 0; i < order.Count; i++)
            foreach (var use in order[i].Uses) last[use.Name] = i;
        List<(string Type, int End)> slots = [];
        Dictionary<string, int> assigned = [];
        var states = _resources.ToDictionary(p => p.Key, p => p.Value.Initial);
        List<RenderPassPlan> plans = [];
        for (int i = 0; i < order.Count; i++)
        {
            var pass = order[i];
            List<Transition> barriers = [];
            foreach (var use in pass.Uses)
            {
                var name = use.Name;
                int slot = -1;
                if (_resources[name].Type is { } type && !assigned.TryGetValue(name, out slot))
                {
                    slot = slots.FindIndex(s => s.Type == type && s.End < i);
                    if (slot < 0) { slot = slots.Count; slots.Add((type, last[name])); }
                    else slots[slot] = (type, last[name]);
                    assigned.Add(name, slot);
                }
                if (states[name] != use.State || Writes(use.State))
                    barriers.Add(new(name, states[name], use.State, slot));
                states[name] = use.State;
            }
            plans.Add(new(pass.Name, barriers.AsReadOnly()));
        }
        return plans.AsReadOnly();

        void Visit(Pass pass)
        {
            if (done.Contains(pass)) return;
            if (pending.Count > 256 || !pending.Add(pass)) throw new InvalidOperationException("Invalid render graph cycle or depth.");
            foreach (var read in pass.Uses.Where(r => !Writes(r.State)))
                if (producers.TryGetValue(read.Name, out var writer)) Visit(writer);
                else if (_resources[read.Name].Initial == ResourceState.Undefined)
                    throw new InvalidOperationException($"Uninitialized read of {read.Name}.");
            pending.Remove(pass);
            done.Add(pass);
            order.Add(pass);
        }

        static bool Writes(ResourceState state) =>
            state is ResourceState.TransferDestination or ResourceState.Color or ResourceState.Depth or ResourceState.StorageWrite;
    }
}
