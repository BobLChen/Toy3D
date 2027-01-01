using System.Diagnostics;
using System.Numerics;
using RuntimeProfiling;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Core;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;
using static Tests;

internal static class SkinningCases
{
    private sealed class Realtime : RenderPipelineAsset
    {
        private sealed class Settings : RenderPipeline
        {
            public override void ConfigureCamera(SceneWorld scene, ref CameraPipelineSettings settings)
            {
                settings.Path = RenderPath.Realtime;
                settings.SetFeature(RenderFeature.RayTracing, false);
            }
        }

        public override RenderPipeline CreatePipeline() => new Settings();
    }

    // Weighted top edge, unweighted bottom edge with two morph keys.
    internal static string Rig(string folder, int count)
    {
        ModelFixture.Create(folder);
        var path = ModelFixture.Rig(folder);
        var file = File.ReadAllText(path);
        for (int i = 1; i < count; i++)
        {
            int id = 700 + 3 * i;
            file = file.Replace("Objects: {", $$"""
                Objects: {
                    Model: {{id}}, "Model::Extra{{i}}", "LimbNode" { Version: 232 }
                    NodeAttribute: {{id + 1}}, "NodeAttribute::Extra{{i}}", "LimbNode" { TypeFlags: "Skeleton" }
                    Deformer: {{id + 2}}, "SubDeformer::Extra{{i}}", "Cluster" {
                        Version: 100
                        Indexes: *2 { a: 2,3 }
                        Weights: *2 { a: {{i}},{{count - i}} }
                        Transform: *16 { a: 1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1 }
                        TransformLink: *16 { a: 1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1 }
                    }
                """)
                .Replace("Connections: {", $$"""
                    Connections: {
                        C: "OO",{{id}},0
                        C: "OO",{{id + 1}},{{id}}
                        C: "OO",{{id}},{{id + 2}}
                        C: "OO",{{id + 2}},600
                    """);
        }
        File.WriteAllText(path, file);
        return path;
    }

