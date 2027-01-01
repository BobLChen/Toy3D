using System.Numerics;
using System.Runtime.InteropServices;
using RuntimeProfiling;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Core.Geometry;
using Toy3D.Rendering;
using Toy3D.Scenes;
using VulkanMemory;
using static Tests;

internal static class EmitterCases
{
    public static void Run(string? output)
    {
        const int w = 900, h = 540;
        using var scene = new SceneWorld();
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var device = SceneRenderer.CreateHeadless(new FrameProfiler(default), BufferAlgorithms.Tlsf);
        using var target = new FloatRenderTarget(device, w, h);
        var camera = scene.Settings.MainCamera = scene.Add<Camera>(scene.Create("Lens"));
        camera.Node.Transform.Local = Transform3.FromMatrix(Matrix4x4.CreateWorld(new(0, 2.6f, 4.2f), new(0, -2, -4.2f), Vector3.UnitY));
        camera.FieldOfViewDegrees = 37;
        var material = scene.CreateMaterial("Glow");
        material.Keywords = ["UNLIT"];
        var emitter = scene.Add<ParticleEmitter>(scene.CreateMesh(Primitive.Cube, material));
        emitter.Capacity = 4096;
        emitter.Rate = 2600;
        emitter.Burst = 240;
        emitter.Spread = 0.12f;
        emitter.StartSize = 0.043f;
        emitter.EndSize = 0.017f;
        emitter.StartColor = emitter.EndColor = new(0.5f, 0.5f, 0.7f, 1);
        emitter.Lifetime = 1.6f;
        emitter.LaunchVelocity = new(0, 1.35f, 0);
        emitter.Acceleration = new(0, -0.45f, 0);
        emitter.SetGraph(ParticleGraph.Halo());
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(scene));
        engine.Start();

        Vector4[] Draw(string name)
        {
            frame.Build(scene, (float)w / h);
            var pixels = target.DrawScene(frame).ToArray();
            if (output != null) VisibilityCases.Save(output, name, pixels, w, h);
            Check(pixels.All(p => float.IsFinite(p.LengthSquared())));
            return pixels;
        }
        var start = Draw("ring");
        Check(frame.Instances.Length == 240 && frame.Batches.Count == 1);
        for (int i = 0; i < 90; i++) engine.Tick(1.0 / 60);
        var live = Draw("halo");
        Check(frame.Instances.Length > 3200 && frame.Batches.Count == 1);
        int cyan = 0, magenta = 0;
        foreach (var p in live)
        {
            if (p.Y > 1 && p.Z > 1 && p.X < 0.6f) cyan++;
            if (p.X > 1 && p.Y < 0.75f && p.Z > 1) magenta++;
        }
        Console.WriteLine($"[Particle graph] {device.DeviceName}, {frame.Instances.Length} instances, {frame.Batches.Count} batch, cyan {cyan}, magenta {magenta}");
        Check(cyan > 1000 && magenta > 500);
        emitter.Enabled = false;
        engine.Tick(0);
        Draw("off");
        Check(frame.Instances.Length == 0 && frame.Batches.Count == 0 && emitter.GraphParticleBytes == 0);
        emitter.Enabled = true;
        engine.Tick(0);
        Check(Draw("restart").SequenceEqual(start));
        emitter.Enabled = false;
        engine.Tick(0);
        emitter.Simulation = ParticleSimulation.Gpu;
        emitter.Enabled = true;
        engine.Tick(0);
        device.ProfilePasses = true;
        using var counts = new RenderReadback(device, 20);
        Check(emitter.UsesGpu && emitter.Live.IsEmpty && emitter.GraphParticleBytes == 0);
        Draw("gpu-ring");
        Check(frame.Instances.Length == 1 && frame.Batches.Count == 1 && device.LastParticles.Slots == 240);
        for (int i = 0; i < 90; ++i)
        {
            engine.Tick(1.0 / 60);
            if (i == 44) Draw("gpu-half");
        }
        var halo = Draw("gpu-halo");
        Check(halo.Count(p => p.Y > 1 && p.Z > 1 && p.X < 0.6f) > 1000 && halo.Count(p => p.X > 1 && p.Y < 0.75f && p.Z > 1) > 500);
        Check(device.LastParticles is { Steps: 45, Slots: 4096, Dispatches: 2, DeviceBytes: 4096 * 272 + 32 + 64 * 8 + 4 });
        target.DrawScene(frame, capture: cmd => counts.Copy(cmd, device.ParticleOutput(0)));
        var args = counts.Read<uint>();
        Check(device.LastParticles.Steps == 0 && args is [36, > 3200 and <= 4096, 0, 0, 0]);
        Check(device.LastGraph.Single(p => p.Name == "Particle simulation").Dependencies.Any(i => device.LastGraph[i].Name == "Upload"));
        Console.WriteLine($"[GPU particles] Halo · {args[1]} drawn, {frame.Instances.Length} CPU marker, {device.LastParticles.DeviceBytes} bytes");
        emitter.Enabled = false;
        engine.Tick(0);
        Draw("gpu-off");
        Check(device.LastParticles == default && emitter.Stream == null);

