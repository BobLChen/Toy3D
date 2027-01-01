using System.Diagnostics;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using static Tests;

internal static class CacheCases
{
    public static void Run()
    {
        Measure("Asset LRU and batch eviction", Budget);
        Measure("Resident resource identity across catalog reloads", Resident);
        Measure("Isolated cancellation and revision replacement", () => Concurrent().GetAwaiter().GetResult());
        Measure("Resource disposal outside the cache lock", Disposal);
        Measure("Dependency cycles across loaders and workers", Dependencies);
        Measure("Async waiters on a synchronous asset load", Joined);
        Measure("Abandoned loads, failed generations and accounting", () => Recovery().GetAwaiter().GetResult());
    }

    private static void Resident()
    {
        using var temp = new TestDirectory();
        var project = ProjectPaths.Create(temp.Root, "Resident");
        File.WriteAllText(Path.Combine(project.Sources, "a.bin"), "original");
        File.WriteAllText(Path.Combine(project.Sources, "b.bin"), "original");
        File.WriteAllText(Path.Combine(project.Sources, "c.bin"), "modified");
        var catalog = new ProjectBuilder(project).Build().Catalog;
        var a = catalog["a.bin"];
        var b = catalog["b.bin"];
        var c = catalog["c.bin"];
        Check(a.Id != b.Id && a.Blob == b.Blob && a.Blob != c.Blob);
        using var assets = new AssetManager(project);
        using var first = assets.Acquire(a.Id);
        using var alias = assets.Acquire(b.Id);
        Check(first.Value != alias.Value && first.Value.SequenceEqual(alias.Value));
        using var alternate = assets.Acquire(a.Id, static bytes => (new Item(), 4L));
        Check(assets.ResidentCount == 3 && assets.ResidentBytes == 20);
        Read(1024);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        Read(100000);
        long end = Stopwatch.GetTimestamp();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Resident] 100000 leases in {Stopwatch.GetElapsedTime(start, end).TotalMilliseconds:F2} ms, {allocated} B");
        Check(allocated <= 100000 * 32); // One lease per hit, no formatted revision or loader closure.
        assets.Reload();
        using (var same = assets.AcquireAsync(a.Id).GetAwaiter().GetResult()) Check(same.Value == first.Value);
        // An updated catalog may retain the source revision but point at a repaired blob.
        var changed = new AssetManifest(1, [a with { Blob = c.Blob }, b with { Path = "renamed.bin" }]);
        ProjectPaths.WriteAtomic(project.Manifest, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(changed, ProjectPaths.Json));
        assets.Reload();
        using var current = assets.Acquire(a.Id);
        using var unchanged = assets.Acquire(b.Id);
        Check(current.Value.AsSpan().SequenceEqual("modified"u8) && first.Value.AsSpan().SequenceEqual("original"u8));
        Check(unchanged.Value == alias.Value && assets.ResidentCount == 2 && assets.ResidentBytes == 28);
        var retired = alternate.Value;
        Check(!retired.Disposed);
        alternate.Dispose();
        first.Dispose();
        Check(retired.Disposed && assets.ResidentBytes == 16);

