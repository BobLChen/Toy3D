using System.Diagnostics;
using Toy3D.Rendering;
using State = Toy3D.Rendering.ResourceState;
using static Tests;

internal static class GraphCases
{
    internal static void Run()
    {
        CompareFirstFit();
        SharedInputs();
        Pipeline();
        Wide(16, 64);
        Wide(2048, 4);
        var graph = new RenderGraph();
        graph.Temporary("Color", "HDR");
        graph.Add("Write", new ResourceUse("Color", State.Color));
        graph.Add("Reader A", new ResourceUse("Color", State.Sampled));
        graph.Add("Reader B", new ResourceUse("Color", State.Sampled));
        graph.Add("Readback", new ResourceUse("Color", State.TransferSource));
        graph.Add("Blend A", new ResourceUse("Color", State.ColorLoad));
        graph.Add("Blend B", new ResourceUse("Color", State.ColorLoad));
        graph.Add("Show", new ResourceUse("Color", State.Present));
        var plan = graph.Compile();
        Check(plan[1].Dependencies.SequenceEqual([0]) && plan[2].Dependencies.SequenceEqual([0]));
        Check(plan[3].Dependencies.Contains(1) && plan[3].Dependencies.Contains(2));
        Check(plan[4].Dependencies.Contains(3));
        Check(plan[5].Dependencies.Contains(4) && plan[5].Transitions.Count == 1);
        Check(plan[6].Dependencies.Contains(5));
        Check(plan[5].Transitions[0] == new Transition("Color", State.ColorLoad, State.ColorLoad, 0));

        graph = new RenderGraph();
        graph.Import("Imported", State.Sampled);
        graph.Add("View A", new ResourceUse("Imported", State.Sampled));
        graph.Add("View B", new ResourceUse("Imported", State.Sampled));
        graph.Add("Copy A", new ResourceUse("Imported", State.TransferSource));
        graph.Add("Copy B", new ResourceUse("Imported", State.TransferSource));
        graph.Add("View C", new ResourceUse("Imported", State.Sampled));
        plan = graph.Compile();
        Check(plan[2].Dependencies.SequenceEqual([0, 1]));
        Check(plan[3].Dependencies.SequenceEqual([2]) && plan[3].Transitions.Count == 0);
        Check(plan[4].Dependencies.SequenceEqual([2, 3]));
        Check(plan[4].Transitions.Single().Slot == -1);
    }

    private static void SharedInputs()
    {
        var graph = new RenderGraph();
        const int width = 1024;
        var targets = Enumerable.Range(0, width).Select(i => new ResourceUse($"target{i}", State.Color)).ToArray();
        foreach (var target in targets) graph.Temporary(target.Name, "RGBA");
        var reads = targets.Reverse().Select(t => t with { State = State.Sampled }).ToArray();
        foreach (int count in new[] { 2, 8, 9, width })
        {
            var repeated = reads[..count];
            repeated[^1] = repeated[0];
            Reject<ArgumentException>(() => graph.Add("Invalid", repeated));
        }
        graph.Add("Write", targets);
        graph.Add("Sample", reads);
        graph.Add("Read", reads);
        graph.Add("Copy", reads.Select(r => r with { State = State.TransferSource }).ToArray());
        graph.Temporary("Output", "RGBA");
        graph.Add("Compose", new ResourceUse("Output", State.Color));
        Array.Clear(targets);
        Array.Clear(reads);
        var first = graph.Compile();
        Check(first[1].Dependencies.SequenceEqual([0]) && first[2].Dependencies.SequenceEqual([0]));
        Check(first[3].Dependencies.SequenceEqual([0, 1, 2]) && first[4].Dependencies.SequenceEqual([3]));
        Check(first[1].Transitions.Count == width && first[2].Transitions.Count == 0);
        var parallel = new bool[16];
        Parallel.For(0, parallel.Length, i =>
        {
            var subset = (i & 1) == 0 ? graph.CompileFor("Output") : graph.Compile();
            parallel[i] = subset.Count == ((i & 1) == 0 ? 1 : 5) &&
                subset[^1].Transitions.Single().Slot == 0 &&
                (subset.Count == 1 ? subset[0].Dependencies.Count == 0 : subset[3].Dependencies.SequenceEqual([0, 1, 2]));
        });
        Check(parallel.All(ok => ok) && first[1].Transitions[0].Name == "target1023" &&
            first[3].Dependencies.SequenceEqual([0, 1, 2]));
    }

