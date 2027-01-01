using System.Diagnostics;
using Toy3D.Rendering;
using State = Toy3D.Rendering.ResourceState;
using static Tests;

internal static class GraphCases
{
    internal static void Run()
    {
        CompareFirstFit();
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
        graph.Compile();
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        var plan = graph.Compile();
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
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
        Console.WriteLine($"[graph] {width} slots, {plan.Count} passes, {ms:F3} ms, {bytes} B");
    }
}