        void Read(int count)
        {
            for (int i = 0; i < count; i++)
            {
                using var lease = assets.Acquire(a.Id);
                if (lease.Value != first.Value) throw new InvalidOperationException("Resident cache miss.");
            }
        }
    }

    private static void Budget()
    {
        using var cache = new ResourceCache(3);
        static (Item, long) Create() => (new(), 1);
        Item first, second;
        using (var one = cache.Acquire("one", Create)) first = one.Value;
        using (var two = cache.Acquire("two", Create)) second = two.Value;
        using var pinned = cache.Acquire("pinned", Create);
        using (var again = cache.Acquire("one", Create)) Check(again.Value == first);
        using var last = cache.Acquire("last", Create);
        Check(second.Disposed && !first.Disposed && !pinned.Value.Disposed);
        cache.Invalidate("o");
        Check(first.Disposed && cache.ResidentBytes == 2);
        using var zero = new ResourceCache();
        using (zero.Acquire("empty", static () => (new object(), 0L))) Check(zero.Count == 1);
        Check(zero.Count == 0);

        const int count = 12000;
        using var batch = new ResourceCache(count);
        var items = new Item[count];
        for (int i = 0; i < count; i++)
        {
            using var lease = batch.Acquire(i.ToString(), Create);
            items[i] = lease.Value;
        }
        Check(batch.ResidentBytes == count && batch.Count == count);
        long start = Stopwatch.GetTimestamp();
        using var big = batch.Acquire("large", static () => (new Item(), (long)count));
        double trim = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Check(batch.Count == 1 && batch.ResidentBytes == count && items.All(i => i.Disposed));
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 100000; i++)
        {
            using var lease = batch.Acquire("large", Create);
            if (lease.Value != big.Value) throw new InvalidOperationException("Duplicate load on a cache hit.");
        }
        double hits = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Console.WriteLine($"[cache] Evict {count}: {trim:F2} ms, 100000 hits: {hits:F2} ms, {allocated} B");
    }

    private static async Task Concurrent()
    {
        using var cache = new ResourceCache();
        using var cancel = new CancellationTokenSource();
        using var gate = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var item = new Item();
        (Item, long) Load()
        {
            Interlocked.Increment(ref calls);
            started.TrySetResult();
            if (!gate.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return (item, 16);
        }
        var first = cache.AcquireAsync("same", Load, cancel.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var peers = Enumerable.Range(0, 128).Select(_ => cache.AcquireAsync("same", Load)).ToArray();
        try
        {
            cancel.Cancel();
            try
            {
                using var unexpected = await first.WaitAsync(TimeSpan.FromSeconds(2));
                throw new InvalidOperationException("A canceled caller received a lease.");
            }
            catch (OperationCanceledException error) { Check(error.CancellationToken == cancel.Token); }
            cache.Invalidate("same");
            using var replacement = cache.Acquire("same", static () => (new Item(), 32L));
            gate.Set();
            var leases = await Task.WhenAll(peers).WaitAsync(TimeSpan.FromSeconds(5));
            Check(calls == 1 && !item.Disposed && leases.All(l => l.Value == item));
            Check(cache.Count == 1 && cache.ResidentBytes == 48);
            foreach (var lease in leases) lease.Dispose();
            Check(item.Disposed && !replacement.Value.Disposed && cache.ResidentBytes == 32);
        }
        finally { gate.Set(); }
    }

    private static async Task Recovery()
    {
        using var cache = new ResourceCache(long.MaxValue);
        using var cancel = new CancellationTokenSource();
        using var gate = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = cache.AcquireAsync("cancel", () =>
        {
            entered.SetResult();
            if (!gate.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return (new Callback(disposed.SetResult), 64L);
        }, cancel.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancel.Cancel();
            try
            {
                using var unexpected = await request.WaitAsync(TimeSpan.FromSeconds(2));
                throw new InvalidOperationException("Canceled decode retained a lease.");
            }
            catch (OperationCanceledException) { Check(request.IsCanceled); }
        }
        finally { gate.Set(); }
        await disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(cache.Count == 0 && cache.ResidentBytes == 0);

        gate.Reset();
        entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var failed = cache.AcquireAsync<Item>("retry", () =>
        {
            entered.SetResult();
            if (!gate.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            throw new IOException("Retired revision");
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var shared = cache.AcquireAsync("retry", static () => (new Item(), 10L));
        cache.Invalidate("retry");
        using var replacement = cache.Acquire("retry", static () => (new Item(), 20L));
        gate.Set();
        foreach (var pending in new[] { failed, shared })
        {
            try
            {
                using var unexpected = await pending.WaitAsync(TimeSpan.FromSeconds(5));
                throw new InvalidOperationException("Lost the original loader failure.");
            }
            catch (IOException error) { Check(error.Message == "Retired revision"); }
        }
        using (var again = cache.Acquire("retry", static () => (new Item(), 1L)))
            Check(again.Value == replacement.Value && cache.ResidentBytes == 20);

        var extra = new Item();
        Reject<OverflowException>(() => cache.Acquire("overflow", () => (extra, long.MaxValue)));
        Check(extra.Disposed && cache.ResidentBytes == 20 && cache.Count == 1);
        Reject<InvalidOperationException>(() => cache.Acquire("cycle", () =>
        {
            using var nested = cache.Acquire("cycle", static () => (new Item(), 0L));
            return (new Item(), 0L);
        }));
        Check(cache.Count == 1);
        cache.Dispose();
        Parallel.For(0, 128, _ => replacement.Dispose());
        Check(cache.ResidentBytes == 0);
    }

    private sealed class Callback(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }

    private static void Joined()
    {
        using var cache = new ResourceCache();
        foreach (bool fail in new[] { false, true })
        {
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var expected = new IOException("Synchronous decode failed.");
            var owner = Task.Run(() => cache.Acquire("join", () =>
            {
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
                if (fail) throw expected;
                return (new Item(), 23L);
            }));
            Check(entered.Wait(TimeSpan.FromSeconds(5)));
            var peers = new Task<AssetLease<Item>>[64];
            try
            {
                for (int i = 0; i < peers.Length; i++)
                    peers[i] = cache.AcquireAsync<Item>("join", () => throw new InvalidOperationException());
                Check(peers.All(task => !task.IsCompleted));
            }
            finally { release.Set(); }
            Item? item = null;
            foreach (var pending in peers.Append(owner))
            {
                try
                {
                    using var lease = pending.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                    item ??= lease.Value;
                    Check(!fail && lease.Value == item && cache.ResidentBytes == 23);
                }
                catch (IOException error) { Check(fail && error == expected); }
            }
            Check((fail || item!.Disposed) && cache.Count == 0 && cache.ResidentBytes == 0);
        }
    }

    private static void Dependencies()
    {
        using var cache = new ResourceCache();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        static (Item, long) Create() => (new(), 3);
        int calls = 0;
        (Item, long) Nested(int depth)
        {
            Interlocked.Increment(ref calls);
            using var next = cache.AcquireAsync("load" + ((depth + 1) % 3),
                () => Nested(depth + 1), timeout.Token).GetAwaiter().GetResult();
            return Create();
        }
        Reject<InvalidOperationException>(() => cache.Acquire("load0", () => Nested(0)));
        Check(calls == 3 && cache.Count == 0 && cache.ResidentBytes == 0);

        // The roots start independently, so walking only the async caller chain misses the cycle.
        using var rendezvous = new Barrier(2);
        Task<AssetLease<Item>> Root(string key, string other) => cache.AcquireAsync(key, () =>
        {
            rendezvous.SignalAndWait(timeout.Token);
            using var nested = cache.AcquireAsync(other, Create, timeout.Token).GetAwaiter().GetResult();
            return Create();
        });
        var a = Root("a", "b");
        var b = Root("b", "a");
        foreach (var pending in new[] { a, b })
            Reject<InvalidOperationException>(() => pending.WaitAsync(timeout.Token).GetAwaiter().GetResult());
        Check(cache.Count == 0 && cache.ResidentBytes == 0);

        Reject<InvalidOperationException>(() => cache.Acquire("hop", () =>
        {
            using var nested = Task.Run(() => cache.Acquire("hop", Create)).WaitAsync(timeout.Token).GetAwaiter().GetResult();
            return Create();
        }));

        using var retry = cache.Acquire("a", () =>
        {
            using var first = cache.AcquireAsync("b", Create).GetAwaiter().GetResult();
            using var second = cache.Acquire("b", Create);
            Check(first.Value == second.Value);
            return Create();
        });
        Check(cache.Count == 1 && cache.ResidentBytes == 3 && !retry.Value.Disposed);
    }

    private static void Disposal()
    {
        using var cache = new ResourceCache(12);
        using (cache.Acquire("check", () => (new Callback(() =>
        {
            var read = Task.Run(() => cache.Count);
            Check(read.Wait(TimeSpan.FromSeconds(3)));
        }), 4L))) { }
        cache.Invalidate("check");
        int disposed = 0;
        for (int i = 0; i < 3; i++)
        {
            using var lease = cache.Acquire("bad" + i, () => (new Callback(() =>
            {
                disposed++;
                throw new IOException("Cleanup failed.");
            }), 4L));
        }
        Reject<AggregateException>(() => cache.Invalidate("bad"));
        Check(disposed == 3 && cache.Count == 0 && cache.ResidentBytes == 0);
    }
}