    private static void Pipeline()
    {
        const int count = 192, repeats = 128;
        var resources = Enumerable.Range(0, count).Select(i => $"Pass{i}").ToArray();
        var inputs = resources.Select((r, i) => new ResourceUse[]
        {
            new(i == 0 ? "external" : resources[i - 1], State.Sampled), new(r, State.Color),
        }).ToArray();
        Build();
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        int total = 0;
        for (int i = 0; i < repeats; ++i) total += Build();
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[graph] {count} passes recorded and compiled x{repeats}, {ms:F3} ms, {bytes} B");
        Check(total == repeats * count);

        int Build()
        {
            var graph = new RenderGraph();
            graph.Import("external", State.Sampled);
            for (int i = 0; i < count; i++)
            {
                graph.Temporary(resources[i], "HDR");
                graph.Add(resources[i], inputs[i]);
            }
            return graph.CompileFor(resources[^1]).Count;
        }
    }

    private static void CompareFirstFit()
    {
        const int count = 96;
        var rng = new Random(641);
        for (int trial = 0; trial < 32; trial++)
        {
            var graph = new RenderGraph();
            var types = new int[count];
            var readers = new List<int>[count];
            var last = new int[count];
            var input = new HashSet<int>[count];
            for (int i = 0; i < count; i++)
            {
                types[i] = rng.Next(1 + trial % 7);
                readers[i] = [];
                last[i] = i;
                input[i] = [];
                graph.Temporary(i.ToString(), types[i].ToString());
                int edges = rng.Next(8);
                for (int j = 0; j < edges && i > 0; j++)
                {
                    int previous = rng.Next(Math.Max(0, i - 16), i);
                    if (!input[i].Add(previous)) continue;
                    readers[previous].Add(i);
                    last[previous] = i;
                }
                graph.Add($"Pass {i}", [.. input[i].Select(r => new ResourceUse(r.ToString(), State.Sampled)),
                    new(i.ToString(), State.Color)]);
            }
            var plan = graph.Compile();
            var slots = new List<int>();
            for (int i = 0; i < count; i++)
            {
                int slot = slots.FindIndex(r => types[r] == types[i] && last[r] < i);
                var expected = input[i];
                if (slot < 0)
                {
                    slot = slots.Count;
                    slots.Add(i);
                }
                else
                {
                    int previous = slots[slot];
                    if (readers[previous].Count == 0) expected.Add(previous);
                    else expected.UnionWith(readers[previous]);
                    slots[slot] = i;
                }
                Check(plan[i].Transitions[^1].Slot == slot);
                Check(plan[i].Dependencies.SequenceEqual(expected.Order()));
            }
        }
    }

    private static void Wide(int width, int waves)
    {
        var graph = new RenderGraph();
        for (int wave = 0; wave < waves; wave++)
        {
            var resources = new ResourceUse[width];
            for (int i = 0; i < width; i++)
            {
                string name = $"{wave}/{i}";
                graph.Temporary(name, $"RGBA{i % 4}");
                graph.Add(name, new ResourceUse(name, State.Color));
                resources[i] = new(name, State.Sampled);
            }
            graph.Add($"Resolve {wave}", resources);
        }
        var plan = graph.Compile();
        // A generation collection can dominate one build of the wide graph.
        Span<double> times = stackalloc double[9];
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < times.Length; i++)
        {
            long start = Stopwatch.GetTimestamp();
            plan = graph.Compile();
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        long bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / times.Length;
        times.Sort();
        for (int wave = 0; wave < waves; wave++)
        {
            int offset = wave * (width + 1);
            for (int i = 0; i < width; i++)
            {
                var writer = plan[offset + i];
                Check(writer.Transitions[0].Slot == i);
                if (wave > 0) Check(writer.Dependencies.SequenceEqual([offset - 1]));
            }
            Check(plan[offset + width].Dependencies.Count == width);
        }
        Console.WriteLine($"[graph] {width} slots, {plan.Count} passes, median {times[times.Length / 2]:F3} ms, {bytes} B/build");
    }
}
