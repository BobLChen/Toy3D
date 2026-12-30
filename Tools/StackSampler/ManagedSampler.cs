using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.EventPipe;
using Microsoft.Diagnostics.Tracing.Parsers;

namespace Toy3D.Diagnostics;

/// <summary>A short, opt-in EventPipe capture of this process only. No raw traces or symbol downloads.</summary>
public static class ManagedSampler
{
    private static int _active;
    private const int MaxCache = 65536;
    [DllImport("kernel32.dll")] private static extern int GetCurrentThreadId();
    private static int ThreadId() => OperatingSystem.IsWindows() ? GetCurrentThreadId() : 0;

    public static Task<StackProfile> CaptureAsync(TimeSpan duration, CancellationToken cancellation = default)
    {
        if (duration.TotalSeconds is < 0.25 or > 10) throw new ArgumentOutOfRangeException(nameof(duration));
        cancellation.ThrowIfCancellationRequested();
        int caller = ThreadId();
        if (Interlocked.CompareExchange(ref _active, 1, 0) != 0)
            throw new InvalidOperationException("A managed stack capture is already active.");
        return Task.Factory.StartNew(() =>
        {
            try { return Record(caller, duration, cancellation); }
            finally { Volatile.Write(ref _active, 0); }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private static StackProfile Record(int caller, TimeSpan duration, CancellationToken cancellation)
    {
        var client = new DiagnosticsClient(Environment.ProcessId);
        var result = new StackProfile(caller);
        int sampler = ThreadId();
        const ClrTraceEventParser.Keywords flags = ClrTraceEventParser.Keywords.GC |
            ClrTraceEventParser.Keywords.Jit | ClrTraceEventParser.Keywords.Loader | ClrTraceEventParser.Keywords.NGen;
        EventPipeProvider[] providers =
        [
            new(ClrTraceEventParser.ProviderName, EventLevel.Verbose, (long)flags),
            new(SampleProfilerTraceEventParser.ProviderName, EventLevel.Informational),
        ];
        cancellation.ThrowIfCancellationRequested();
        using var session = client.StartEventPipeSession(providers, requestRundown: false, circularBufferMB: 16);
        using var source = TraceLog.CreateFromEventPipeSession(session, TraceLog.EventPipeRundownConfiguration.Enable(client));
        var parser = new SampleProfilerTraceEventParser(source);
        var cache = new Dictionary<(int Thread, CallStackIndex Stack), StackNode>();
        var names = new Dictionary<CodeAddressIndex, string>();
        var threads = new Dictionary<int, StackNode>();
        var path = new string[StackProfile.MaxDepth];
        var start = DateTime.Now;
        parser.ThreadSample += sample =>
        {
            if (sample.Type != ClrThreadSampleType.Error)
                Add(sample, sample.Type == ClrThreadSampleType.Managed ? StackMetric.Managed : StackMetric.External, 1);
        };
        source.Clr.GCAllocationTick += tick =>
        {
            long bytes = tick.AllocationAmount64 > 0 ? tick.AllocationAmount64 : tick.AllocationAmount;
            if (bytes > 0) Add(tick, StackMetric.AllocatedBytes, bytes);
        };

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var timer = Stopwatch.StartNew();
        var stopper = Task.Run(async () =>
        {
            try { await Task.Delay(duration, stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            timer.Stop();
            session.Stop();
        });
        try { source.Process(); }
        finally
        {
            stop.Cancel();
            stopper.GetAwaiter().GetResult();
        }
        cancellation.ThrowIfCancellationRequested();
        result.Duration = timer.Elapsed;
        result.LostEvents = source.EventsLost;
        return result;

        void Add(TraceEvent e, StackMetric metric, long amount)
        {
            int tid = e.ThreadID;
            if (tid == sampler || e.TimeStamp < start) return;
            var stack = e.CallStack();
            if (stack == null) { result.NoStack++; return; }
            var key = (tid, stack.CallStackIndex);
            if (!cache.TryGetValue(key, out var leaf))
            {
                if (!threads.TryGetValue(tid, out var parent))
                {
                    parent = result.Insert(result.Root, $"Thread {tid}", tid);
                    if (parent == null) { result.Dropped++; return; }
                    threads.Add(tid, parent);
                }
                int length = 0;
                for (; stack != null && length < path.Length; stack = stack.Caller)
                {
                    var address = stack.CodeAddress;
                    if (!names.TryGetValue(address.CodeAddressIndex, out var name))
                    {
                        name = address.FullMethodName;
                        if (string.IsNullOrEmpty(name)) name = "[unresolved]";
                        if (name.Length > 320) name = name[..319] + "…";
                        if (names.Count < MaxCache) names.Add(address.CodeAddressIndex, name);
                    }
                    path[length++] = name;
                }
                if (stack != null)
                {
                    result.Truncated++;
                    parent = result.Insert(parent, "[truncated]", tid);
                }
                for (int i = length - 1; i >= 0 && parent != null; --i) parent = result.Insert(parent, path[i], tid);
                if (parent == null) { result.Dropped++; return; }
                leaf = parent;
                if (cache.Count < MaxCache) cache.Add(key, leaf);
            }
            leaf.Record(metric, amount);
        }
    }
}
