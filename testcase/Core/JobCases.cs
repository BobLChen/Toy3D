using System.Diagnostics;
using Toy3D.Core;
using static Verify;

internal static class JobCases
{
    public static void Run()
    {
        using var host = new EngineHost();
        host.Start();
        int owner = Environment.CurrentManagedThreadId;
        int ran = 0, inline = 0;
        Action<CancellationToken> job = token =>
        {
            if (token != host.Stopping) throw new InvalidOperationException("Unexpected shutdown token.");
            if (Environment.CurrentManagedThreadId == owner) Interlocked.Increment(ref inline);
            Interlocked.Increment(ref ran);
        };

        Batch(256);
        Batch(8192);
        Check(ran == (256 + 8192) * 2);
        Check(inline == 0);

        var flow = new AsyncLocal<string?> { Value = "caller" };
        var first = new TaskCompletionSource();
        var second = new TaskCompletionSource();
        Task[] inputs = [first.Task, second.Task];
        string? observed = null;
        var fanIn = host.Schedule(_ => observed = flow.Value, inputs);
        inputs[0] = Task.CompletedTask;
        flow.Value = "changed";
        second.SetResult();
        Check(!fanIn.IsCompleted && observed == null);
        first.SetResult();
        fanIn.GetAwaiter().GetResult();
        Check(observed == "caller");
        flow.Value = null;

        Throws<ArgumentNullException>(() => host.Schedule(null!));
        Throws<ArgumentNullException>(() => host.Schedule(job, null!));
        Throws<ArgumentException>(() => host.Schedule(job, [null!]));
        Throws<ArgumentException>(() => host.Schedule(job, Task.CompletedTask, null!));
        var failed = new InvalidOperationException("prerequisite failed");
        var failedJob = host.Schedule(job, Task.FromException(failed));
        Check(Throws<InvalidOperationException>(() => failedJob.GetAwaiter().GetResult()) == failed);
        var cancelled = host.Schedule(job, Task.FromCanceled(new CancellationToken(true)));
        Throws<OperationCanceledException>(() => cancelled.GetAwaiter().GetResult());
        Check(cancelled.IsCanceled);

        var pending = new TaskCompletionSource();
        var abandoned = host.Schedule(job, pending.Task);
        host.Dispose();
        Throws<OperationCanceledException>(() => abandoned.GetAwaiter().GetResult());
        pending.SetResult();
        Check(abandoned.IsCanceled && host.Schedule(job).IsCanceled);
        Check(ran == (256 + 8192) * 2);

        void Batch(int count)
        {
            var gate = new TaskCompletionSource();
            var waiting = new Task[count];
            var ready = new Task[count];
            long total = GC.GetTotalAllocatedBytes(true);
            long start = Stopwatch.GetTimestamp();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < count; i++) waiting[i] = host.Schedule(job, gate.Task);
            long blocked = GC.GetAllocatedBytesForCurrentThread() - before;
            before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < count; i++) ready[i] = host.Schedule(job);
            long direct = GC.GetAllocatedBytesForCurrentThread() - before;
            Task.WhenAll(ready).GetAwaiter().GetResult();
            Check(waiting.All(t => !t.IsCompleted));
            gate.SetResult();
            Task.WhenAll(waiting).GetAwaiter().GetResult();
            long end = Stopwatch.GetTimestamp();
            total = GC.GetTotalAllocatedBytes(true) - total;
            Console.WriteLine($"[Jobs] {count} ready + {count} gated, {direct} B + {blocked} B on caller, " +
                $"{total} B total, {Stopwatch.GetElapsedTime(start, end).TotalMilliseconds:F2} ms, {inline} on owner");
        }
    }
}
