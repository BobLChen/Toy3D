using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Toy3D.Diagnostics;
using static Tests;

if (args is not ([] or ["--stacks"] or ["--runtime"]))
    throw new ArgumentException("Expected no arguments, --stacks or --runtime.");
if (args is [] or ["--runtime"]) Measure("Local probes and runtime event protocol", RuntimeCases.Run);
if (args is ["--runtime"]) return;
Measure("Managed stack aggregation and export", StackCases.Run);
if (args is ["--stacks"]) return;

Measure("In-process EventPipe sampling and allocation stacks", () =>
{
    Reject<ArgumentOutOfRangeException>(() => ManagedSampler.CaptureAsync(TimeSpan.Zero));
    Reject<ArgumentOutOfRangeException>(() => ManagedSampler.CaptureAsync(TimeSpan.FromMinutes(5)));
    using var cancel = new CancellationTokenSource();
    cancel.Cancel();
    Reject<OperationCanceledException>(() => ManagedSampler.CaptureAsync(TimeSpan.FromSeconds(1), cancel.Token));
    using (var during = new CancellationTokenSource(TimeSpan.FromMilliseconds(450)))
    {
        var stopped = ManagedSampler.CaptureAsync(TimeSpan.FromSeconds(6), during.Token);
        Reject<OperationCanceledException>(() => stopped.WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult());
    }
    for (int i = 0; i < 2; i++)
    {
        Exercise.Work();
        var capture = ManagedSampler.CaptureAsync(TimeSpan.FromSeconds(1.2));
        Reject<InvalidOperationException>(() => ManagedSampler.CaptureAsync(TimeSpan.FromSeconds(1)));
        long start = Stopwatch.GetTimestamp();
        int count = 0;
        while (!capture.IsCompleted && Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(10))
        {
            Exercise.Work();
            if (++count % 20 == 0) Thread.Sleep(1);
        }
        var profile = capture.WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
        long Bytes(StackNode n) => n.Total(StackMetric.AllocatedBytes);
        long Samples(StackNode n) => n.Total(StackMetric.Managed);
        var root = profile.Root;
        Console.WriteLine($"[Sample] {profile.Duration.TotalMilliseconds:F0} ms / {count} calls, {profile.Nodes.Count} nodes, " +
            $"{Samples(root)} managed, {root.Total(StackMetric.External)} external, {Bytes(root)} B allocated, " +
            $"{profile.NoStack} no stack, {profile.LostEvents} lost, {profile.Dropped} dropped");
        foreach (var n in profile.Nodes.Where(n => n.ThreadId == profile.InitiatingThread && n.Level > 1)
            .OrderByDescending(n => n.Self(StackMetric.Managed) + n.Self(StackMetric.AllocatedBytes)).Take(8))
            Console.WriteLine($"[Frame] {n.Self(StackMetric.Managed)} / {n.Self(StackMetric.AllocatedBytes)} B · {n.Name}");
        Check(Samples(root) > 0 && Bytes(root) > 0 && profile.Dropped == 0);
        Check(profile.Nodes.Any(n => n.Name.Contains("Exercise.HotLoop") && Samples(n) > 0));
        Check(profile.Nodes.Any(n => n.Name.Contains("Exercise.Reserve") && Bytes(n) > 0));
        foreach (var n in profile.Nodes)
        {
            Check(profile.Nodes[n.Id] == n && n.Level <= StackProfile.MaxDepth + 2);
            foreach (var c in n.Children) Check(c.Parent == n && c.Level == n.Level + 1);
            foreach (var metric in Enum.GetValues<StackMetric>())
                Check(n.Total(metric) == n.Self(metric) + n.Children.Sum(c => c.Total(metric)));
        }
        using var data = JsonDocument.Parse(profile.Export());
        var nodes = data.RootElement.GetProperty("nodes");
        Check(nodes.GetArrayLength() == profile.Nodes.Count);
        Check(nodes[0].GetProperty("allocatedBytes").GetInt64() == Bytes(root));
        foreach (var n in profile.Nodes.Skip(1))
            Check(nodes[n.Id].GetProperty("parent").GetInt32() == n.Parent!.Id);
    }
});

internal static class Exercise
{
    private static double _sum;
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Work()
    {
        _sum += HotLoop();
        var buffer = Reserve();
        GC.KeepAlive(buffer);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static double HotLoop()
    {
        double value = 1;
        for (int j = 0; j < 30000; ++j) value = Math.Sqrt(value + j);
        return value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static byte[] Reserve() => new byte[12288];
}
