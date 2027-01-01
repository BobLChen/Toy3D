using System.Diagnostics;
using System.Text.Json;
using Toy3D.Diagnostics;
using static Tests;

internal static class StackCases
{
    public static void Run()
    {
        Exercise(2, 8);
        Exercise(400, 1024);
        Limits();
    }

    private static void Limits()
    {
        var profile = new StackProfile(7);
        var thread = profile.Insert(profile.Root, "Thread 7", 7)!;
        var leaf = profile.Insert(thread, "[truncated]", 7)!;
        for (int i = 0; i < StackProfile.MaxDepth; i++) leaf = profile.Insert(leaf, "recursive", 7)!;
        for (int i = 0; i < 256; i++) profile.Record(leaf, StackMetric.Managed, 1);
        Check(profile.Truncated == 256);
        for (int i = profile.Nodes.Count; i < StackProfile.MaxNodes; i++)
            profile.Insert(thread, $"Other {i}", 7);
        Check(profile.Insert(thread, "Full", 7) == null);
        Check(profile.Insert(profile.Root, thread.Name, 7) == thread);
        profile.Record(thread, StackMetric.External, 17);
        profile.Complete();
        profile.Complete();
        Check(profile.Nodes.Count == StackProfile.MaxNodes && profile.Root.Total(StackMetric.Managed) == 256);
        Check(profile.Root.Total(StackMetric.External) == 17 && profile.Truncated == 256);
        Reject<InvalidOperationException>(() => profile.Record(leaf, StackMetric.Managed, 1));
        Reject<InvalidOperationException>(() => profile.Insert(thread, "After", 7));
        Reject<NotSupportedException>(() => ((IList<StackNode>)profile.Nodes).RemoveAt(0));
    }

    private static void Exercise(int threads, int hits)
    {
        const int depth = StackProfile.MaxDepth;
        var calls = Enumerable.Range(0, depth).Select(i => $"Frame {i}").ToArray();
        var leaves = new (StackNode Left, StackNode Right)[threads];
        long baseline = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        var profile = new StackProfile(1);
        for (int t = 0; t < threads; t++)
        {
            var parent = profile.Insert(profile.Root, $"Thread {t + 1}", t + 1)!;
            for (int level = 0; level < depth - 3; level++) parent = profile.Insert(parent, calls[level], t + 1)!;
            profile.Record(parent, StackMetric.Managed, 1);
            var left = profile.Insert(parent, "Branch \"一\"", t + 1)!;
            var right = profile.Insert(parent, "Branch\\B", t + 1)!;
            Check(profile.Insert(parent, right.Name, t + 1) == right);
            leaves[t] = (left, right);
        }
        long created = Stopwatch.GetTimestamp();
        long built = GC.GetAllocatedBytesForCurrentThread() - baseline;
        for (int t = 0; t < threads; t++)
        {
            var (left, right) = leaves[t];
            for (int i = 0; i < hits; i++)
            {
                profile.Record(left, StackMetric.Managed, 1);
                profile.Record(right, StackMetric.External, 1);
                profile.Record(right, StackMetric.AllocatedBytes, 1L << 32);
            }
        }
        profile.Complete();
        long end = Stopwatch.GetTimestamp();
        long recorded = GC.GetAllocatedBytesForCurrentThread() - built - baseline;
        long beforeExport = GC.GetAllocatedBytesForCurrentThread();
        byte[] data = profile.Export();
        long exported = GC.GetAllocatedBytesForCurrentThread() - beforeExport;
        using var sink = new CompareStream(data);
        long beforeStream = GC.GetAllocatedBytesForCurrentThread();
        profile.Export(sink);
        long streamed = GC.GetAllocatedBytesForCurrentThread() - beforeStream;
        Check(sink.Position == data.Length && sink.CanWrite && sink.LargestWrite <= 65536);
        Console.WriteLine($"[Stacks] {profile.Nodes.Count} nodes, build {Stopwatch.GetElapsedTime(start, created).TotalMilliseconds:F2} ms / {built} B, " +
            $"{threads * hits * 3} events {Stopwatch.GetElapsedTime(created, end).TotalMilliseconds:F2} ms / {recorded} B, " +
            $"export {data.Length} B / allocated {exported} B");
        Console.WriteLine($"[Stream] largest write {sink.LargestWrite} B / allocated {streamed} B");
        Check(profile.Nodes.Count == threads * depth + 1 && profile.Root.Children.Count == threads);
        Check(profile.Root.Total(StackMetric.Managed) == threads * (hits + 1));
        Check(profile.Root.Total(StackMetric.External) == threads * hits);
        Check(profile.Root.Total(StackMetric.AllocatedBytes) == (long)threads * hits << 32);
        foreach (var thread in profile.Root.Children)
        {
            Check(thread.Total(StackMetric.Managed) == hits + 1 && thread.Self(StackMetric.Managed) == 0);
            Check(thread.Total(StackMetric.External) == hits);
            Check(thread.Total(StackMetric.AllocatedBytes) == (long)hits << 32);
        }
        foreach (var (left, right) in leaves)
        {
            Check(left.Self(StackMetric.Managed) == hits && right.Self(StackMetric.Managed) == 0);
            Check(left.Parent!.Self(StackMetric.Managed) == 1 && left.Parent.Children.SequenceEqual([left, right]));
            Check(left.Parent.Total(StackMetric.AllocatedBytes) == (long)hits << 32);
        }
        if (threads == 2)
        {
            var legacy = JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = 1, seconds = profile.Duration.TotalSeconds, initiatingThread = profile.InitiatingThread,
                lostEvents = profile.LostEvents, noStack = profile.NoStack, truncated = profile.Truncated, dropped = profile.Dropped,
                nodes = profile.Nodes.Select(n => new
                {
                    id = n.Id, parent = n.Parent?.Id, thread = n.ThreadId, function = n.Name,
                    managed = n.Total(StackMetric.Managed), external = n.Total(StackMetric.External),
                    allocatedBytes = n.Total(StackMetric.AllocatedBytes), selfManaged = n.Self(StackMetric.Managed),
                    selfExternal = n.Self(StackMetric.External), selfAllocatedBytes = n.Self(StackMetric.AllocatedBytes),
                }),
            });
            Check(data.AsSpan().SequenceEqual(legacy));
            using var json = JsonDocument.Parse(data);
            var nodes = json.RootElement.GetProperty("nodes");
            Check(json.RootElement.GetProperty("version").GetInt32() == 1);
            foreach (var n in profile.Nodes)
            {
                var row = nodes[n.Id];
                Check(row.GetProperty("id").GetInt32() == n.Id && row.GetProperty("function").GetString() == n.Name);
                Check(row.GetProperty("thread").GetInt32() == n.ThreadId);
                Check(row.GetProperty("selfAllocatedBytes").GetInt64() == n.Self(StackMetric.AllocatedBytes));
                Check(row.GetProperty("managed").GetInt64() == n.Total(StackMetric.Managed));
            }
        }
    }

    private sealed class CompareStream(byte[] expected) : Stream
    {
        private int _position;
        private bool _closed;
        public int LargestWrite { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => !_closed;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Check(expected.AsSpan(_position, buffer.Length).SequenceEqual(buffer));
            _position += buffer.Length;
            LargestWrite = Math.Max(LargestWrite, buffer.Length);
        }

        protected override void Dispose(bool disposing)
        {
            _closed = true;
            base.Dispose(disposing);
        }
    }
}
