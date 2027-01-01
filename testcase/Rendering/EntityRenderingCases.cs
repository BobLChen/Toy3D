using System.Diagnostics;
using System.Numerics;
using RuntimeProfiling;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Core.Entities;
using Toy3D.Core.Geometry;
using Toy3D.Gameplay;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;
using static Tests;

internal static class EntityRenderingCases
{
    internal static void Extraction()
    {
        const int count = 12288, repeats = 32;
        using var world = new SceneWorld();
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        var camera = new CameraView(Matrix4x4.Identity, 1, 0.1f, 200, 1);
        world.Add<Coast>(world.Create("World"));
        var a = world.CreateMaterial("Warm");
        var b = world.CreateMaterial("Cold");
        a.Tint = new(1, 0.5f, 0.25f, 1);
        b.Tint = new(0.25f, 0.5f, 1, 1);
        a.Exposure = 1.49f;
        b.Exposure = .67f;
        b.Emission = Vector3.UnitY;
        b.Tiling = new(2, 3);
        var left = world.Add<EntityRenderer>(world.CreateMesh(Primitive.Cube, a));
        var right = world.Add<EntityRenderer>(world.CreateMesh(Primitive.Cube, b));
        left.Start();
        right.Start();
        var ids = new EntityId[count];
        for (int i = 0; i < count; i++)
        {
            ids[i] = left.Spawn(Transform3.Identity with { Position = new(0, 0, -10) }, new(1, 1, (i + 1f) / count, 1));
            var visual = world.Entities.Get<EntityVisual>(ids[i]);
            visual.Move(visual.Current with { Position = new(i % 128 / 64f, i / 128 / 64f, -12) });
            world.Entities.Set(ids[i], visual);
        }
        void Build() => frame.Build(world, 1, camera);
        void Measure(string mode, int parts)
        {
            for (int i = 0; i < 8; i++) Build();
            long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
            for (int i = 0; i < repeats; i++) Build();
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds / repeats;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"[Entity extraction] {mode}, {count} entities, {ms:F3} ms/frame, {bytes} B for {repeats} frames");
            Check(bytes == 0 && frame.Batches.Count == parts && frame.Instances.Length == count * parts);
            foreach (var batch in frame.Batches)
            {
                Check(batch.Count == count);
                for (int i = 0; i < count; i++)
                {
                    var visual = world.Entities.Get<EntityVisual>(ids[i]);
                    var material = visual.Prototype == left.Node.Id ? a : b;
                    var item = frame.Instances[batch.FirstInstance + i];
                    Check(item.Model == visual.Current.Matrix && item.Previous == visual.Previous.Matrix);
                    var gain = new Vector4(new Vector3(material.Exposure), 1);
                    Check(item.Tint == material.Tint * batch.Mesh.Parts[batch.Part].Tint * gain * visual.Tint &&
                        item.Tiling == material.Tiling && item.Emission == material.Emission);
                }
            }
        }
        Measure("single", 1);
        for (int i = 1; i < count; i += 2)
        {
            var visual = world.Entities.Get<EntityVisual>(ids[i]);
            visual.Prototype = right.Node.Id;
            world.Entities.Set(ids[i], visual);
        }
        Measure("alternating", 1);
        var cube = Primitives.Get(Primitive.Cube);
        var multi = new MeshData(cube.Vertices, cube.Indices, [
            new(0, 18, new(0.25f, 1, 1, 1)), new(18, 18, new(1, 0.5f, 1, 1))]);
        var filter = left.Node.Get<MeshFilter>()!;
        filter.Deformed = right.Node.Get<MeshFilter>()!.Deformed = multi;
        a.Tint = new(0.125f, 1, 1, 1);
        Measure("alternating, two parts", 2);
        filter.Submesh = 1;
        a.Transparent = true;
        right.Node.Transform.Position = Vector3.UnitY;
        Build();
        Check(frame.TransparentBatches is [{ Part: 1, Count: count / 2 }] && frame.Instances.Length == count);
        Check(frame.Instances[0].Model.Translation.Y == 1 && frame.Instances[0].Previous.Translation.Y == 0);
        right.Node.Transform.Position = default;
        var near = world.Entities.Get<EntityVisual>(ids[3]);
        near.Move(near.Current with { Position = new(70, 0, -10), Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1) });
        world.Entities.Set(ids[3], near);
        world.Entities.Set(ids[4], new EntityVisual(left.Node.Id, near.Current, Vector4.One));
        var far = new EntityVisual(right.Node.Id, near.Current with { Position = new(2000, 0, -10) }, Vector4.One);
        world.Entities.Set(ids[5], far);
        Build();
        Check(frame.Culled == 5 && frame.Instances.Length == count - 4 && frame.OpaqueCount == count - 2);
        Check(frame.TransparentBatches is [{ Count: count / 2 - 1 }]);
        Check(frame.Instances[0].Model.Translation.Y == 0 && frame.Instances[0].Previous.Translation.Y == 1);
        Check(frame.UploadInstances[frame.Instances.Length].Model == near.Current.Matrix);
        world.Entities.Set(ids[5], new EntityVisual(right.Node.Id, Transform3.Identity, new(float.NaN)));
        Reject<InvalidDataException>(Build);
        world.Entities.Set(ids[5], far);
        left.Node.Get<MeshRenderer>()!.Enabled = false;
        Build();
        Check(frame.TransparentBatches.Count == 0 && frame.Instances.Length == count - 4 && frame.Culled == 4);
        right.Stop();
        left.Stop();
        Check(world.EntityCount == 0);
    }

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
        Check(world.EntityCount == 0 && store.ReservedBytes == 0 && store.Count == 0);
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
