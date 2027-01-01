using System.Diagnostics;
using System.Numerics;
using Toy3D.Scenes;
using static Tests;

internal static class CrowdCases
{
    private readonly record struct Sample(CharacterMotor Motor, Vector2 Position, Vector2 Velocity, float Horizon);

    public static void Run()
    {
        var crowd = new NavigationCrowd();
        using var world = new SceneWorld();
        var scripts = new List<ScriptComponent>();
        var motors = new List<CharacterMotor>();
        for (int i = 0; i < 2048; i++)
        {
            var node = world.Create("Walker");
            var motor = world.Add<CharacterMotor>(node);
            motor.PlayerInput = false;
            motor.Speed = 3;
            motors.Add(motor);
            scripts.Add(world.Add<NavigationAgent>(node));
        }
        MeasureLayout("column", i => new(-4, 0, (i - 1024) * 1.75f));
        MeasureLayout("square", i => new((i % 64 - 32) * 2, 0, (i / 64 - 16) * 2));
        MeasureLayout("cross traffic", i => new((i % 64 - 32) * 2, 0, (i / 64 - 16) * 2), true);
        MeasureLayout("variable flow", i => new((i % 64 - 32) * 2, 0, (i / 64 - 16) * 2), varying: true);
        MeasureLayout("variable column", i => new(-4, 0, (i - 1024) * 1.75f), varying: true);
        motors[0].Speed = 180;
        MeasureLayout("one sprinter", i => new((i % 64 - 32) * 2, 0, (i / 64 - 16) * 2));
        scripts.RemoveRange(193, scripts.Count - 193);

        var random = new Random(1045);
        var samples = new List<Sample>();
        // Pair up fast and slow walkers just inside/outside first contact at the
        // horizon. Place cells on both sides of the origin and repeat after a shift.
        int turned = 0;
        foreach (float time in new[] { .1f, .7f, 3f })
        foreach (float shift in new[] { 0f, -65536f })
        foreach (bool mixed in new[] { false, true })
        {
            samples.Clear();
            for (int i = 0; i < scripts.Count; i++)
            {
                int pair = i / 2;
                bool other = i % 2 != 0;
                var agent = (NavigationAgent)scripts[i];
                var motor = motors[i];
                float ahead = pair % 2 == 0 ? 5 : 40;
                float incoming = (pair % 3) switch { 0 => 0, 1 => 1, _ => 96 };
                motor.Speed = other ? incoming : ahead;
                motor.Intent = other ? -Vector2.UnitX : Vector2.UnitX;
                agent.PredictionSeconds = other && mixed ? .1f : time;
                float gap = (ahead + incoming) * time + .78f + (pair % 5 - 2) * .007f;
                var p = new Vector3(shift + (other ? gap : 0), 0, (pair - 48) * 16);
                agent.Node.Transform.Position = p;
                samples.Add(new(motor, new(p.X, -p.Z), motor.Intent * motor.Speed, agent.PredictionSeconds));
            }
            Verify();
            for (int i = 0; i < scripts.Count; i += 2)
                if (Vector2.DistanceSquared(motors[i].Intent, Vector2.UnitX) > 1e-4f) turned++;
        }
        Check(turned > 0);
        for (int trial = 0; trial < 20; trial++)
        {
            if (trial == 18) scripts.RemoveRange(24, scripts.Count - 24);
            samples.Clear();
            for (int i = 0; i < scripts.Count; i++)
            {
                var agent = (NavigationAgent)scripts[i];
                var motor = motors[i];
                agent.PredictionSeconds = .1f + random.NextSingle() * 2.9f;
                agent.Avoidance = i % 7 != 1;
                motor.PlayerInput = i % 29 == 3;
                motor.Enabled = i % 11 != 4;
                agent.Enabled = i % 17 != 8;
                agent.Node.Active = i % 13 != 5;
                motor.Speed = i == 0 ? 80 : i % 9 == 6 ? 0 : random.NextSingle() * 5;
                motor.Height = 1.5f + random.NextSingle();
                motor.Radius = .05f + random.NextSingle() * .6f;
                motor.Intent = i % 5 == 2 ? Vector2.Zero : Vector2.Normalize(new Vector2(random.NextSingle() - .5f, random.NextSingle() - .5f));
                var p = new Vector3(random.NextSingle() * 44 - 22, random.Next(3) * 2, random.NextSingle() * 44 - 22);
                if (trial == 0) p.X = 0;
                if (trial == 2)
                {
                    p.X = MathF.Floor(p.X / 4) * 4;
                    p.Z = MathF.BitDecrement(MathF.Floor(p.Z / 4) * 4);
                }
                if (trial == 3) p += new Vector3(-50000, 0, 20000);
                if (trial == 4)
                {
                    motor.Speed = i == 0 ? 85 : 3;
                    motor.Intent = i == 0 ? -Vector2.UnitX : Vector2.UnitX;
                }
                if (trial == 1) p = new(i % 8 - 4, .5f, i % 16 - 9);
                agent.Node.Transform.Position = p;
                if (motor.PlayerInput || !motor.Enabled || !agent.Enabled || !agent.Node.Active) continue;
                samples.Add(new(motor, new(p.X, -p.Z), motor.Intent * motor.Speed,
                    agent.Avoidance ? agent.PredictionSeconds : 0));
            }
            Verify();
        }
        crowd.Clear();

        void Verify()
        {
            samples.Sort(static (a, b) => a.Position.X.CompareTo(b.Position.X));
            var expected = samples.Select(a => Reference(a, samples)).ToArray();
            crowd.Resolve(scripts);
            for (int i = 0; i < samples.Count; i++)
                Check(Vector2.DistanceSquared(expected[i], samples[i].Motor.Intent) < 1e-10f);
        }

        void MeasureLayout(string name, Func<int, Vector3> position, bool cross = false, bool varying = false)
        {
            for (int i = 0; i < scripts.Count; i++) motors[i].Node.Transform.Position = position(i);
            int tick = 0;
            void Step()
            {
                for (int i = 0; i < motors.Count; i++)
                {
                    var direction = cross && i % 3 == 2 ? -Vector2.UnitY : Vector2.UnitY;
                    motors[i].Intent = varying ? new Vector2((i % 5 - 2) * .05f, .69f + (tick + i * 7) % 23 * .012f) : direction;
                }
                tick++;
                crowd.Resolve(scripts);
            }
            for (int i = 0; i < 8; i++) Step();
            Span<double> timings = stackalloc double[11];
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < timings.Length; i++)
            {
                long start = Stopwatch.GetTimestamp();
                Step();
                timings[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            timings.Sort();
            Console.WriteLine($"[crowd] {scripts.Count} agents, {name}, median {timings[5]:F3} ms, {bytes} B / 11 steps");
            Check(bytes == 0);
        }
    }

    // Deliberately test every pair, including distant actors. Do not
    // share broad-phase bounds, buckets or candidate selection with the solver.
    private static Vector2 Reference(Sample a, List<Sample> agents)
    {
        if (a.Horizon == 0 || a.Velocity.LengthSquared() < 1e-8f) return a.Motor.Intent;
        var best = a.Velocity;
        float score = float.PositiveInfinity;
        for (int choice = 0; choice <= 17; choice++)
        {
            float angle = ((choice + 1) / 2) * MathF.PI / 16 * (choice % 2 == 0 ? 1 : -1);
            var turn = choice == 17 ? Vector2.Zero : new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            var v = a.Velocity * turn.X + new Vector2(-a.Velocity.Y, a.Velocity.X) * turn.Y;
            float cost = 1 - turn.X + (turn.Y > 0 ? .015f : 0);
            foreach (var b in agents)
            {
                if (a.Motor == b.Motor || Math.Abs(a.Motor.Node.World.Translation.Y - b.Motor.Node.World.Translation.Y) >=
                    (a.Motor.Height + b.Motor.Height) * .5f) continue;
                var delta = b.Position - a.Position;
                var relative = v - b.Velocity;
                float closing = Vector2.Dot(relative, delta);
                if (closing <= 0) continue;
                float t = Math.Min(a.Horizon, closing / relative.LengthSquared());
                float distance = (delta - t * relative).Length();
                float radius = a.Motor.Radius + b.Motor.Radius + .08f;
                if (distance < radius) cost += (1 - distance / radius) * 6 + (1 - t / a.Horizon) * .5f;
            }
            if (cost < score) { score = cost; best = v; }
        }
        return best / a.Motor.Speed;
    }
}
