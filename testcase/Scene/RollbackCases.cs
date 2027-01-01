using System.Diagnostics;
using System.Net;
using System.Numerics;
using Toy3D.Core;
using Toy3D.Core.Reflection;
using Toy3D.Scenes;
using static Tests;

[EngineType("RollbackProbe")]
public sealed class RollbackProbe : ScriptComponent
{
    [EngineProperty] public GameObject? Runner { get; set; }
    public int Calls, Replaying;
    public float Total;

    public override void FixedUpdate(in FrameTime time)
    {
        var world = Node.Scene;
        Calls++;
        if (world.Network!.IsResimulating) Replaying++;
        float input = Runner!.Transform.Position.X;
        Total += input;
        Node.Get<RigidBody>()!.AddForce(new(input, 0, 0));
        if (input > 0.25f) world.Entities.Create();
    }
}

internal static class RollbackCases
{
    private const double Step = 1.0 / 60;
    private sealed class Round : IDisposable
    {
        private readonly SceneWorld _initial;
        private readonly EngineHost _server = new(), _client = new();
        public readonly SceneWorld Client;
        public readonly Multiplayer Transport, Guest;
        public readonly Multiplayer.RollbackServer Module;
        public SceneWorld World => Module.World;

        public Round(SceneWorld source)
        {
            byte[] scene = source.Serialize();
            _initial = SceneWorld.Deserialize(scene, source.Schema);
            Client = SceneWorld.Deserialize(scene, source.Schema);
            Transport = Multiplayer.Host(_initial, new(IPAddress.Loopback, 0));
            Module = new(Transport, 600);
            _server.Add(Module);
            _server.Start();
            Guest = Multiplayer.Connect(Client, Transport.Endpoint);
            _client.Add(new SceneSimulation(Client, network: Guest));
            _client.Start();
        }

        public void Send(int tick)
        {
            Client.Input.Set("Key.D", tick > 1 && tick % 32 is >= 2 and <= 20 ? 1 : 0);
            Client.Input.Set("Key.A", tick % 32 >= 21 ? 1 : 0);
            Client.Input.Set("Key.ShiftLeft", tick % 9 == 3 ? 1 : 0);
            _client.Tick(Step);
        }

        public void Advance() => _server.Tick(Step);
        public void Dispose()
        {
            _client.Dispose();
            Guest.Dispose();
            Client.Dispose();
            _server.Dispose();
            Transport.Dispose();
            _initial.Dispose();
        }
    }

    public static void Run()
    {
        using var seed = new SceneWorld();
        seed.Schema.Types.Register<RollbackProbe>();
        seed.Settings.Gravity = default;
        var actor = seed.Create("Runner");
        seed.Add<CharacterMotor>(actor).Layers = 0;
        seed.Add<Collider>(actor).Size = new(0.12f);
        seed.Add<RigidBody>(actor).IsKinematic = true;
        seed.Add<NetworkTransform>(actor).PlayerSlot = 1;
        var goal = seed.Create("Pickup");
        goal.Transform.Position = new(0.36f, 0, 0);
        var trigger = seed.Add<Collider>(goal);
        trigger.IsTrigger = true;
        trigger.Size = new(0.16f);
        seed.Add<Collectible>(goal);
        seed.Add<NetworkTransform>(goal);
        var ball = seed.Create("Ball");
        ball.Transform.Position = new(0, 4, 0);
        seed.Add<Collider>(ball).Shape = ColliderShape.Sphere;
        seed.Add<RigidBody>(ball);
        seed.Add<NetworkTransform>(ball);
        seed.Add<RollbackProbe>(ball).Runner = actor;
        var spin = seed.Create("Idle animation");
        seed.Add<Spin>(spin);
        using var reference = new Round(seed);
        using var late = new Round(seed);
        Reject<ArgumentOutOfRangeException>(() => new Multiplayer.RollbackServer(late.Transport, 0));
        Reject<ArgumentOutOfRangeException>(() => new Multiplayer.RollbackServer(late.Transport, 3601));
        Reject<ArgumentException>(() => new Multiplayer.RollbackServer(late.Guest, 60));
        var running = late.World;
        using var duplicate = new EngineHost();
        duplicate.Add(late.Module);
        Reject<InvalidOperationException>(duplicate.Start);
        Check(late.World == running);
        long replayTime = 0;
        int delivered = 0;
        for (int tick = 1; tick <= 241; tick++)
        {
            reference.Send(tick);
            reference.Advance();
            if ((tick - 1) % 8 == 0)
                while (delivered < tick) late.Send(++delivered);
            var old = late.World;
            int before = late.Module.Corrections;
            long start = Stopwatch.GetTimestamp();
            late.Advance();
            if (before != late.Module.Corrections)
            {
                replayTime += Stopwatch.GetTimestamp() - start;
                Check(!old.Physics.Loaded && old.EntityCount == 0);
                Check(late.Module.Corrections == before + 1 && !late.World.Network!.IsResimulating);
            }
            if (tick == 8)
            {
                Check(late.World.Find<GameObject>(goal.Id)!.Active);
                Check(!reference.World.Find<GameObject>(goal.Id)!.Active);
                Check(late.World.EntityCount == 0 && reference.World.EntityCount > 0);
            }
            if (delivered != tick) continue;
            Check(late.World.Physics.Steps == tick && reference.World.Physics.Steps == tick);
            Check(late.World.EntityCount == reference.World.EntityCount);
            Check(late.World.SimulationTime == reference.World.SimulationTime);
            foreach (var item in seed.Nodes)
            {
                var x = reference.World.Find<GameObject>(item.Id)!;
                var y = late.World.Find<GameObject>(item.Id)!;
                Check(x.Active == y.Active && x.Transform.Local == y.Transform.Local);
                if (x.Get<RigidBody>() is { } rb) Check(rb.LinearVelocity == y.Get<RigidBody>()!.LinearVelocity);
            }
            var a = reference.World.Find<GameObject>(ball.Id)!.Get<RollbackProbe>()!;
            var b = late.World.Find<GameObject>(ball.Id)!.Get<RollbackProbe>()!;
            Check(a.Total == b.Total && b.Calls == tick);
            Check(a.Replaying == 0 && (tick == 1 || b.Replaying > 0));
        }
        Check(GuestSynced() && late.Transport.Snapshots == reference.Transport.Snapshots);
        Check(reference.Module.Corrections == 0 && late.Module.Corrections >= 25 && late.Module.Resyncs == 0);
        Check(late.World.Find<GameObject>(ball.Id)!.Transform.Position.X > 0.1f && late.World.EntityCount > 100);
        Check(actor.Transform.Position == Vector3.Zero && goal.Active && seed.EntityCount == 0);
        Console.WriteLine($"[Rollback] {late.Module.Corrections} batches · {late.Module.ReplayedTicks} replayed steps · " +
            $"{replayTime * 1000.0 / Stopwatch.Frequency:F2} ms including teardown");
        for (int i = 0; i < 14; i++) late.Advance();
        int prior = late.Module.Corrections;
        late.Send(++delivered);
        late.Advance();
        Check(late.Module.Resyncs == 1 && late.Module.Corrections == prior);
        var retired = late.World;
        late.Dispose();
        Check(!retired.Physics.Loaded && retired.EntityCount == 0);
        Reject<InvalidOperationException>(() => _ = late.Module.World);

        bool GuestSynced() => !late.Client.Find<GameObject>(goal.Id)!.Active && late.Guest.LocalSlot == 1 &&
            late.Guest.LastAcknowledged > 210 && late.Guest.Snapshots > 60;
    }
}
