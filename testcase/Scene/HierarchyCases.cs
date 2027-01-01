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
        Bulk();
        NestedSelection();
        ReferenceCases.Run();
        FailingDestroy();
        ValidateComponents();
    }

    private static void ValidateComponents()
    {
        using var world = new SceneWorld();
        using var external = new SceneWorld();
        var material = world.CreateMaterial("Surface");
        for (int i = 0; i < 8192; i++)
        {
            var item = i % 4 == 0 ? world.CreateMesh(Primitive.Cube, material) : world.Create("Group");
            if (i % 8 == 0) world.Add<Collider>(item);
            if (i % 16 == 0) world.Add<LocalLight>(item);
        }
        var mesh = world.Nodes[0].Get<MeshRenderer>()!;
        var camera = world.Add<Camera>(mesh.Node);
        camera.Enabled = false;
        mesh.Node.Active = false;
        camera.Far = camera.Near;
        Reject<InvalidDataException>(world.Validate);
        camera.Far = 100;
        mesh.Material = external.CreateMaterial("Foreign");
        Reject<ArgumentException>(world.Validate);
        mesh.Material = material;
        world.Settings.CompatibleSaves = null!;
        Reject<InvalidDataException>(world.Validate);
        world.Settings.CompatibleSaves = [null!];
        Reject<InvalidDataException>(world.Validate);
        world.Settings.CompatibleSaves = [new('A', 64), new('a', 64)];
        Reject<InvalidDataException>(world.Validate);
        world.Settings.CompatibleSaves = [new('A', 64), new('B', 64)];
        world.Validate();
        world.Settings.CompatibleSaves = [];
        for (int i = 0; i < 4; i++) world.Validate();
        long bytes = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 32; i++) world.Validate();
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds / 32;
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Check(bytes == 0);
        Console.WriteLine($"[Validate] {world.Nodes.Count} nodes {ms:F3} ms/pass, {bytes} B over 32 passes");
    }

    private static void FailingDestroy()
    {
        var schema = new SceneSchema();
        schema.Types.Register<ScriptProbe>();
        using var world = new SceneWorld(schema);
        var root = world.Create("Root");
        var child = world.Create("Child", root);
        var other = world.Create("Other");
        var keep = world.Create("Keep");
        var camera = world.Add<Camera>(keep);
        world.Settings.MainCamera = camera;
        var collider = world.Add<Collider>(keep);
        var timeline = world.Add<Timeline>(keep);
        timeline.SetCut(0, camera);
        var link = world.Add<NavigationLink>(keep);
        link.Landing = child;
        var removed = new List<string>();
        foreach (var node in new[] { root, child, other })
        {
            var probe = world.Add<ScriptProbe>(node);
            probe.Destroying = () =>
            {
                removed.Add(node.Name);
                if (node == child)
                {
                    Reject<InvalidOperationException>(() => world.Remove(collider));
                    Reject<InvalidOperationException>(() => world.Delete(keep));
                    Reject<InvalidOperationException>(() => world.DeleteMany([keep]));
                    Reject<InvalidOperationException>(() => world.Reparent(keep, root, false));
                }
                if (node != other) throw new IOException(node.Name);
            };
        }
        AggregateException? failure = null;
        try { world.DeleteMany([root, other]); }
        catch (AggregateException error) { failure = error; }
        Check(failure?.InnerExceptions is [IOException { Message: "Child" }, IOException { Message: "Root" }]);
        Check(removed.Count == 3 && removed.IndexOf("Child") < removed.IndexOf("Root"));
        Check(!root.IsAlive && !child.IsAlive && !other.IsAlive && root.Children.IsEmpty);
        Check(world.Nodes.SequenceEqual([keep]) && keep.Parent == null && link.Landing == null);
        Check(world.ActiveCamera == camera && keep.Get<Collider>() == collider && collider.IsAlive);
        using var restored = SceneWorld.Deserialize(world.Serialize(), schema);
        Check(restored.Nodes.Count == 1 && restored.ActiveCamera?.Id == camera.Id);
        world.Remove(collider);
        world.Delete(keep);
        Check(world.Nodes.Count == 0);
    }

    private static void Bulk()
    {
        using var scene = new SceneWorld();
        for (int i = 0; i < 8192; i++) scene.Create("Resident");
        var roots = new GameObject[128];
        for (int i = 0; i < roots.Length; ++i)
        {
            var root = roots[i] = scene.Create("Temporary");
            scene.Create("Child", root);
            scene.Create("Child", root);
            if (i % 4 == 0) scene.Add<Camera>(root);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        scene.DeleteMany(roots);
        var elapsed = Stopwatch.GetElapsedTime(start);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Check(scene.Nodes.Count == 8192 && roots.All(n => !n.IsAlive && n.Children.IsEmpty));
        Console.WriteLine($"[Delete] 128 subtrees with 384 nodes and 32 cameras, {elapsed.TotalMilliseconds:F3} ms, {allocated} B");
    }

    private static void NestedSelection()
    {
        using var doc = new SceneDocument(new SceneWorld());
        using var another = new SceneWorld();
        var world = doc.World;
        var keep = world.Create("Keep");
        var first = world.Create("First", keep);
        var nested = world.Create("Nested", first);
        var leaf = world.Create("Leaf", nested);
        var second = world.Create("Second");
        var survivor = world.Create("Survivor", keep);
        var timeline = world.Add<Timeline>(keep);
        var a = world.Add<Camera>(first);
        var b = world.Add<Camera>(second);
        var c = world.Add<Camera>(survivor);
        world.Settings.MainCamera = a;
        timeline.SetCut(0, a);
        timeline.SetCut(1, c);
        timeline.SetCut(2, b);
        timeline.SetCut(3, c);
        timeline.SetCut(4, a);
        var joint = world.Add<Joint>(survivor);
        joint.Connected = leaf;
        var link = world.Add<NavigationLink>(keep);
        link.Landing = nested;
        var before = world.Serialize();
        world.DeleteMany([]);
        Reject<ArgumentException>(() => world.DeleteMany([first, another.Create("Foreign")]));
        Reject<ArgumentNullException>(() => world.DeleteMany([first, null!]));
        Check(world.Serialize().SequenceEqual(before));
        doc.Select([leaf.Id, first.Id, second.Id, keep.Id]);
        doc.Edit(w => w.DeleteMany([leaf, second, first, first, nested, leaf]));
        Check(world.Nodes.SequenceEqual([keep, survivor]) && keep.Children.SequenceEqual([survivor]));
        Check(timeline.CutCount == 2 && timeline.CutAt(0) == (1d, c) && timeline.CutAt(1) == (3d, c));
        Check(!joint.Enabled && joint.Connected == null && link.Landing == null && world.Settings.MainCamera == null);
        Check(doc.Selection.SequenceEqual([keep.Id]));
        Reject<ArgumentException>(() => world.DeleteMany([keep, first]));
        var after = world.Serialize();
        doc.Undo();
        Check(doc.World.Serialize().SequenceEqual(before) && doc.Selection.Count == 4);
        doc.Redo();
        Check(doc.World.Serialize().SequenceEqual(after));
        doc.World.DeleteMany(doc.World.Nodes);
        Check(doc.World.Nodes.Count == 0);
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
