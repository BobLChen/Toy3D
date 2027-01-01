using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing;
using RuntimeProfiling;
using static Tests;

internal static class RuntimeCases
{
    public static void Run()
    {
        using (var disabled = new ProfileSession())
        {
            Check(!disabled.Profiler.IsEnabled);
            using var ignored = disabled.Profiler.Begin("");
            Reject<InvalidOperationException>(() => new ProfileSession());
        }
        Local();
        Trace();
        DeviceTraffic();
        PipeTraffic();
        GcEvents();
    }

    private static void Local()
    {
        int markers = 0;
        using var session = new ProfileSession(_ => markers++);
        var profiler = session.Profiler;
        Check(profiler.IsEnabled);
        Reject<ArgumentException>(() => profiler.Begin("bad\nlabel"));
        Reject<ArgumentException>(() => profiler.Begin(new string('x', 257)));
        var device = new DeviceMemoryTracker(profiler);
        var frames = new FrameProfiler(profiler);
        const int count = 100000;
        // Run the entire workload once so tiered compilation and framework
        // initialization are outside the steady-state allocation check.
        Loop(count);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        Loop(count);
        long end = Stopwatch.GetTimestamp();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Runtime] {count} local frames, scopes and device pairs " +
            $"{Stopwatch.GetElapsedTime(start, end).TotalMilliseconds:F2} ms / {bytes} B");
        Check(bytes == 0);
        Check(frames.FrameId == count * 2 && markers == 4 * count);
        session.Dispose();
        Check(!profiler.IsEnabled);
        using var ignored = profiler.Begin("after close");

        void Loop(int iterations)
        {
            for (int i = 0; i < iterations; i++)
            {
                using (frames.MeasureEvents()) { }
                using (frames.MeasureUpdate()) { }
                using var frame = frames.BeginFrame();
                using var draw = profiler.Begin("Draw");
                device.Record(MemoryOperation.Allocate, 12, 4096, 2);
                if (device.Record(MemoryOperation.Free, 12) != (4096UL, 2)) throw new InvalidOperationException();
                device.ReportBudget(2, 4096, 8192);
                frames.ReportPresentation(1, 0);
            }
        }
    }

    private sealed record Sample(int Id, Guid Activity, Guid Parent, object?[] Fields);

    private sealed class Sink : EventListener
    {
        public readonly ConcurrentQueue<Sample> Events = new();

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "RuntimeProfiling") EnableEvents(source, EventLevel.Verbose);
        }

        protected override void OnEventWritten(EventWrittenEventArgs data)
        {
            if (data.EventSource.Name == "RuntimeProfiling")
                Events.Enqueue(new Sample(data.EventId, data.ActivityId, data.RelatedActivityId, data.Payload?.ToArray() ?? []));
        }
    }

    private const int PairCount = 8192;

    private static void DeviceTraffic()
    {
        using var sink = new Sink();
        EmitDevicePairs("managed listener");
        Check(sink.Events.Count(e => e.Id == ProfileProtocol.DeviceMemory) == 2 * (PairCount + 1));
    }

    private static void PipeTraffic()
    {
        var client = new DiagnosticsClient(Environment.ProcessId);
        using var pipe = client.StartEventPipeSession([new EventPipeProvider("RuntimeProfiling", EventLevel.Verbose)],
            requestRundown: false, circularBufferMB: 8);
        using var source = new EventPipeEventSource(pipe.EventStream);
        int events = 0;
        source.Dynamic.All += e =>
        {
            if (e.ProviderName == "RuntimeProfiling" && (int)e.ID == ProfileProtocol.DeviceMemory)
            {
                if (e.PayloadString(0) != (events % 2 == 0 ? "Allocate" : "Free"))
                    throw new InvalidDataException("Invalid device event payload.");
                events++;
            }
        };
        var read = Task.Run(source.Process);
        try { Check(EmitDevicePairs("EventPipe") == 0); }
        finally
        {
            pipe.Stop();
            read.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        }
        Check(events == 2 * (PairCount + 1) && source.EventsLost == 0);
    }

    private static long EmitDevicePairs(string mode)
    {
        using var session = new ProfileSession(collectGc: false);
        Check(session.Profiler.IsEnabled);
        var device = new DeviceMemoryTracker(session.Profiler);
        device.Record(MemoryOperation.Allocate, 0, 1024, 0);
        device.Record(MemoryOperation.Free, 0);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (uint i = 1; i <= PairCount; i++)
        {
            device.Record(MemoryOperation.Allocate, i, 1024, 0);
            device.Record(MemoryOperation.Free, i);
        }
        long end = Stopwatch.GetTimestamp();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Events] {2 * PairCount} device events, {mode} " +
            $"{Stopwatch.GetElapsedTime(start, end).TotalMilliseconds:F2} ms / {bytes} B");
        return bytes;
    }

    private static void GcEvents()
    {
        using var sink = new Sink();
        using var session = new ProfileSession();
        for (int i = 0; i < 64; i++) GC.KeepAlive(new byte[64 * 1024]);
        GC.Collect();
        Check(SpinWait.SpinUntil(() =>
            sink.Events.Any(e => e.Id == ProfileProtocol.AllocationSample && e.Fields is [long, long, long amount, string] && amount > 0) &&
            sink.Events.Any(e => e.Id == ProfileProtocol.RuntimeGc && e.Fields is [long, long, string]), TimeSpan.FromSeconds(4)));
        Check(!sink.Events.Any(e => e.Id == 0));
    }

    private static void Trace()
    {
        using var sink = new Sink();
        using var session = new ProfileSession(collectGc: false);
        var profiler = session.Profiler;
        Check(profiler.IsEnabled);
        var frames = new FrameProfiler(profiler);
        var device = new DeviceMemoryTracker(profiler);
        var initial = EventSource.CurrentThreadActivityId;
        using (frames.MeasureEvents()) { }
        using (frames.MeasureUpdate()) { }
        GC.Collect();
        const ulong id = 0xf123456789abcdef;
        const ulong size = (1UL << 34) + 33;
        const ulong handle = 0xdeadbeef12345678;
        using (frames.BeginFrame())
        {
            using var stage = profiler.Begin("场景 Render");
            device.Record(MemoryOperation.Allocate, id, size, 3, 9, handle);
            device.Record(MemoryOperation.Allocate, id, 99, 5);
            Check(device.Record(MemoryOperation.Free, id) == (size, 3));
            Check(device.Record(MemoryOperation.Free, id) == (0UL, -1));
            device.Record(MemoryOperation.Import, 23, 13);
            Check(device.Record(MemoryOperation.Unimport, 23) == (13UL, -1));
            device.Record(MemoryOperation.AllocationFailed, 0, size, 1);
            device.ReportBudget(3, 12345678901, 23456789012);
            frames.ReportPresentation(3, 0);
            frames.ReportPresentation(4, -1);
        }
        Check(EventSource.CurrentThreadActivityId == initial);
        const int workers = 8, loops = 64;
        Parallel.For(0, workers, worker =>
        {
            var parent = EventSource.CurrentThreadActivityId;
            for (int i = 0; i < loops; i++)
            {
                using var stage = profiler.Begin("Worker");
                ulong token = (ulong)(1000 + worker * loops + i);
                device.Record(MemoryOperation.Allocate, token, token * 2, worker);
                if (device.Record(MemoryOperation.Free, token) != (token * 2, worker))
                    throw new InvalidOperationException("Unpaired GPU allocation.");
            }
            if (EventSource.CurrentThreadActivityId != parent) throw new InvalidOperationException("Activity leaked.");
        });
        session.Dispose();
        var events = sink.Events.ToArray();
        Check(!events.Any(e => e.Id == 0));
        Check(events.First().Id == ProfileProtocol.Session && events.Last().Id == ProfileProtocol.CaptureFinished);
        Check(events.Last().Fields is [1L, long, 2L]);
        Check(events.Single(e => e.Id == ProfileProtocol.Frame).Fields is [1L, long, long]);
        Check(events.Single(e => e.Id == ProfileProtocol.Pump).Fields is [1L, long, long]);
        Check(events.Single(e => e.Id == ProfileProtocol.HeapAfterGc).Fields is [long, int, long, long, long, long]);
        Check(events.Single(e => e.Id == ProfileProtocol.HeapBudget).Fields is [3L, 12345678901L, 23456789012L]);
        var memory = events.Where(e => e.Id == ProfileProtocol.DeviceMemory).ToArray();
        Check(memory.Length == 7 + 2 * workers * loops);
        Check(memory[0].Fields is ["Allocate", id, size, 3, 9, handle, 1L]);
        Check(memory[2].Fields is ["Free", id, size, 3, 0, 0UL, 1L]);
        Check(memory[3].Fields is ["Free", id, 0UL, -1, 0, 0UL, 1L]);
        Check(memory[5].Fields is ["Unimport", 23UL, 13UL, -1, 0, 0UL, 1L]);
        Check(memory[6].Fields is ["AllocationFailed", 0UL, size, 1, 0, 0UL, 1L]);
        var stages = events.Where(e => e.Id == ProfileProtocol.StageStart).ToArray();
        var ends = events.Where(e => e.Id == ProfileProtocol.StageStop).ToDictionary(e => e.Activity);
        Check(stages.Length == workers * loops + 2 && ends.Count == stages.Length);
        Check(stages[1].Fields is ["场景 Render", 1L, "Name"] && stages[1].Parent == stages[0].Activity);
        foreach (var stage in stages)
            Check(ends[stage.Activity].Fields is [long, long elapsed, long allocated] && elapsed >= 0 && allocated >= 0);
    }
}