        void Restart(ParticleNode[] graph, int slots, int? burst = null)
        {
            emitter.Enabled = false;
            engine.Tick(0);
            emitter.SetGraph(graph);
            emitter.Capacity = slots;
            emitter.Burst = burst ?? slots;
            emitter.Rate = 0;
            emitter.Enabled = true;
            engine.Tick(0);
        }
        const int n = 149;
        using var state = new RenderReadback(device, n * 96);
        using var instances = new RenderReadback(device, 32 + n * 176);
        void Capture()
        {
            frame.Build(scene, (float)w / h);
            target.DrawScene(frame, capture: cmd =>
            {
                state.Copy(cmd, device.ParticleState(0));
                instances.Copy(cmd, device.ParticleOutput(0));
            });
        }

        // Capacity is a hard limit, not an immediate reservation. Expand on the GPU
        // without replaying births or replacing a previous slot with uninitialized data.
        Restart(ParticleGraph.Vortex(), 65536, n);
        engine.Tick(0.0625);
        Capture();
        var prefix = state.Read<byte>();
        Console.WriteLine($"[Particle growth] {n} of {emitter.Capacity} slots, {device.LastParticles.DeviceBytes} B");
        Check(device.LastParticles is { Slots: n, DeviceBytes: 256 * 272 + 32 + 4 * 8 });
        foreach (int requested in new[] { 256, 257, 941, 4097 })
        {
            emitter.Emit(requested - device.LastParticles.Slots);
            Capture();
            Check(device.LastParticles is { Dispatches: 2, Steps: 1 } && device.LastParticles.Slots == requested);
            ulong reserve = BitOperations.RoundUpToPowerOf2((uint)requested);
            Check(device.LastParticles.DeviceBytes == reserve * 272 + 32 + reserve / 8 + 4 * ((reserve - 1) / 2048));
            Check(prefix.AsSpan().SequenceEqual(state.Read<byte>()));
            Check(BitConverter.ToUInt32(instances.Read<byte>(), 4) == requested);
        }
        Capture();
        Check(device.LastParticles.Steps == 0 && prefix.AsSpan().SequenceEqual(state.Read<byte>()));
        for (int i = 0; i < 65; i++) emitter.Emit(128);
        Capture();
        Check(device.LastParticles is { Steps: 64, DeviceBytes: 16384 * 272 + 32 + 256 * 8 + 7 * 4 });
        Check(BitConverter.ToUInt32(instances.Read<byte>(), 4) == 64 * 128);
        Check(state.Read<byte>().AsSpan().IndexOfAnyExcept((byte)0) < 0);

