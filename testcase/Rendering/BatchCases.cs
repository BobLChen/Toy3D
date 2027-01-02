using System.Diagnostics;
using System.Numerics;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Core.Geometry;
using Toy3D.Rendering;
using Toy3D.Scenes;
using Toy3D.Vulkan;
using static Tests;

internal static class BatchCases
{
    internal static void Run()
    {
        ShaderLeases();
        MaterialKeywords();
        SharedMeshes();
        MixedQueues();
        ParticleMaterials();
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var world = new SceneWorld();
        world.Add<Coast>(world.Create("Realtime"));
        var camera = new CameraView(Matrix4x4.Identity, 1, 0.01f, 300, 1);
        var textures = Enumerable.Range(0, 12).Select(i => new TextureData(1, 1, 1, false, [(byte)i, 0, 0, 255])).ToArray();
        MeshData[] meshes = [Primitives.Get(Primitive.Cube), Primitives.Get(Primitive.Sphere), Primitives.Get(Primitive.Quad)];
        const int count = 8192, iterations = 16;
        foreach (string mode in new[] { "single", "interleaved", "shadows" })
        {
            var surfaces = new ProceduralSurface[count];
            var random = new Random(348);
            for (int i = 0; i < count; ++i)
            {
                bool mixed = mode != "single", shadows = mode == "shadows";
                var mesh = meshes[mixed ? random.Next(meshes.Length) : 0];
                var image = textures[mixed ? random.Next(textures.Length) : 0];
                var model = Matrix4x4.CreateTranslation(i * 0.0001f, 0, shadows && i % 11 == 0 ? 10 : -10);
                var data = new InstanceData(model, new(i, 1, 1, 1), Vector2.One);
                surfaces[i] = new(mesh, 0, data, image, default, shadows && i % 7 == 0, shadows && i % 5 == 0);
            }
            for (int i = 0; i < 3; ++i) frame.BuildProcedural(world, camera, surfaces);
            long capacity = frame.InstanceQueueBytes;
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < iterations; ++i) frame.BuildProcedural(world, camera, surfaces);
            var elapsed = Stopwatch.GetElapsedTime(start);
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Console.WriteLine($"[Batches] {mode}, {frame.OpaqueCount} instances, {frame.ShadowBatches.Count} batches, {elapsed.TotalMilliseconds / iterations:F3} ms/frame, {allocated} B for {iterations}, {capacity} B reserved");
            Check(frame.OpaqueCount == count && allocated == 0 && frame.InstanceQueueBytes == capacity);
            Verify(frame, surfaces);
        }
        frame.BuildProcedural(world, camera, []);
        Check(frame.OpaqueCount == 0 && frame.ShadowBatches.Count == 0 && frame.UploadInstances.Length == 0);
    }

    internal static void Pipelines(SceneRenderer device, SceneFrame frame)
    {
        const Silk.NET.Vulkan.Format format = Silk.NET.Vulkan.Format.R32G32B32A32Sfloat;
        using var cache = new MeshPipelines(device.Context);
        var shader = frame.Batches[0].Shader;
        var task = cache.Request(shader, format, 1);
        task.GetAwaiter().GetResult();
        Check(cache.Count == 1 && task == cache.Request(shader, format, 2));
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        int hits = 0;
        for (int i = 0; i < 32768; i++) if (cache.Request(shader, format, 7) == task) hits++;
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Mesh pipelines] {hits} hits, {ms:F2} ms, {bytes} B");
        Check(hits == 32768 && bytes == 0);

        before = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 32768; i++) device.PrewarmAsync(frame, format).GetAwaiter().GetResult();
        ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Mesh pipelines] 32768 warm frames, {ms:F2} ms, {bytes} B");
        Check(bytes == 0);

        cache.Collect(126);
        Check(cache.Count == 1);
        cache.Collect(127);
        Check(cache.Count == 0);
    }

    private static void ParticleMaterials()
    {
        const int count = 16384, repeats = 32;
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var world = new SceneWorld();
        var camera = new CameraView(Matrix4x4.Identity, 1, .1f, 200, 1);
        world.Add<Coast>(world.Create("World"));
        var material = world.CreateMaterial("Sparks");
        material.Keywords = ["UNLIT"];
        material.Tint = new(.47f, .21f, .79f, .71f);
        material.Tiling = new(3, 2);
        material.Exposure = 1.37f;
        material.Emission = Vector3.UnitZ;
        var emitter = world.Add<ParticleEmitter>(world.CreateMesh(Primitive.Cube, material));
        emitter.Node.Transform.Position = new(0, 0, -8);
        emitter.Capacity = emitter.Burst = count;
        emitter.Rate = 0;
        emitter.StartColor = new(.33f, .57f, .29f, .97f);
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(world));
        engine.Start();
        engine.Tick(1d / 60);
        Check(emitter.Live.Length == count);
        void Build() => frame.Build(world, 1, camera);
        for (int i = 0; i < 4; i++) Build();
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        for (int i = 0; i < repeats; i++) Build();
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds / repeats;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Particle materials] {count} rows, {ms:F3} ms/frame, {allocated} B for {repeats}, {frame.InstanceQueueBytes} B reserved");
        Check(allocated == 0 && frame.Batches is [{ Count: count }] && frame.Instances.Length == count);
        Check(frame.Pick(new Vector2(.5f), out var entity) == emitter.Node.Id && entity == default);
        void Verify()
        {
            for (int i = 0; i < count; i++)
            {
                ref readonly var row = ref frame.UploadInstances[i];
                var expected = material.Tint * emitter.Appearance(i).Tint;
                expected *= new Vector4(new Vector3(material.Exposure), 1);
                Check(row.Tint == expected && row.Tiling == material.Tiling && row.Emission == material.Emission);
                Check(row.Model.Translation == emitter.Live[i].Position && row.Previous.Translation == emitter.Live[i].Previous);
            }
        }
        Verify();
        material.Transparent = true;
        material.Emission = Vector3.UnitX;
        material.Exposure = .79f;
        Build();
        Check(frame.TransparentBatches is [{ Count: count }] && frame.Instances.IsEmpty);
        Verify();
    }

    private static void MixedQueues()
    {
        using var world = new SceneWorld();
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        world.Add<Coast>(world.Create("Realtime"));
        var camera = new CameraView(Matrix4x4.Identity, 1, .1f, 200, 1);
        var solid = world.CreateMaterial("Solid");
        var glass = world.CreateMaterial("Glass");
        glass.Transparent = true;
        // A single mesh and shader must produce three independently ordered ranges.
        const int n = 31;
        var nodes = new GameObject[n * 3];
        for (int i = 0; i < nodes.Length; ++i)
        {
            var node = nodes[i] = world.CreateMesh(Primitive.Cube, i % 3 == 1 ? glass : solid);
            node.Transform.Position = new(0, 0, i % 3 == 0 ? 2 + i : -2 - i);
            node.Get<MeshRenderer>()!.TintOverride = new(i, 1, 1, 1);
        }
        frame.Build(world, 1, camera);
        Check(frame.Instances.Length == n && frame.OpaqueCount == n * 2 && frame.Culled == n);
        Check(frame.UploadBatches.Count == 3 && frame.UploadInstances.Length == nodes.Length);
        foreach (var batch in frame.UploadBatches)
        {
            Check(batch.Count == n);
            int offset = batch.FirstInstance switch { 0 => 2, n => 0, n * 2 => 1, _ => -1 };
            Check(offset >= 0);
            for (int j = 0; j < n; j++)
            {
                int source = j * 3 + offset, row = batch.FirstInstance + j;
                var model = nodes[source].World;
                Check(frame.UploadInstances[row].Model == model && frame.UploadInstances[row].Tint.X == source);
                if (row < frame.OpaqueCount) Check(frame.OpaqueBounds(row) == batch.Mesh.Bounds[0].Transform(model));
            }
        }
        Check(frame.Pick(new Vector2(.5f)) == nodes[1].Id);
        nodes[1].Active = false;
        frame.Build(world, 1, camera);
        Check(frame.Pick(new Vector2(.5f)) == nodes[2].Id);
        Check(frame.UploadBatches[^1].Count == n - 1);
    }

    private static void SharedMeshes()
    {
        using var world = new SceneWorld();
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        world.Add<Coast>(world.Create("Realtime"));
        var camera = new CameraView(Matrix4x4.Identity, 1, .1f, 200, 1);
        var material = world.CreateMaterial("Shared");
        material.Exposure = 1.2f;
        var cube = Primitives.Get(Primitive.Cube);
        var image = new TextureData(1, 1, 1, false, [32, 128, 16, 255]);
        var sampling = new Sampling(WrapMode.Clamp, WrapMode.Mirror);
        var mesh = new MeshData(cube.Vertices, cube.Indices,
            [new(0, 18, new(.7f), Embedded: 0, Sampler: sampling), new(18, 18, new(.4f))], [image]);
        var renderers = new MeshRenderer[48];
        for (int i = 0; i < renderers.Length; i++)
        {
            var node = world.CreateMesh(Primitive.Cube, material);
            node.Get<MeshFilter>()!.Deformed = mesh;
            node.Transform.Position = new(0, 0, -4 - i);
            var renderer = renderers[i] = node.Get<MeshRenderer>()!;
            renderer.TintOverride = new(i * .01f, 1, .3f, 1);
            renderer.TextureOverride = i % 8 is 2 or 3 ? Guid.Empty : null;
            renderer.UseModelMaterials = i % 8 is not (4 or 5);
        }
        frame.Build(world, 1, camera);
        for (int i = 0; i < renderers.Length; i++)
            renderers[i].Node.Transform.Position += Vector3.UnitX * .1f;
        for (int pass = 0; pass < 2; pass++)
        {
            material.Transparent = pass == 1;
            frame.Build(world, 1, camera);
            var draws = material.Transparent ? frame.TransparentBatches : frame.Batches;
            Check(draws.Count == 3 && frame.UploadInstances.Length == renderers.Length * 2);
            foreach (var draw in draws)
            for (int j = draw.FirstInstance; j < draw.FirstInstance + draw.Count; j++)
            {
                ref readonly var row = ref frame.UploadInstances[j];
                var renderer = renderers[-4 - (int)row.Model.M43];
                var color = renderer.TintOverride!.Value;
                if (renderer.UseModelMaterials) color *= mesh.Parts[draw.Part].Tint;
                Check(row.Tint == color * new Vector4(new Vector3(material.Exposure), 1));
                bool embedded = draw.Part == 0 && renderer.UseModelMaterials && renderer.TextureOverride == null;
                Check((draw.Texture == image) == embedded && draw.Sampler == (embedded ? sampling : default));
                Check(row.Model == renderer.Node.World && row.Previous.M41 == (pass == 0 ? 0 : .1f));
            }
            Check(frame.Pick(new Vector2(.5f)) == renderers[0].Node.Id);
        }
    }

    private static void ShaderLeases()
    {
        using var assets = new AssetManager();
        const int count = 16384;
        string[] pair = ["UNLIT", "BGR"], single = ["BGR"];
        foreach (var keywords in new string[]?[] { null, [], single, pair })
        {
            using var first = assets.BuiltInShader("mesh", keywords);
            for (int i = 0; i < 64; i++) assets.BuiltInShader("mesh", keywords).Dispose();
            long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
            int hits = 0;
            for (int i = 0; i < count; ++i)
            {
                using var lease = assets.BuiltInShader("mesh", keywords);
                if (lease.Value == first.Value) ++hits;
            }
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"[Shader leases] {keywords?.Length ?? -1} keywords, {hits} hits, {ms:F2} ms, {bytes / count} B/hit");
            Check(hits == count && assets.ResidentCount == 1);
        }
        Check(assets.ResidentCount == 0);
        using var primary = assets.BuiltInShader("mesh", pair);
        Check(pair[0] == "UNLIT");
        Array.Reverse(pair);
        using var reordered = assets.BuiltInShader("mesh", pair.ToList());
        Check(reordered.Value == primary.Value);
        pair[0] = "GRAYSCALE";
        using var changed = assets.BuiltInShader("mesh", pair);
        Check(changed.Value != primary.Value);
        using var zero = assets.BuiltInShader("mesh", Array.Empty<string>());
        using var fallback = assets.BuiltInShader("mesh");
        Check(fallback.Value != zero.Value);
        foreach (string invalid in new[] { "BGR UNLIT", "", ":", "UNLIT:BGR", null! })
            Reject<InvalidDataException>(() => assets.BuiltInShader("mesh", new[] { invalid }));
        Reject<InvalidDataException>(() => assets.BuiltInShader("mesh:BGR UNLIT"));
        Reject<InvalidDataException>(() => assets.BuiltInShader("../mesh"));
        Reject<InvalidDataException>(() => assets.BuiltInShader("mesh", new[] { "BGR", "BGR" }));
    }

    private static void MaterialKeywords()
    {
        const int count = 4096, repeats = 32;
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var world = new SceneWorld();
        var camera = new CameraView(Matrix4x4.Identity, 1, 0.01f, 300, 1);
        var a = world.CreateMaterial("A");
        var b = world.CreateMaterial("B");
        a.Keywords = ["UNLIT", "BGR"];
        b.Keywords = ["BGR", "UNLIT"];
        for (int i = 0; i < count; i++)
            world.CreateMesh(Primitive.Cube, i % 2 == 0 ? a : b).Transform.Position = new(0, 0, -10);
        void Build() => frame.Build(world, 1, camera);
        for (int i = 0; i < 4; i++) Build();
        Check(frame.Batches is [{ Count: count }] && a.Keywords[0] == "UNLIT");
        var first = frame.Batches[0].Shader;
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < repeats; i++) Build();
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds / repeats;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Material keys] {count} draws, {ms:F3} ms/frame, {bytes} B over {repeats} frames, {frame.InstanceQueueBytes} B reserved");
        Check(bytes == 0 && frame.Batches.Count == 1 && frame.Batches[0].Shader == first);

        b.Keywords[0] = "GRAYSCALE";
        Build();
        Check(frame.Batches.Count == 2 && frame.Batches.All(batch => batch.Count == count / 2));
        var gray = frame.Batches.Single(batch => batch.Shader != first).Shader;
        Check(gray.Interface.Definition.EnabledKeywords.Contains("GRAYSCALE"));
        a.Keywords[1] = "GRAYSCALE";
        Build();
        Check(frame.Batches.Count == 1 && frame.Batches[0].Shader == gray);
        a.Keywords[1] = "UNLIT";
        Reject<InvalidDataException>(Build);
        a.Keywords = ["UNLIT BGR"];
        Reject<InvalidDataException>(Build);
        a.Keywords = ["", "UNLIT"];
        Reject<InvalidDataException>(Build);
        a.Keywords = [];
        b.Keywords = ["UNLIT"];
        Build();
        Check(frame.Batches.Count == 2);
    }

    private static void Verify(SceneFrame frame, ProceduralSurface[] surfaces)
    {
        // Reference order is camera before shadow-only, then first-use texture and draw group.
        // Preserve input order for equal keys, including metadata that varies within the same draw.
        var images = surfaces.Select(s => s.Albedo).Distinct().ToList();
        var keys = surfaces.Select(s => (s.Mesh, s.Albedo, s.SolidMeshShadow)).Distinct().ToList();
        var expected = surfaces.Select(s => new
        {
            Surface = s,
            Shadow = s.HiddenByPvs || s.Instance.Model.M43 > 0,
            Image = images.IndexOf(s.Albedo),
            Group = keys.IndexOf((s.Mesh, s.Albedo, s.SolidMeshShadow)),
        }).OrderBy(s => s.Shadow).ThenBy(s => s.Image).ThenBy(s => s.Group).ToArray();
        Check(frame.Instances.Length == expected.Count(s => !s.Shadow));
        Check(frame.Culled == expected.Length - frame.Instances.Length);
        int index = 0;
        foreach (var batch in frame.ShadowBatches)
        {
            Check(batch.FirstInstance == index && batch.Count > 0);
            int first = index;
            for (int i = 0; i < batch.Count; ++i, ++index)
            {
                var s = expected[index].Surface;
                Check(expected[first].Shadow == expected[index].Shadow && expected[first].Group == expected[index].Group);
                Check(batch.Texture == s.Albedo && batch.Mesh == s.Mesh && batch.Part == s.Part);
                Check(frame.UploadInstances[index] == s.Instance);
                Check(frame.HiddenByPvs(index) == s.HiddenByPvs && frame.SolidMeshShadow(index) == s.SolidMeshShadow);
                Check(frame.OpaqueBounds(index) == s.Mesh.Bounds[0].Transform(s.Instance.Model));
            }
            Check(index == expected.Length || expected[first].Group != expected[index].Group ||
                expected[first].Shadow != expected[index].Shadow);
        }
        Check(index == surfaces.Length);
    }
}
