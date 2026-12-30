using System.Text.Json;

namespace Toy3D.Diagnostics;

public enum StackMetric { Managed, External, AllocatedBytes }

/// <summary>One calling context. Inclusive counters include all descendants. The tree is immutable after capture.</summary>
public sealed class StackNode
{
    private Dictionary<string, StackNode>? _children;
    private readonly long[] _inclusive = new long[3], _self = new long[3];

    public int Id { get; }
    public string Name { get; }
    public StackNode? Parent { get; }
    public int ThreadId { get; }
    public int Level { get; }
    public IReadOnlyCollection<StackNode> Children => _children == null ? Array.Empty<StackNode>() : _children.Values;
    public long Total(StackMetric metric) => _inclusive[(int)metric];
    public long Self(StackMetric metric) => _self[(int)metric];

    internal StackNode(int id, string name, StackNode? parent, int tid)
    {
        Id = id;
        Name = name;
        Parent = parent;
        ThreadId = tid;
        Level = parent == null ? 0 : parent.Level + 1;
    }

    internal StackNode? Find(string name) => _children?.GetValueOrDefault(name);
    internal void Add(StackNode child) => (_children ??= new(StringComparer.Ordinal)).Add(child.Name, child);

    internal void Record(StackMetric metric, long value)
    {
        _self[(int)metric] += value;
        for (var node = this; node != null; node = node.Parent) node._inclusive[(int)metric] += value;
    }
}

public sealed class StackProfile
{
    public const int MaxNodes = 65536, MaxDepth = 160;
    private readonly List<StackNode> _nodes = [new(0, "All threads", null, 0)];
    public IReadOnlyList<StackNode> Nodes => _nodes;
    public StackNode Root => _nodes[0];
    public int InitiatingThread { get; }
    public int LostEvents { get; internal set; }
    public int NoStack { get; internal set; }
    public int Truncated { get; internal set; }
    public int Dropped { get; internal set; }
    public TimeSpan Duration { get; internal set; }

    internal StackProfile(int thread) => InitiatingThread = thread;

    internal StackNode? Insert(StackNode parent, string name, int thread)
    {
        if (parent.Find(name) is { } previous) return previous;
        if (_nodes.Count == MaxNodes) return null;
        var node = new StackNode(_nodes.Count, name, parent, thread);
        parent.Add(node);
        _nodes.Add(node);
        return node;
    }

    /// <summary>Flat parent indices permit bounded decoding even for deeply nested stacks.</summary>
    public byte[] Export() => JsonSerializer.SerializeToUtf8Bytes(new
    {
        version = 1, seconds = Duration.TotalSeconds, initiatingThread = InitiatingThread,
        lostEvents = LostEvents, noStack = NoStack, truncated = Truncated, dropped = Dropped,
        nodes = _nodes.Select(n => new
        {
            id = n.Id, parent = n.Parent?.Id, thread = n.ThreadId, function = n.Name,
            managed = n.Total(StackMetric.Managed), external = n.Total(StackMetric.External),
            allocatedBytes = n.Total(StackMetric.AllocatedBytes), selfManaged = n.Self(StackMetric.Managed),
            selfExternal = n.Self(StackMetric.External), selfAllocatedBytes = n.Self(StackMetric.AllocatedBytes),
        }),
    });
}
