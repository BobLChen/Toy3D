using System.Diagnostics;
using System.Numerics;
using RuntimeProfiling;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Core.Geometry;
using Toy3D.Gameplay;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;
using static Tests;

internal static class EntityRenderingCases
{
    public static void Run(string? folder)
    {
        const int w = 1280, h = 800, count = 128 * 96;
        using var world = SceneWorld.Load("Examples/Physics/Assets/Field.toy3d");
        var field = world.Nodes.Single(n => n.Get<WaveField>() != null).Get<WaveField>()!;
        var prototype = field.Node.Get<EntityRenderer>()!;
        var saved = world.Serialize();
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var gpu = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(gpu, w, h);
        using var host = new EngineHost();
        host.Add(new SceneSimulation(world, assets));
        host.Start();
        var store = world.Entities;
        Check(store.Count == count && world.Nodes.Count == 4 && field.LastChunks > 1);
        Check(world.Serialize().SequenceEqual(saved));
        var first = Draw("field");
        Check(frame.Pick(new(0.5f), out var id) == field.Node.Id && store.Alive(id));
        var previous = store.Get<EntityVisual>(id);
        Check(previous.Current == previous.Previous && previous.Prototype == field.Node.Id);
        int batch = frame.Batches.Max(b => b.Count);
        Check(batch > 10000 && frame.Instances.Length + frame.Culled == count + 1);
        host.Tick(1.0 / 60);
        var moved = store.Get<EntityVisual>(id);
        Check(moved.Previous == previous.Current && moved.Current != moved.Previous);
        for (int i = 0; i < 59; i++) host.Tick(1.0 / 60);
        var second = Draw("wave");
        int changed = 0;
        for (int i = 0; i < first.Length; i++)
            if (Vector4.DistanceSquared(first[i], second[i]) > 0.01f) changed++;
        Check(changed > 50000);
        long timer = Stopwatch.GetTimestamp();
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 30; i++) frame.Build(world, (float)w / h);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
        double cpu = Stopwatch.GetElapsedTime(timer).TotalMilliseconds / 30;
        Console.WriteLine($"[Field] {gpu.DeviceName} · {count} entities · {frame.Batches.Count} batches · {batch} in largest batch · " +
            $"{changed} changed pixels · {store.BufferBytes} buffer bytes · {cpu:F3} ms/frame CPU extraction · {allocated} B / 30 builds");
        store.Destroy(id);
        Check(!store.Alive(id) && store.Count == count - 1);
        frame.Build(world, (float)w / h);
        Check(frame.Instances.Length + frame.Culled == count);
        field.Enabled = false;
        host.Tick(1.0 / 60);
        Check(store.Count == 0);
        var single = prototype.Spawn(Transform3.Identity with { Position = new(0, 0.55f, 0) }, Vector4.One);
        _ = Draw("single");
        Check(frame.Pick(new(0.5f), out var hit) == prototype.Node.Id && hit == single);
        var tint = new Vector4(0.15f, 0.52f, 0.62f, 1);
        var neighbor = prototype.Spawn(Transform3.Identity with { Position = new(2, 0.7f, 0) }, tint);
        frame.Build(world, (float)w / h);
        Check(frame.Instances.ToArray().Count(m => m.Tint == tint) == 1);
        var material = prototype.Node.Get<MeshRenderer>()!.Material!;
        material.Exposure = 0.5f;
        frame.Build(world, (float)w / h);
        Check(frame.Instances.ToArray().Count(m => m.Tint == tint * new Vector4(0.5f, 0.5f, 0.5f, 1)) == 1);
        material.Exposure = 1;
        store.Destroy(neighbor);
        var visual = store.Get<EntityVisual>(single);
        visual.Move(visual.Current with { Position = new(2000, 0.55f, 0) });
        store.Set(single, visual);
        frame.Build(world, (float)w / h);
        Check(frame.Culled == 1 && frame.Pick(new(0.5f), out hit) != prototype.Node.Id && hit == default);
        prototype.Enabled = false;
        host.Tick(1.0 / 60);
        Check(store.Count == 0 && !store.Alive(single));
        field.Enabled = prototype.Enabled = true;
        field.Workers = 1;
        host.Tick(0);
        Check(store.Count == count && field.LastWorkers == 1);
        var sequential = Draw("sequential");
        int errors = 0;
        for (int i = 0; i < first.Length; i++)
            if (Vector4.DistanceSquared(first[i], sequential[i]) > 0.01f) errors++;
        Console.WriteLine($"[Field] Serial vs parallel · {errors} pixels above tolerance");
        Check(errors < first.Length / 100);
        field.Workers = 0;
        host.Dispose();
        Check(world.EntityCount == 0 && store.BufferBytes == 0 && store.Count == 0);
        Check(world.Serialize().SequenceEqual(saved));
        Reject<ObjectDisposedException>(() => store.Create());

        Vector4[] Draw(string name)
        {
            frame.Build(world, (float)w / h);
            var image = target.DrawScene(frame, 3).ToArray();
            Check(image.All(p => float.IsFinite(p.LengthSquared())));
            if (folder != null) VisibilityCases.Save(folder, name, image, w, h);
            return image;
        }
    }
}