    public static void Run(string? output)
    {
        using var temp = new TestDirectory();
        var path = Rig(Path.Combine(temp.Root, "source"), 8);
        var project = ProjectPaths.Create(Path.Combine(temp.Root, "project"), "Skinning");
        var builder = new ProjectBuilder(project);
        var rig = builder.Import(path);
        builder.Build();
        using var assets = new AssetManager(project, 0);
        using var model = new SceneWorld();
        var camera = model.Add<Camera>(model.Create("Camera"));
        camera.Node.Transform.Position = new(0, 0, 4);
        camera.Orthographic = true;
        camera.Height = 2.8f;
        model.Settings.MainCamera = camera;
        var instance = model.InstantiateModel(assets, rig.Id);
        using var engine = new EngineHost();
        var animation = instance.Get<AnimationPlayer>()!;
        engine.Add(new SceneSimulation(model, assets));
        engine.Start();
        var doc = assets.ReadFields(rig.Id, AssetKind.ModelScene, f => ModelSceneData.Load(f));
        var bones = model.Nodes.Where(n => n.Transform.ModelElement >= 0 &&
            doc.Elements[n.Transform.ModelElement].Name.StartsWith("Extra", StringComparison.Ordinal)).ToArray();
        Check(bones.Length == 7);
        using var device = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(device, 192, 192);
        using var frame = new SceneFrame(assets);
        frame.Build(model, 1);
        Check(frame.Skins.Count == 1 && frame.Instances.Length == 2);
        var filter = model.Nodes.Select(n => n.Get<MeshFilter>()).First(f => f?.Skin != null)!;
        var skin = filter.Skin!;
        var mesh = skin.RasterStream()!;
        Check(skin.Palette.Length == 16 && skin.Weights.Length >= 16);
        using var readback = new RenderReadback(device, (ulong)mesh.Vertices.Length * 32);
        var random = new Random(8031);
        float Next() => random.NextSingle() - 0.5f;
        var channel = animation.Morphs.Values.Single();
        float maxPosition = 0, maxNormal = 0;
        long influenceBytes = 4L * skin.Offsets.Length + 8L * skin.Weights.Length;
        long inputBytes = 32L * skin.Input.Length;
        var modes = new[] { BufferAlgorithms.FirstFit, BufferAlgorithms.Linear, BufferAlgorithms.Buddy, BufferAlgorithms.Tlsf };
        for (int i = 0; i < 128; i++)
        {
            if (i % 32 == 0) device.SwitchStrategy(modes[i / 32]);
            if (i % 8 == 0) channel.Override(i / 128f);
            foreach (var bone in bones)
            {
                bone.Transform.Position = new(Next(), Next() * 0.35f, Next() * 0.4f);
                bone.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(Next(), Next(), Next());
                bone.Transform.Scale = new(1 + Next(), 1 + Next(), 1 + Next());
            }
            animation.ApplySkin();
            frame.Build(model, 1);
            Check(frame.Skins.Count == 1 && frame.Instances.Length == 2 && !skin.HasCpuMesh && skin.RasterStream() == mesh);
            var image = target.DrawScene(frame, capture: cmd => readback.Copy(cmd, device.Geometry(mesh))).ToArray();
            var cost = device.LastSkinning;
            Check(cost.Dispatches == 1 && cost.Vertices == mesh.Vertices.Length && cost.PaletteBytes == 8 * 128);
            long expectedBytes = (i % 8 == 0 ? inputBytes : 0) + (i % 32 == 0 ? influenceBytes : 0);
            Check(cost.SourceBytes == expectedBytes && !skin.HasCpuMesh && device.ResidentInfluenceBuffers == 1 &&
                device.ResidentSkinInputs == 1);
            var gpu = readback.Read<Vertex>();
            var cpu = filter.Deformed!.Vertices;
            Check(skin.HasCpuMesh && gpu.Length == cpu.Length);
            for (int j = 0; j < cpu.Length; j++)
            {
                maxPosition = MathF.Max(maxPosition, Vector3.Distance(gpu[j].Position, cpu[j].Position));
                maxNormal = MathF.Max(maxNormal, Vector3.Distance(gpu[j].Normal, cpu[j].Normal));
                Check(maxPosition < 1e-5f && maxNormal < 1e-5f && gpu[j].UV == cpu[j].UV);
                var box = mesh.Bounds[0];
                Check(Vector3.Clamp(gpu[j].Position, box.Min, box.Max) == gpu[j].Position);
            }
            if (i % 32 != 31) continue;
            var same = target.DrawScene(frame);
            Check(device.LastSkinning == default && same.SequenceEqual(image));
            var hit = frame.Pick(new(0.55f, 0.55f));
            Check(hit != null);
            frame.GpuSkinning = false;
            frame.Build(model, 1);
            Check(frame.Skins.Count == 0 && frame.Pick(new(0.55f, 0.55f)) == hit);
            var reference = target.DrawScene(frame);
            Check(device.ResidentInfluenceBuffers == 0 && device.ResidentSkinInputs == 0);
            int mismatch = 0;
            for (int k = 0; k < image.Length; k++)
                if (Vector4.Distance(image[k], reference[k]) > 1e-4f) mismatch++;
            Check(mismatch < 4 && device.LastSkinning == default);
            if (output != null && i == 127)
            {
                VisibilityCases.Save(output, "gpu", image, 192, 192);
                VisibilityCases.Save(output, "cpu", reference.ToArray(), 192, 192);
            }
            frame.GpuSkinning = true;
        }
        Console.WriteLine($"[Skin] {device.DeviceName} · 128 poses, 8 joints, 4 allocators · max position {maxPosition:G4}, normal {maxNormal:G4}");
        // Retiring one submesh must leave the other owner's weights and input resident.
        frame.Build(model, 1);
        var beforeHide = target.DrawScene(frame).ToArray();
        Check(device.LastSkinning.SourceBytes == inputBytes + influenceBytes);
        filter.Enabled = false;
        frame.Build(model, 1);
        target.DrawScene(frame);
        Check(frame.Skins.Count == 1 && device.ResidentInfluenceBuffers == 1);
        filter.Enabled = true;
        frame.Build(model, 1);
        var restored = target.DrawScene(frame);
        Check(restored.SequenceEqual(beforeHide) && device.LastSkinning.SourceBytes == 0 &&
            device.LastSkinning.PaletteBytes == 8 * 128);

        // Change both poses but offset only one submesh. It must get a distinct upload.
        var local = filter.Node.Transform.Local;
        var joint = bones[0].Transform.Local;
        filter.Node.Transform.Position += Vector3.UnitX * 0.1f;
        bones[0].Transform.Position += Vector3.UnitY * 0.1f;
        animation.ApplySkin();
        var expected = filter.Deformed!.Vertices; // CPU first, then raster.
        frame.Build(model, 1);
        target.DrawScene(frame, capture: cmd => readback.Copy(cmd, device.Geometry(mesh)));
        Check(frame.Skins.Count == 2 && device.LastSkinning.Dispatches == 2 && device.LastSkinning.PaletteBytes == 2 * 8 * 128);
        var moved = readback.Read<Vertex>();
        for (int i = 0; i < moved.Length; i++)
            Check(Vector3.Distance(expected[i].Position, moved[i].Position) < 1e-5f &&
                Vector3.Distance(expected[i].Normal, moved[i].Normal) < 1e-5f);
        filter.Node.Transform.Local = local;
        bones[0].Transform.Local = joint;
        animation.ApplySkin();
        frame.GpuSkinning = false;
        frame.Build(model, 1);
        target.DrawScene(frame);
        Check(device.ResidentInfluenceBuffers == 0 && device.ResidentSkinInputs == 0);
        frame.GpuSkinning = true;
        Console.WriteLine($"[Influences] {influenceBytes} B uploaded once for two submeshes, {inputBytes} B per morph source");

        using var realtime = new SceneFrame(assets, new Realtime());
        device.ProfilePasses = true;
        realtime.Build(model, 1);
        target.DrawScene(realtime);
        Check(device.LastSkinning.Dispatches == 1 && device.ActiveCoast != null);
        var pass = device.LastPassTimings.ToArray().Single(p => p.Name == "Skinning");
        Check(pass.CpuMilliseconds >= 0 && (pass.GpuMilliseconds == null || pass.GpuMilliseconds >= 0));
        Check(device.LastGraph.Single(p => p.Name == "Skinning").Dependencies.Any(i => device.LastGraph[i].Name == "Upload"));
        var sparks = model.Add<ParticleEmitter>(model.CreateMesh(Primitive.Cube, model.CreateMaterial("Sparks")));
        sparks.Simulation = ParticleSimulation.Gpu;
        sparks.Burst = 100;
        engine.Tick(0.01);
        realtime.Build(model, 1);
        target.DrawScene(realtime);
        Check(device.LastSkinning.Dispatches == 1 && device.LastParticles.Slots == 100);
        Check(device.LastGraph.Single(p => p.Name == "Particle simulation").Dependencies.Any(i => device.LastGraph[i].Name == "Skinning"));
        var firstView = device.LastParticles;
        var split = model.Add<SplitScreen>(camera.Node);
        split.FollowPlayers = false;
        var other = model.Add<Camera>(model.Create("Second"));
        other.Node.Transform.Local = camera.Node.Transform.Local;
        other.Orthographic = true;
        other.Height = camera.Height;
        split.Camera2 = other.Node;
        frame.Build(model, 2);
        target.DrawScene(frame);
        Check(frame.ViewCount == 2 && device.LastParticles == new ParticleStatistics(4, 200, 2 * firstView.Steps,
            2 * firstView.UploadedBytes, 2 * firstView.DeviceBytes));
        Check(device.LastSkinning.Dispatches == 2 && device.LastSkinning.Vertices == 2 * mesh.Vertices.Length &&
            device.LastSkinning.PaletteBytes == 2 * 8 * 128 && device.LastSkinning.SourceBytes > 0);
        target.DrawScene(frame);
        Check(device.LastParticles is { Dispatches: 4, Slots: 200, Steps: 0 } && device.LastSkinning.SourceBytes == 0);
        split.Enabled = false;
        frame.Build(model, 1);
        target.DrawScene(frame);
        Check(frame.ViewCount == 1 && device.LastParticles is { Dispatches: 2, Slots: 100 } && device.LastSkinning.Dispatches == 1);
        sparks.Enabled = false;
        engine.Tick(0);
        device.ProfilePasses = false;
        model.Settings.PathTracing = true;
        frame.Build(model, 1);
        Check(frame.Skins.Count == 0 && frame.TraceObjects.Any(o => o.Mesh == filter.Deformed));
        model.Settings.PathTracing = false;
        // Verify that presentation constraints feed the same palette to both backends in this frame.
        foreach (var bone in bones)
        {
            bone.Transform.Position = default;
            bone.Transform.Scale = Vector3.One;
            bone.Transform.Rotation = Quaternion.Identity;
        }
        engine.Tick(0);
        frame.Build(model, 1);
        var idle = target.DrawScene(frame).ToArray();
        var body = model.Add<FullBodyIK>(instance);
        model.Add<IKJoint>(instance).Mobility = 0;
        foreach (var bone in bones)
        {
            var goal = model.Add<IKGoal>(bone);
            goal.PositionWeight = 0;
            goal.RotationWeight = 1;
            goal.Target = model.Create("Orientation");
            goal.Target.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.38f) * goal.MarkerPose().Rotation;
        }
        engine.Tick(0);
        Check(body.ActiveGoals == bones.Length && body.RotationError < 0.001f);
        frame.Build(model, 1);
        var posed = target.DrawScene(frame).ToArray();
        Check(device.LastSkinning.Dispatches == 1 && !skin.HasCpuMesh);
        frame.GpuSkinning = false;
        frame.Build(model, 1);
        var posedCpu = target.DrawScene(frame);
        int changed = 0, differences = 0;
        for (int i = 0; i < posed.Length; i++)
        {
            if (Vector4.Distance(idle[i], posed[i]) > 0.01f) changed++;
            if (Vector4.Distance(posedCpu[i], posed[i]) > 1e-4f) differences++;
        }
        Console.WriteLine($"[Body IK] {changed} changed pixels, {differences} CPU/GPU mismatches");
        Check(changed > 500 && differences < 4);
        if (output != null)
        {
            VisibilityCases.Save(output, "idle", idle, 192, 192);
            VisibilityCases.Save(output, "posed", posed, 192, 192);
        }
        body.Enabled = false;
        engine.Tick(0);
        frame.GpuSkinning = true;
        frame.Build(model, 1);
        Check(target.DrawScene(frame).SequenceEqual(idle));
        CheckUpdates(animation, filter, bones, channel);
        instance.Active = false;
        frame.Build(model, 1);
        target.DrawScene(frame);
        Check(device.LastSkinning == default && frame.Skins.Count == 0 && device.Statistics.DrawCalls == 0);
        CheckCrowd(assets, rig.Id, device, target, readback, inputBytes, influenceBytes);
    }

    private static void CheckCrowd(AssetManager assets, Guid id, SceneRenderer device, FloatRenderTarget target,
        RenderReadback readback, long inputBytes, long influenceBytes)
    {
        using var scene = new SceneWorld();
        var camera = scene.Add<Camera>(scene.Create("Camera"));
        camera.Node.Transform.Position = new(0, 0, 4);
        camera.Orthographic = true;
        camera.Height = 2.8f;
        scene.Settings.MainCamera = camera;
        var template = assets.PrepareModel(id);
        var players = new AnimationPlayer[8];
        for (int i = 0; i < players.Length; i++)
        {
            players[i] = template.Instantiate(scene).Get<AnimationPlayer>()!;
            players[i].PlayOnStart = false;
        }
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(scene, assets));
        engine.Start();
        using var frame = new SceneFrame(assets);
        var filters = scene.Nodes.Select(n => n.Get<MeshFilter>()).OfType<MeshFilter>().ToArray();
        Check(filters.Length == players.Length * 2);

        void Verify(int index, int streams, int dispatches, long bytes)
        {
            frame.Build(scene, 1);
            var skin = filters[index].Skin!;
            Check(frame.Skins.Count == streams);
            var geometry = frame.Skins.Single(pair => pair.Value.InputMemory.Equals(skin.InputMemory)).Key;
            target.DrawScene(frame, capture: cmd => readback.Copy(cmd, device.Geometry(geometry)));
            var gpu = readback.Read<Vertex>();
            var cpu = filters[index].Deformed!.Vertices;
            Check(device.LastSkinning.Dispatches == dispatches && device.LastSkinning.SourceBytes == bytes);
            Check(device.ResidentSkinInputs == streams && device.ResidentInfluenceBuffers == 1);
            Check(gpu.Length == cpu.Length);
            for (int i = 0; i < gpu.Length; i++)
                Check(Vector3.Distance(cpu[i].Position, gpu[i].Position) < 1e-5f &&
                    Vector3.Distance(cpu[i].Normal, gpu[i].Normal) < 1e-5f);
        }

        Verify(0, 1, 1, inputBytes + influenceBytes);
        Check(frame.Instances.Length == filters.Length);
        Console.WriteLine($"[Skin inputs] {filters.Length} submeshes, {device.LastSkinning.Dispatches} dispatch, {device.LastSkinning.SourceBytes} B for shared vertices and weights");
        players[0].Morphs.Values.Single().Override(0.75f);
        players[0].ApplySkin();
        Verify(0, 2, 2, inputBytes);
        Verify(2, 2, 0, 0);
        players[1].Morphs.Values.Single().Override(0.25f);
        players[1].ApplySkin();
        Verify(3, 3, 2, inputBytes);
        Verify(1, 3, 0, 0);
        Verify(4, 3, 0, 0);
        filters[0].Enabled = false;
        players[0].Morphs.Values.Single().Override(0);
        players[0].ApplySkin();
        Verify(1, 3, 1, inputBytes);
        filters[0].Enabled = true;
        players[0].ApplySkin();
        Verify(0, 3, 1, 0);
        players[1].Node.Active = false;
        Verify(4, 2, 0, 0);
        players[0].Node.Active = false;
        Verify(4, 1, 0, 0);
        // A shared pose does not merge the world transforms, picks or material overrides.
        for (int i = 4; i < players.Length; i++) players[i].Node.Active = false;
        players[2].Node.Transform.Position = -Vector3.UnitX;
        players[3].Node.Transform.Position = Vector3.UnitX;
        camera.Height = 4;
        players[2].ApplySkin();
        players[3].ApplySkin();
        filters[6].Node.Get<MeshRenderer>()!.Material!.Tint = new(0.1f, 0.7f, 0.25f, 1);
        frame.Build(scene, 1);
        Check(frame.Instances.Length == 4 && frame.Skins.Count == 1);
        Vector2 left = new(0.25f, 0.55f), right = new(0.75f, 0.55f);
        var a = frame.Pick(left);
        var b = frame.Pick(right);
        Check((a == filters[4].Node.Id || a == filters[5].Node.Id) && (b == filters[6].Node.Id || b == filters[7].Node.Id));
        var shared = target.DrawScene(frame).ToArray();
        frame.GpuSkinning = false;
        frame.Build(scene, 1);
        Check(frame.Pick(left) == a && frame.Pick(right) == b);
        Check(target.DrawScene(frame).SequenceEqual(shared));
        frame.GpuSkinning = true;
        players[2].Node.Active = players[3].Node.Active = false;
        frame.Build(scene, 1);
        target.DrawScene(frame);
        Check(device.ResidentSkinInputs == 0 && device.ResidentInfluenceBuffers == 0);
    }

    private static void CheckUpdates(AnimationPlayer animation, MeshFilter filter, GameObject[] bones, MorphChannel channel)
    {
        var world = filter.Node.Scene;
        var other = world.Create("Unrelated");
        var skin = filter.Skin!;
        var original = filter.Deformed;
        ulong pose = skin.PoseRevision, source = skin.SourceRevision;
        foreach (string mode in new[] { "idle", "unrelated", "one", "all" })
        {
            const int repeats = 16384;
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < repeats; i++)
            {
                float x = (i & 1) * 0.25f;
                if (mode == "unrelated")
                {
                    other.Transform.Position = new(x, 0, 0);
                    _ = other.World;
                }
                if (mode == "one") bones[1].Transform.Position = new(x, 0, 0);
                if (mode == "all")
                    foreach (var bone in bones) bone.Transform.Position = new(x, 0, 0);
                animation.ApplySkin();
            }
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"[Palette] {mode}, {repeats} updates, {ms:F3} ms, {allocated} B");
            Check(allocated == 0 && skin.SourceRevision == source);
            if (mode is "idle" or "unrelated") Check(skin.PoseRevision == pose && filter.Deformed == original);
            else Check(skin.PoseRevision > pose);
            pose = skin.PoseRevision;
        }

        void CompareFullUpdate()
        {
            animation.ApplySkin();
            var palette = skin.Palette[..(skin.Palette.Length / 2)].ToArray();
            var vertices = filter.Deformed!.Vertices.ToArray();
            filter.Skin = null;
            animation.ApplySkin();
            Check(filter.Skin == skin && palette.AsSpan().SequenceEqual(skin.Palette[..palette.Length]));
            Check(vertices.AsSpan().SequenceEqual(filter.Deformed!.Vertices));
        }

        channel.Override(0.375f);
        animation.ApplySkin();
        Check(skin.SourceRevision == source + 1 && skin.PoseRevision == pose + 1);
        CompareFullUpdate();
        world.Reparent(bones[0], other, false);
        CompareFullUpdate();
        other.Transform.Position = Vector3.UnitY;
        CompareFullUpdate();
        filter.Enabled = false;
        filter.Node.Transform.Position = Vector3.UnitX;
        bones[4].Transform.Rotation = Quaternion.CreateFromYawPitchRoll(0.4f, 0.2f, 0.1f);
        animation.ApplySkin();
        filter.Enabled = true;
        CompareFullUpdate();
        var cached = filter.Deformed;
        bones[0].Transform.Position = -Vector3.UnitX;
        bones[^1].Transform.Scale = Vector3.Zero;
        Reject<ArgumentException>(animation.ApplySkin);
        bones[^1].Transform.Scale = Vector3.One;
        animation.ApplySkin();
        Check(filter.Deformed != cached);
        CompareFullUpdate();
        world.Delete(bones[5]);
        animation.ApplySkin();
        Check(filter.Skin == null);
    }
}
