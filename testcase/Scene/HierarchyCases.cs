using System.Diagnostics;
using Toy3D.Scenes;
using static Tests;

internal static class HierarchyCases
{
    internal static void Run()
    {
        using var scene = new SceneWorld();
        var left = scene.Create("Left");
        var right = scene.Create("Right");
        var leaf = scene.Create("Leaf", left);
        scene.Create("Sibling", left);
        scene.Create("Resident", right);
        var forest = new GameObject[8191];
        for (int i = 0; i < forest.Length; i++)
            forest[i] = scene.Create("Tree", i == 0 ? null : forest[(i - 1) / 2]);

        void Move(int i) => scene.Reparent(leaf, i % 2 == 0 ? right : left, false);
        for (int i = 0; i < 8; i++) Move(i);
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 256; i++) Move(i);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Check(leaf.Parent == left && allocated == 0);
        Console.WriteLine($"[hierarchy] {scene.Nodes.Count} nodes, 256 leaf moves {ms:F3} ms, {allocated} B");
        var disposable = new GameObject[64];
        for (int i = 0; i < disposable.Length; i++) disposable[i] = scene.Create("Transient", right);
        bytes = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        foreach (var item in disposable) scene.Delete(item);
        ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Check(disposable.All(item => !item.IsAlive) && allocated < 64 * 1024);
        Console.WriteLine($"[hierarchy] {scene.Nodes.Count} nodes, 64 leaf deletes {ms:F3} ms, {allocated} B");
        Check(left.Children.Length == 2 && left.Children[0] == leaf);
        Check(right.Children.Length == 1);
        var copy = scene.Duplicate(forest[3]);
        Check(copy.Parent == forest[1] && forest[1].Children[^1] == copy);
        Check(copy.Children.Length == 2 && copy.Children[0].Parent == copy);
        scene.Delete(forest[1]);
        Check(!copy.IsAlive && !forest[3].IsAlive && forest[0].Children.SequenceEqual([forest[2]]));
        Check(copy.Children.IsEmpty && forest[1].Children.IsEmpty);
        Stress();
    }

    private static void Stress()
    {
        using var scene = new SceneWorld();
        var random = new Random(899);
        var nodes = Enumerable.Range(0, 128).Select(i => scene.Create($"N{i}")).ToArray();
        var late = scene.Create("Parent created after its children");
        for (int i = nodes.Length - 1; i >= 0; i--) scene.Reparent(nodes[i], late, false);
        Check(late.Children.SequenceEqual(nodes));
        for (int i = 0; i < 1024; i++)
        {
            var child = nodes[random.Next(nodes.Length)];
            var next = i % 10 == 0 ? null : nodes[random.Next(nodes.Length)];
            if (SceneWorld.IsDescendant(next, child))
            {
                var previous = child.Parent;
                Reject<InvalidOperationException>(() => scene.Reparent(child, next, false));
                Check(child.Parent == previous);
            }
            else scene.Reparent(child, next, false);
            if (i % 32 == 0) VerifyOrder(scene);
        }
        VerifyOrder(scene);
        // Parents can occur later in storage order. Restore the full graph before inspecting it.
        scene.Reparent(nodes[0], late, false);
        using var restored = SceneWorld.Deserialize(scene.Serialize());
        VerifyOrder(restored);
        var last = restored.Find<GameObject>(late.Id)!;
        Check(last.Children[0].Id == nodes[0].Id);
        int removed = restored.Nodes.Count(n => SceneWorld.IsDescendant(n, last));
        restored.Delete(last);
        Check(restored.Nodes.Count == scene.Nodes.Count - removed);
        VerifyOrder(restored);
        VerifyOrder(scene);

        using var deep = new SceneWorld();
        var branch = deep.Create("Subtree");
        var tip = deep.Create("Tip", branch);
        var root = deep.Create("Root");
        for (int i = 1; i < 126; i++) root = deep.Create("Level", root);
        deep.Reparent(branch, root);
        var sibling = deep.Create("Level", root);
        Reject<InvalidOperationException>(() => deep.Reparent(branch, sibling));
        Check(root.Children.SequenceEqual([branch, sibling]) && sibling.Children.IsEmpty);
        Check(tip.Parent == branch && branch.Parent == root);
        Reject<InvalidOperationException>(() => deep.Reparent(root, tip));
        VerifyOrder(deep);
    }

    private static void VerifyOrder(SceneWorld scene)
    {
        var byParent = scene.Nodes.ToLookup(n => n.Parent);
        foreach (var owner in scene.Nodes)
            Check(owner.Children.SequenceEqual(byParent[owner].ToArray()));
    }
}
