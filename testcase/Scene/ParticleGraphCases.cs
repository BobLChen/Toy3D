using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class ParticleGraphCases
{
    public static void Run()
    {
        Validation();
        Evolve();
        Expressions();
        Capacity();
        Storage();
        Growth();
    }

    private static ParticleEmitter Create(SceneWorld scene)
    {
        var e = scene.Add<ParticleEmitter>(scene.Create("Emitter"));
        e.Lifetime = 2;
        e.Rate = e.Spread = 0;
        e.LaunchVelocity = e.Acceleration = Vector3.Zero;
        e.StartColor = e.EndColor = Vector4.One;
        e.StartSize = e.EndSize = 1;
        return e;
    }

    private static void Tick(ParticleEmitter e, double seconds) => e.Update(new FrameTime(0, seconds, 0, 0, 0));

    private static void Validation()
    {
        using var scene = new SceneWorld();
        var emitter = Create(scene);
        emitter.SetGraph(ParticleGraph.Halo());
        var valid = emitter.GetGraph();
        Reject<InvalidDataException>(() => emitter.SetGraph([.. valid, valid[0]]));
        Reject<InvalidDataException>(() => emitter.SetGraph([.. valid, new(25, ParticleOp.Tint, 1, 1)]));
        Reject<InvalidDataException>(() => emitter.SetGraph([new(2, ParticleOp.Size, 1, 1, 3)]));
        Reject<InvalidDataException>(() => emitter.SetGraph([new(1, ParticleOp.Mix, 0, 0, 1)]));
        Reject<InvalidDataException>(() => emitter.SetGraph([new(1, ParticleOp.Mix, 0, 0, 2), new(2, ParticleOp.Add, 0, 0, 1)]));
        Reject<InvalidDataException>(() => emitter.SetGraph([new(1, ParticleOp.Size, 0, 0), new(2, ParticleOp.Add, 0, 0, 1)]));
        Reject<InvalidDataException>(() => emitter.SetGraph([new(1, (ParticleOp)99, 0, 0)]));
        Reject<InvalidDataException>(() => emitter.SetGraph([new(1, ParticleOp.Ring, 0, float.NaN)]));
        Reject<InvalidDataException>(() => emitter.SetGraph([new(1, ParticleOp.Constant, 0, 0, Value: new(float.NaN))]));
        Reject<InvalidDataException>(() => emitter.SetGraph([new(1, ParticleOp.Constant, 0, 0, Value: new(10001))]));
        Reject<InvalidDataException>(() => emitter.SetGraph([new(1, ParticleOp.Random, 0, 0, 0, 1)]));
        Reject<InvalidDataException>(() => emitter.SetGraph([new(65, ParticleOp.Phase, 0, 0)]));
        Check(emitter.GetGraph().SequenceEqual(valid));
        var bytes = scene.Serialize();
        using var loaded = SceneWorld.Deserialize(bytes);
        Check(loaded.Find<ParticleEmitter>(emitter.Id)!.GetGraph().SequenceEqual(valid));
        var doc = JsonNode.Parse(bytes)!;
        var data = doc["objects"]!.AsArray().Single(n => n!["id"]!.GetValue<Guid>() == emitter.Id)!["data"]!.AsObject();
        data["Connections"]!.AsArray().RemoveAt(0);
        Reject<InvalidDataException>(() => SceneWorld.Deserialize(JsonSerializer.SerializeToUtf8Bytes(doc)));
        var many = Enumerable.Range(1, 64).Select(i => new ParticleNode(i, ParticleOp.OneMinus, i, 0, i - 1)).ToArray();
        many[^1] = many[^1] with { Operation = ParticleOp.Size };
        emitter.SetGraph(many);
        Reject<InvalidDataException>(() => emitter.SetGraph([.. many, new(65, ParticleOp.Position, 0, 0)]));
        emitter.Start();
        Check(emitter.UpdateInstructions == 64 && emitter.GraphParticleBytes == 0);
        emitter.Emit(1);
        Check(emitter.Appearance(0).Size == 1);
        Reject<InvalidOperationException>(() => emitter.SetGraph([]));
        emitter.Stop();
        Reject<ArgumentOutOfRangeException>(() => emitter.Appearance(0));
    }

    private static void Evolve()
    {
        using var scene = new SceneWorld();
        var e = Create(scene);
        e.Node.Transform.Position = new(2, 3, 4);
        e.Node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1.2f);
        e.SetGraph([new(25, ParticleOp.Speed, 0, 0), .. ParticleGraph.Halo().Reverse()]);
        e.Start();
        Check(e.SpawnInstructions == 6 && e.UpdateInstructions == 7);
        e.Emit(256);
        Check(e.GraphParticleBytes == e.Capacity * 20);
        var initial = e.Live.ToArray();
        for (int i = 0; i < initial.Length; ++i)
        {
            var p = initial[i];
            var offset = p.Position - e.Node.Transform.Position;
            Check(Math.Abs(offset.Length() - 0.75f) < 1e-5 && p.Previous == p.Position);
            Check(Math.Abs(p.Velocity.Length() - 1) < 1e-5 && Math.Abs(Vector3.Dot(offset, p.Velocity)) < 1e-5);
            Check(e.Appearance(i) == (1, new Vector4(0.15f, 3, 4, 1)));
        }
        Tick(e, 1.8);
        Check(e.Live.Length is > 75 and < 180);
        foreach (var p in e.Live)
        {
            Check(Vector3.Distance(p.Position, p.Previous + 1.8f * p.Velocity) < 1e-5);
            Check(initial.Any(source => source.Position == p.Previous && source.Spin == p.Spin));
        }
        for (int i = 0; i < e.Live.Length; ++i)
        {
            float phase = 1.8f / e.Live[i].Lifetime;
            var (size, tint) = e.Appearance(i);
            Check(Math.Abs(size - (1 - phase)) < 1e-6);
            Check(Vector4.Distance(tint, Vector4.Lerp(new(0.15f, 3, 4, 1), new(4, 0.5f, 2, 1), phase)) < 1e-5);
        }
        e.Stop();
        Check(e.GraphParticleBytes == 0 && e.SpawnInstructions == 0);
        e.SetGraph(ParticleGraph.Halo());
        e.Start();
        e.Emit(256);
        for (int i = 0; i < initial.Length; i++) Check(e.Live[i].Equals(initial[i]));
        e.Stop();
        e.SetGraph([new(1, ParticleOp.Direction, 0, 0), new(2, ParticleOp.Impulse, 0, 0, 1)]);
        e.Start();
        e.Emit(1);
        Check(e.GraphParticleBytes == 0 && e.UpdateInstructions == 0 && e.Appearance(0) == (1, Vector4.One));
        e.Stop();
    }

    private static void Expressions()
    {
        using var scene = new SceneWorld();
        var e = Create(scene);
        e.LaunchVelocity = Vector3.UnitY;
        e.SetGraph([
            new(1, ParticleOp.Constant, 0, 0, Value: new(2)),
            new(2, ParticleOp.Drag, 0, 0, 1),
            new(3, ParticleOp.Spin, 0, 0, 1),
            new(4, ParticleOp.Age, 0, 0),
            new(5, ParticleOp.Sine, 0, 0, 4),
            new(6, ParticleOp.Smooth, 0, 0, 5),
            new(7, ParticleOp.Velocity, 0, 0),
            new(8, ParticleOp.Normalize, 0, 0, 7),
            new(9, ParticleOp.Add, 0, 0, 8, 1),
            new(10, ParticleOp.Force, 0, 0, 9),
            new(11, ParticleOp.Size, 0, 0, 6),
            new(12, ParticleOp.Random, 0, 0),
            new(13, ParticleOp.Tint, 0, 0, 12),
        ]);
        e.Start();
        e.Emit(256);
        var initial = e.Live.ToArray();
        Check(e.GraphParticleBytes == e.Capacity * 36);
        var colors = initial.Select((_, i) => e.Appearance(i).Tint).ToArray();
        Tick(e, 0.2);
        var f = MathF.Sin(0.2f);
        for (int i = 0; i < initial.Length; ++i)
        {
            var p = e.Live[i];
            var v = Vector3.UnitY * MathF.Exp(-0.4f);
            Check(Vector3.Distance(p.Velocity, v + new Vector3(2, 3, 2) * 0.2f) < 1e-5f);
            Check(Math.Abs(p.Angle - initial[i].Angle - (p.Spin + 2) * 0.2f) < 1e-5);
            Check(Math.Abs(e.Appearance(i).Size - f * f * (3 - 2 * f)) < 1e-6);
            Check(e.Appearance(i).Tint == colors[i] && colors[i].X is >= 0 and <= 1);
        }
        Tick(e, 1.6);
        for (int i = 0; i < e.Live.Length; ++i)
        {
            float spin = e.Live[i].Spin;
            int source = Array.FindIndex(initial, p => p.Spin == spin);
            Check(e.Appearance(i).Tint == colors[source]);
        }
        e.Stop();
    }

    private static void Growth()
    {
        using var scene = new SceneWorld();
        ParticleEmitter Start(int capacity)
        {
            var emitter = Create(scene);
            emitter.Capacity = capacity;
            emitter.Spread = .8f;
            emitter.SetGraph([
                new(1, ParticleOp.Age, 0, 0),
                new(2, ParticleOp.Size, 0, 0, 1),
                new(3, ParticleOp.Random, 0, 0),
                new(4, ParticleOp.Tint, 0, 0, 3),
            ]);
            emitter.Start();
            return emitter;
        }

        var sparse = Start(65536);
        Check(sparse.CpuParticleBytes == 0 && scene.GetCpuParticleStatistics() == default);
        sparse.Emit(149);
        Console.WriteLine($"[CPU particle growth] 149 of {sparse.Capacity}, {sparse.CpuParticleBytes} B, {sparse.GraphParticleBytes} B graph");
        Check(sparse.CpuParticleBytes == 256 * 88 && sparse.GraphParticleBytes == 256 * 36);
        Check(scene.GetCpuParticleStatistics() == new CpuParticleStatistics(149, 256 * 88, 256 * 36));
        var device = Create(scene);
        device.Simulation = ParticleSimulation.Gpu;
        device.Start();
        device.Emit(500);
        Check(device.GpuSlots == device.Capacity && sparse.GpuSlots == 0);
        sparse.Stop();
        Check(sparse.CpuParticleBytes == 0 && scene.GetCpuParticleStatistics() == default);
        device.Stop();
        Check(device.GpuSlots == 0);

        const int capacity = 1301;
        var growing = Start(capacity);
        var reference = Start(capacity);
        reference.Emit(int.MaxValue);
        foreach (int expected in new[] { 1, 2, 17, 149, 256, 257, 901, capacity })
        {
            growing.Emit(expected - growing.Live.Length);
            int slots = Math.Min(capacity, (int)BitOperations.RoundUpToPowerOf2((uint)expected));
            Check(growing.CpuParticleBytes == slots * 88 && growing.Live.Length == expected);
            Compare();
        }
        Tick(growing, 1.8);
        Tick(reference, 1.8);
        Check(growing.Live.Length == reference.Live.Length && growing.Live.Length is > 0 and < capacity);
        Compare();
        long before = GC.GetAllocatedBytesForCurrentThread();
        growing.Emit(int.MaxValue);
        Check(GC.GetAllocatedBytesForCurrentThread() == before && growing.Live.Length == capacity);
        reference.Emit(int.MaxValue);
        Tick(growing, .01);
        Tick(reference, .01);
        Compare();
        growing.Stop();
        reference.Stop();

        void Compare()
        {
            var usage = scene.GetCpuParticleStatistics();
            Check(usage.Live == growing.Live.Length + reference.Live.Length &&
                usage.ReservedBytes == growing.CpuParticleBytes + reference.CpuParticleBytes &&
                usage.GraphBytes == growing.GraphParticleBytes + reference.GraphParticleBytes);
            for (int i = 0; i < growing.Live.Length; i++)
            {
                var p = growing.Live[i];
                var other = reference.Live[i];
                Check(p.Position == other.Position && p.Velocity == other.Velocity && p.Spin == other.Spin);
                Check(growing.Appearance(i) == reference.Appearance(i));
            }
        }
    }

    private static void Storage()
    {
        using var scene = new SceneWorld();
        var e = Create(scene);
        e.Capacity = e.Burst = 65536;
        e.Lifetime = 20;
        e.SetGraph([
            new(1, ParticleOp.Constant, 0, 0, Value: new(2, 3, 4, 5)),
            new(2, ParticleOp.Constant, 0, 0, Value: new(3)),
            new(3, ParticleOp.Multiply, 0, 0, 1, 2),
            new(4, ParticleOp.Add, 0, 0, 3, 1),
            new(5, ParticleOp.Tint, 0, 0, 4),
            new(6, ParticleOp.Size, 0, 0, 3),
            new(7, ParticleOp.Force, 0, 0, 4),
            new(8, ParticleOp.Spin, 0, 0, 1),
            new(9, ParticleOp.Random, 0, 0), // disconnected
        ]);
        e.Start();
        Check(e.Appearance(0) == (6, new Vector4(8, 12, 16, 20)));
        Tick(e, 0.25);
        Check(e.Live[0].Velocity == new Vector3(2, 3, 4) && e.Live[0].Position == new Vector3(0.25f, 0.375f, 0.5f));
        for (int i = 0; i < 8; i++) Tick(e, 1.0 / 60);
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 32; i++) Tick(e, 1.0 / 60);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds / 32;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Particles] constant outputs, {e.GraphParticleBytes / 1024} KB additional pool, {ms:F3} ms/tick, {allocated} B");
        Check(e.GraphParticleBytes == 0);
        Check(e.Appearance(65535) == (6, new Vector4(8, 12, 16, 20)) && allocated == 0);
        e.Stop();

        e.Capacity = e.Burst = 257;
        e.Lifetime = 1;
        e.SetGraph([
            new(1, ParticleOp.Direction, 0, 0),
            new(2, ParticleOp.Force, 0, 0, 1),
            new(3, ParticleOp.Age, 0, 0),
            new(4, ParticleOp.Drag, 0, 0, 3),
            new(5, ParticleOp.Constant, 0, 0, Value: new(2)),
            new(6, ParticleOp.Tint, 0, 0, 5),
        ]);
        e.Start();
        Check(e.GraphParticleBytes == e.Capacity * 16 && e.Appearance(0).Tint == new Vector4(2));
        float speed = 0, age = 0;
        for (int i = 0; i < 9; ++i)
        {
            Tick(e, 0.1);
            age += 0.1f;
            speed = speed * MathF.Exp(-age * 0.1f) + 0.1f;
            foreach (ref readonly var p in e.Live)
                Check(Math.Abs(p.Velocity.Y - speed * p.Spin / 6) < 1e-5f);
        }
        Check(e.Live.Length is > 0 and < 257);
        e.Stop();
        Check(e.GraphParticleBytes == 0);

        // A dynamic force needs the current origin but no per-particle appearance storage.
        e.SetGraph([new(1, ParticleOp.Position, 0, 0), new(2, ParticleOp.Force, 0, 0, 1)]);
        e.Start();
        e.Node.Transform.Position = new(20, 0, 0);
        Tick(e, 0.25);
        Check(e.GraphParticleBytes == 0 && e.Live[0].Velocity == new Vector3(-5, 0, 0));
        e.Stop();
    }

    private static void Capacity()
    {
        using var scene = new SceneWorld();
        var e = Create(scene);
        e.SetGraph(ParticleGraph.Vortex());
        e.Capacity = e.Burst = 65536;
        e.Lifetime = 30;
        e.Start();
        for (int i = 0; i < 8; ++i) Tick(e, 1.0 / 60);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 32; ++i) Tick(e, 1.0 / 60);
        var elapsed = Stopwatch.GetElapsedTime(start);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Particles] {e.Live.Length} particles, {e.UpdateInstructions} instructions, {e.GraphParticleBytes / 1024} KB additional pool, " +
            $"{elapsed.TotalMilliseconds / 32:F3} ms/tick, {allocated} B over 32 ticks");
        Check(e.GraphParticleBytes == 65536 * sizeof(float) && e.Live.Length == e.Capacity && allocated == 0);
        foreach (ref readonly var p in e.Live) Check(float.IsFinite(p.Position.LengthSquared()) && p.Velocity.Length() > 0);
        e.Stop();
    }
}
