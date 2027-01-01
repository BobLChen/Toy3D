using System.Collections;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Toy3D.Diagnostics;

public enum StackMetric { Managed, External, AllocatedBytes }

/// <summary>One calling context. Inclusive counters include all descendants. The tree is immutable after capture.</summary>
public sealed class StackNode
{
    [InlineArray(3)]
    private struct Counters
    {
        private long _first;
    }

    // Most frames in a deep call chain lead to a single callee. Allocate a
    // name index only for actual branches and retain first-seen display order.
    private sealed class Branch(StackNode first) : IReadOnlyCollection<StackNode>
    {
        private Dictionary<string, StackNode>? _index;
        public int Count => _index?.Count ?? 1;
        public StackNode? Find(string name) => name == first.Name ? first : _index?.GetValueOrDefault(name);

        public void Add(StackNode child)
        {
            _index ??= new(StringComparer.Ordinal) { [first.Name] = first };
            _index.Add(child.Name, child);
        }

        public IEnumerator<StackNode> GetEnumerator()
        {
            if (_index == null) yield return first;
            else foreach (var child in _index.Values) yield return child;
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private Branch? _children;
    private Counters _inclusive, _self;

    public int Id { get; }
    public string Name { get; }
    public StackNode? Parent { get; }
    public int ThreadId { get; }
    public int Level { get; }
    public IReadOnlyCollection<StackNode> Children => _children == null ? Array.Empty<StackNode>() : _children;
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

    internal StackNode? Find(string name) => _children?.Find(name);

    internal void Add(StackNode child)
    {
        if (_children == null) _children = new Branch(child);
        else _children.Add(child);
    }

    internal void AddSelf(StackMetric metric, long value) => _self[(int)metric] += value;

    internal void Accumulate()
    {
        for (int i = 0; i <= (int)StackMetric.AllocatedBytes; i++)
        {
            _inclusive[i] += _self[i];
            if (Parent != null) Parent._inclusive[i] += _inclusive[i];
        }
    }
}

public sealed class StackProfile
{
    public const int MaxNodes = 65536, MaxDepth = 160;
    private readonly List<StackNode> _nodes = [new(0, "All threads", null, 0)];
    private bool _complete;
    public IReadOnlyList<StackNode> Nodes { get; }
    public StackNode Root => _nodes[0];
    public int InitiatingThread { get; }
    public int LostEvents { get; internal set; }
    public int NoStack { get; internal set; }
    /// <summary>Recorded events whose stacks exceeded the depth limit, including repeated samples.</summary>
    public int Truncated { get; private set; }
    public int Dropped { get; internal set; }
    public TimeSpan Duration { get; internal set; }

    internal StackProfile(int thread)
    {
        InitiatingThread = thread;
        Nodes = _nodes.AsReadOnly();
    }

    internal void Record(StackNode node, StackMetric metric, long value)
    {
        if (_complete) throw new InvalidOperationException("The stack capture is complete.");
        // Root, thread and at most MaxDepth frames. A truncation marker adds one more level.
        if (node.Level > MaxDepth + 1) Truncated++;
        node.AddSelf(metric, value);
    }

    internal void Complete()
    {
        if (_complete) return;
        // Parents are inserted before their children. One reverse pass propagates
        // all counters, independently of the number and depth of captured samples.
        for (int i = _nodes.Count - 1; i >= 0; i--) _nodes[i].Accumulate();
        _complete = true;
    }

    internal StackNode? Insert(StackNode parent, string name, int thread)
    {
        if (_complete) throw new InvalidOperationException("The stack capture is complete.");
        if (parent.Find(name) is { } previous) return previous;
        if (_nodes.Count == MaxNodes) return null;
        var node = new StackNode(_nodes.Count, name, parent, thread);
        parent.Add(node);
        _nodes.Add(node);
        return node;
    }

    /// <summary>Flat parent indices permit bounded decoding even for deeply nested stacks.</summary>
    public byte[] Export()
    {
        using var output = new MemoryStream();
        Export(output);
        return output.ToArray();
    }

    /// <summary>Write version 1 JSON incrementally, leaving the caller's stream open.</summary>
    public void Export(Stream destination)
    {
        using var writer = new Utf8JsonWriter(destination);
        writer.WriteStartObject();
        writer.WriteNumber("version"u8, 1);
        writer.WriteNumber("seconds"u8, Duration.TotalSeconds);
        writer.WriteNumber("initiatingThread"u8, InitiatingThread);
        writer.WriteNumber("lostEvents"u8, LostEvents);
        writer.WriteNumber("noStack"u8, NoStack);
        writer.WriteNumber("truncated"u8, Truncated);
        writer.WriteNumber("dropped"u8, Dropped);
        writer.WriteStartArray("nodes"u8);
        foreach (var n in _nodes)
        {
            writer.WriteStartObject();
            writer.WriteNumber("id"u8, n.Id);
            if (n.Parent == null) writer.WriteNull("parent"u8);
            else writer.WriteNumber("parent"u8, n.Parent.Id);
            writer.WriteNumber("thread"u8, n.ThreadId);
            writer.WriteString("function"u8, n.Name);
            writer.WriteNumber("managed"u8, n.Total(StackMetric.Managed));
            writer.WriteNumber("external"u8, n.Total(StackMetric.External));
            writer.WriteNumber("allocatedBytes"u8, n.Total(StackMetric.AllocatedBytes));
            writer.WriteNumber("selfManaged"u8, n.Self(StackMetric.Managed));
            writer.WriteNumber("selfExternal"u8, n.Self(StackMetric.External));
            writer.WriteNumber("selfAllocatedBytes"u8, n.Self(StackMetric.AllocatedBytes));
            writer.WriteEndObject();
            if (writer.BytesPending >= 16 * 1024) writer.Flush();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }
}