        ParticleNode[] extra =
        [
            new(1, ParticleOp.Random, 0, 0), new(2, ParticleOp.Age, 0, 0), new(3, ParticleOp.Add, 0, 0, 1, 2),
            new(4, ParticleOp.Sine, 0, 0, 3), new(5, ParticleOp.Smooth, 0, 0, 4), new(6, ParticleOp.Spin, 0, 0, 5),
            new(7, ParticleOp.Velocity, 0, 0), new(8, ParticleOp.Normalize, 0, 0, 7), new(64, ParticleOp.Force, 0, 0, 8),
        ];
        ParticleNode[][] graphs = [ParticleGraph.Halo(), ParticleGraph.Vortex(), extra, []];
        Check(graphs.SelectMany(g => g).Select(p => p.Operation).Distinct().Count() == Enum.GetValues<ParticleOp>().Length);
        emitter.Node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.45f);
        emitter.Node.Transform.Position = new(0.14f, 0.04f, -0.11f);
        emitter.Node.Transform.Scale = new(1.1f, 0.8f, 0.9f);
        material.Tint = new(0.23f, 0.5f, 1, 0.9f);
        material.Tiling = new(2, 3);
        material.Emission = new(0.1f, 2, 3);
        float worst = 0;
        foreach (var graph in graphs)
        {
            Restart(graph, n);
            Capture();
            var born = state.Read<Vector4>();
            var kernel = new ParticleKernel(graph);
            var pose = emitter.Node.World;
            const float dt = 0.03125f;
            engine.Tick(dt);
            Capture();
            var updated = state.Read<Vector4>();
            var packed = instances.Read<byte>();
            Check(BitConverter.ToUInt32(packed, 4) == n);
            var models = MemoryMarshal.Cast<byte, InstanceData>(packed.AsSpan(32));
            for (int i = 0; i < n; ++i)
            {
                int at = 6 * i;
                var seed = born[at + 3];
                var p = new Particle
                {
                    Position = pose.Translation, Lifetime = born[at + 1].W, Angle = born[at + 2].W,
                    Velocity = Vector3.TransformNormal(emitter.LaunchVelocity, pose) + seed.AsVector3() * (emitter.Spread * seed.W),
                };
                Check(p.Lifetime >= 0.8f * emitter.Lifetime && p.Lifetime <= emitter.Lifetime && seed.W is >= 0 and < 1);
                var spawn = kernel.Evaluate(true, p, pose.Translation, seed);
                p.Position += Vector3.TransformNormal(spawn.Offset, pose);
                p.Velocity += Vector3.TransformNormal(spawn.Impulse, pose);
                Check(Vector3.Distance(born[at].AsVector3(), p.Position) < 1e-5f);
                Check(Vector3.Distance(born[at + 1].AsVector3(), p.Velocity) < 1e-5f);
                p.Age = dt;
                var tick = kernel.Evaluate(false, p, pose.Translation, seed);
                var acceleration = emitter.Acceleration + tick.Force;
                p.Velocity *= MathF.Exp(-tick.Drag * dt);
                p.Previous = p.Position;
                p.Position += (p.Velocity + acceleration * (dt * 0.5f)) * dt;
                p.Velocity += acceleration * dt;
                p.Angle += (seed.Y * 6 + tick.Spin) * dt;
                worst = Math.Max(worst, Vector4.Distance(updated[at], new(p.Position, dt)));
                worst = Math.Max(worst, Vector4.Distance(updated[at + 1], new(p.Velocity, p.Lifetime)));
                worst = Math.Max(worst, Vector4.Distance(updated[at + 2], new(p.Previous, p.Angle)));
                worst = Math.Max(worst, Vector4.Distance(updated[at + 4], tick.Tint));
                worst = Math.Max(worst, MathF.Abs(updated[at + 5].X - tick.Size));
                ref readonly var m = ref models[i];
                Check(m.Model.Translation == updated[at].AsVector3() && m.Previous.Translation == updated[at + 2].AsVector3());
                Check(MathF.Abs(m.Model.M22 - float.Lerp(emitter.StartSize, emitter.EndSize, dt / p.Lifetime) * tick.Size) < 1e-5f);
                Check(Vector4.Distance(m.Tint, emitter.StartColor * tick.Tint * material.Tint) < 1e-5f &&
                    m.Tiling == material.Tiling && m.Emission == material.Emission);
            }
            Check(worst < 1e-5f);
            foreach (var mode in new[] { BufferAlgorithms.FirstFit, BufferAlgorithms.Linear, BufferAlgorithms.Buddy, BufferAlgorithms.Tlsf })
            {
                device.SwitchStrategy(mode);
                Capture();
                Check(updated.SequenceEqual(state.Read<Vector4>()) && device.LastParticles.Steps == 2);
                Check(packed.AsSpan().SequenceEqual(instances.Read<byte>()));
            }
        }
        Console.WriteLine($"[GPU particles] 24 operations, 4 allocators, max CPU/GPU deviation {worst:G5}");
        emitter.Emit(17);
        Capture();
        Check(state.Read<Vector4>().Where((p, i) => i % 6 == 0 && p.W == 0).Count() == 17);
        for (int i = 0; i < 65; i++) engine.Tick(0.001);
        emitter.Emit(3);
        Capture();
        Check(device.LastParticles.Steps == 64 && BitConverter.ToUInt32(instances.Read<byte>(), 4) == 3);
        for (int i = 0; i < 18; ++i) engine.Tick(0.1);
        Draw("gpu-expired");
        Check(emitter.Stream == null && device.LastParticles == default);
        emitter.CollisionLayers = 1;
        Restart([], n);
        Check(!emitter.UsesGpu && emitter.Live.Length == n);
        emitter.CollisionLayers = 0;
        scene.Settings.PathTracing = true;
        Restart([], n);
        Check(!emitter.UsesGpu && emitter.Live.Length == n);
        scene.Settings.PathTracing = false;
        Restart(ParticleGraph.Vortex(), 65536);
        double time = 0;
        int samples = 0;
        using var small = new FloatRenderTarget(device, 192, 128);
        for (int i = 0; i < 26; ++i)
        {
            engine.Tick(1.0 / 60);
            frame.Build(scene, 1.5f);
            small.DrawScene(frame, capture: cmd => counts.Copy(cmd, device.ParticleOutput(0)));
            var pass = device.LastPassTimings.ToArray().Single(p => p.Name == "Particle simulation");
            if (i > 1 && pass.GpuMilliseconds is { } ms) { time += ms; samples++; }
        }
        var stats = device.LastParticles;
        Check(counts.Read<uint>()[1] == 65536 && stats.Slots == 65536 && stats.UploadedBytes < 1024 &&
            stats.DeviceBytes == 65536UL * 272 + 32 + 1024 * 8 + 31 * 4 && stats.Steps == 1 && emitter.Live.IsEmpty);
        Console.WriteLine($"[GPU particles] Vortex · {stats.Slots} slots, {stats.DeviceBytes} B device, {stats.UploadedBytes} B/step, " +
            $"{time / Math.Max(1, samples):F4} ms GPU ({samples} samples)");

        // Compare compacted instances in slot order to the actual simulation buffer.
        // Cover both mask words, partial groups, block boundaries, and empty draws.
        var sizes = (emitter.StartSize, emitter.EndSize);
        int verified = 0;
        foreach (int slots in new[] { 1, 31, 32, 33, 63, 64, 65, 127, 128, 149, 2048, 2049, 4097, 65535 })
        {
            Restart([], slots);
            emitter.Update(new FrameTime(0, emitter.Lifetime * .9, 0, 0, 0));
            if (slots == 4097) emitter.Emit(2049);
            using var source = new RenderReadback(device, (ulong)slots * 96);
            using var outputRows = new RenderReadback(device, 32 + (ulong)slots * 176);
            frame.Build(scene, 1.5f);
            small.DrawScene(frame, capture: cmd =>
            {
                source.Copy(cmd, device.ParticleState(0));
                outputRows.Copy(cmd, device.ParticleOutput(0));
            });
            var simulated = source.Read<Vector4>();
            var packed = outputRows.Read<byte>();
            var draws = MemoryMarshal.Cast<byte, InstanceData>(packed.AsSpan(32));
            int liveCount = 0;
            for (int i = 0; i < slots; i++)
            {
                if (simulated[6 * i + 1].W <= 0) continue;
                ref readonly var model = ref draws[liveCount++];
                Check(model.Model.Translation == simulated[6 * i].AsVector3());
                Check(model.Previous.Translation == simulated[6 * i + 2].AsVector3());
            }
            Check(BitConverter.ToUInt32(packed, 4) == liveCount);
            Check(device.LastParticles.Dispatches == (slots <= 64 ? 1 : 2));
            uint groups = (uint)((slots + 63) / 64);
            Check(BitConverter.ToUInt32(packed, 20) == (slots <= 64 || liveCount == slots ? 0 : groups));
            verified += liveCount;
            if (slots is 64 or 65 or 4097)
            {
                emitter.StartSize = emitter.EndSize = 0;
                frame.Build(scene, 1.5f);
                small.DrawScene(frame, capture: cmd => counts.Copy(cmd, device.ParticleOutput(0)));
                Check(device.LastParticles.Steps == 0 && counts.Read<uint>()[1] == 0);
                (emitter.StartSize, emitter.EndSize) = sizes;
                frame.Build(scene, 1.5f);
                small.DrawScene(frame, capture: cmd => outputRows.Copy(cmd, device.ParticleOutput(0)));
                int bytes = 32 + liveCount * 176;
                Check(packed.AsSpan(0, bytes).SequenceEqual(outputRows.Read<byte>().AsSpan(0, bytes)));
            }
        }
        Check(verified > 30000);
        Console.WriteLine($"[Particle order] {verified} surviving slots in source order");

        // Two materials on one mesh must consume each step once. Check both indirect command ranges.
        Restart(ParticleGraph.Halo(), 1301, 1024);
        var filter = emitter.Node.Get<MeshFilter>()!;
        var cube = Primitives.Get(Primitive.Cube);
        filter.Deformed = new(cube.Vertices, cube.Indices, [new(0, 18, Vector4.One), new(18, 18, new(1, 0, 0, 1))]);
        var coast = scene.Add<Coast>(scene.Create("Realtime"));
        coast.Animate = false;
        engine.Tick(0.1);
        using var second = new RenderReadback(device, 20);
        frame.Build(scene, (float)w / h);
        var realtime = target.DrawScene(frame, capture: cmd =>
        {
            state.Copy(cmd, device.ParticleState(1));
            counts.Copy(cmd, device.ParticleOutput(0));
            second.Copy(cmd, device.ParticleOutput(1));
        }).ToArray();
        Check(device.LastParticles is { Dispatches: 4, Steps: 2, Slots: 1024 } && device.ActiveCoast != null);
        Check(counts.Read<uint>() is [18, 1024, 0, 0, 0] && second.Read<uint>() is [18, 1024, 18, 0, 0]);
        Check(Math.Abs(state.Read<Vector4>()[0].W - 0.1f) < 1e-5f);
        if (output != null) VisibilityCases.Save(output, "gpu-realtime", realtime, w, h);
        var prior = state.Read<byte>();
        emitter.Emit(277);
        frame.Build(scene, (float)w / h);
        target.DrawScene(frame, capture: cmd =>
        {
            state.Copy(cmd, device.ParticleState(0));
            counts.Copy(cmd, device.ParticleOutput(0));
            second.Copy(cmd, device.ParticleOutput(1));
        });
        Check(device.LastParticles is { Dispatches: 4, Steps: 1, Slots: 1301, DeviceBytes: 1301 * (96 + 2 * 176) + 64 + 2 * 21 * 8 });
        Check(prior.AsSpan().SequenceEqual(state.Read<byte>()));
        Check(counts.Read<uint>()[1] == 1301 && second.Read<uint>()[1] == 1301);
        filter.Submesh = 1;
        material.Transparent = true;
        engine.Tick(0.1);
        frame.Build(scene, (float)w / h);
        target.DrawScene(frame, capture: cmd => counts.Copy(cmd, device.ParticleOutput(0)));
        Check(device.LastParticles is { Dispatches: 2, Steps: 1, Slots: 1301, DeviceBytes: 1301 * 272 + 32 + 21 * 8 } &&
            frame.TransparentBatches.Count == 1);
        Check(counts.Read<uint>() is [18, 1301, 18, 0, 0]);
    }
}
