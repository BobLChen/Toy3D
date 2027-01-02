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
        HashSet<string>? seen = uses.Length > 8 ? new(uses.Length, StringComparer.Ordinal) : null;
        for (int i = 0; i < uses.Length; i++)
        {
            var use = uses[i];
            bool duplicate = false;
            if (seen != null) duplicate = !seen.Add(use.Name);
            else
                for (int j = 0; j < i; j++)
                    if (uses[j].Name == use.Name) { duplicate = true; break; }
            if (string.IsNullOrWhiteSpace(use.Name) || !_resources.ContainsKey(use.Name) ||
                use.State == ResourceState.Undefined || !Enum.IsDefined(use.State) || duplicate)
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

    // All mutable compilation state is local to a build. Concurrent readers
    // of the same layout form a group. A layout change or an in-place blend
    // must wait for the whole group before the image can be used again.
    private sealed class Lifetime(Resource resource)
    {
        public readonly string? Type = resource.Type;
        public ResourceState State = resource.Initial;
        public int Producer = -1, Slot = -1, Last;
        public Lifetime? NextEnding;
        private int _firstReader = -1, _transition = -1;
        private List<int>? _others;

        public void Read(int pass, ResourceState state, Dependencies dependencies)
        {
            if (_firstReader >= 0 && (State != state || state == ResourceState.ColorLoad))
            {
                WaitForUsers(dependencies);
                _others?.Clear();
                _transition = _firstReader = pass;
                return;
            }
            if (_transition >= 0) dependencies.Add(_transition);
            if (_firstReader < 0) _firstReader = pass;
            else (_others ??= []).Add(pass);
        }

        public void WaitForUsers(Dependencies dependencies)
        {
            dependencies.Add(_firstReader < 0 ? Last : _firstReader);
            if (_others != null) foreach (int pass in _others) dependencies.Add(pass);
        }
    }

    // A source pass can contribute multiple reads and recycled attachments. Stamp its index
    // once per destination instead of allocating a hash table per pass or clearing a wide one.
    private sealed class Dependencies(int passCount)
    {
        private readonly int[] _seen = new int[passCount];
        private readonly List<int> _sources = [];
        private int _stamp = 1;

        public void Add(int source)
        {
            if (_seen[source] == _stamp) return;
            _seen[source] = _stamp;
            _sources.Add(source);
        }

        public IReadOnlyList<int> FinishPass()
        {
            _stamp++;
            if (_sources.Count == 0) return [];
            var values = _sources.ToArray();
            _sources.Clear();
            if (values.Length > 1) Array.Sort(values);
            return Array.AsReadOnly(values);
        }
    }

    // Bucket releases by last use. Recycle the lowest free slot of the
    // requested type, keeping the same deterministic numbering as first-fit.
    private sealed class TransientSlots(int passCount)
    {
        private readonly Lifetime?[] _ending = new Lifetime?[passCount];
        private readonly Dictionary<string, PriorityQueue<Lifetime, int>> _free = new(StringComparer.Ordinal);
        private int _count;

        public void BeginPass(int pass)
        {
            if (pass == 0) return;
            for (var item = _ending[pass - 1]; item != null; item = item.NextEnding)
            {
                if (!_free.TryGetValue(item.Type!, out var slots)) _free.Add(item.Type!, slots = new());
                slots.Enqueue(item, item.Slot);
            }
        }

        public void Assign(Lifetime item, Dependencies dependencies)
        {
            if (_free.TryGetValue(item.Type!, out var slots) && slots.TryDequeue(out var previous, out int index))
            {
                previous.WaitForUsers(dependencies);
                item.State = previous.State;
                item.Slot = index;
            }
            else item.Slot = _count++;
            if (item.Last >= _ending.Length) return;
            item.NextEnding = _ending[item.Last];
            _ending[item.Last] = item;
        }
    }

    private IReadOnlyList<RenderPassPlan> Build(string[] outputs)
    {
        var resources = _resources.ToDictionary(p => p.Key, p => new Lifetime(p.Value), StringComparer.Ordinal);
        for (int i = 0; i < _passes.Count; i++)
        foreach (var use in _passes[i].Uses)
        {
            if (!Writes(use.State)) continue;
            var item = resources[use.Name];
            if (item.Producer >= 0)
                throw new InvalidOperationException($"Multiple writers for {use.Name}. Use distinct versions.");
            item.Producer = i;
        }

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
                if (string.IsNullOrWhiteSpace(output) || !resources.TryGetValue(output, out var resource))
                    throw new ArgumentException($"Unknown output '{output}'.", nameof(outputs));
                if (resource.Producer >= 0) Visit(resource.Producer);
                else if (resource.State == ResourceState.Undefined)
                    throw new InvalidOperationException($"Uninitialized output '{output}'.");
            }
        }

        var indices = new int[_passes.Count];
        for (int i = 0; i < order.Count; i++)
        {
            indices[order[i]] = i;
            foreach (var use in _passes[order[i]].Uses) resources[use.Name].Last = i;
        }
        // Exported versions outlive all commands in the compiled graph.
        foreach (var output in outputs) resources[output].Last = order.Count;
        var slots = new TransientSlots(order.Count);
        var plans = new List<RenderPassPlan>(order.Count);
        var dependencies = new Dependencies(order.Count);
        List<Transition> barriers = [];
        for (int i = 0; i < order.Count; i++)
        {
            slots.BeginPass(i);
            var pass = _passes[order[i]];
            barriers.Clear();
            foreach (var use in pass.Uses)
            {
                var item = resources[use.Name];
                bool write = Writes(use.State);
                if (!write)
                {
                    if (item.Producer >= 0) dependencies.Add(indices[item.Producer]);
                    item.Read(i, use.State, dependencies);
                }
                if (item.Type != null && item.Slot < 0) slots.Assign(item, dependencies);
                if (item.State != use.State || write || use.State == ResourceState.ColorLoad)
                    barriers.Add(new(use.Name, item.State, use.State, item.Slot));
                item.State = use.State;
            }
            plans.Add(new(pass.Name, barriers.Count == 0 ? [] : Array.AsReadOnly(barriers.ToArray()))
            {
                Uses = Array.AsReadOnly(pass.Uses), Dependencies = dependencies.FinishPass(),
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
                    var resource = resources[read.Name];
                    int writer = resource.Producer;
                    if (writer < 0)
                    {
                        if (resource.State == ResourceState.Undefined)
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
