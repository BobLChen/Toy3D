using System.Diagnostics;
using System.Runtime.CompilerServices;
using Toy3D.Scenes;
using static Tests;

internal static class InputCases
{
    internal static void Run()
    {
        Phases();
        Compare();
        PadRelease();
        // Isolate per-thread allocation counters from the previous native physics workloads.
        Task.Factory.StartNew(MeasureFrames, CancellationToken.None, TaskCreationOptions.LongRunning,
            TaskScheduler.Default).GetAwaiter().GetResult();
    }

    private static void MeasureFrames()
    {
        foreach (int size in new[] { 64, 1024 })
        {
            var map = new InputActions();
            var bindings = Enumerable.Range(0, size).Select(i =>
                new InputBinding($"Axis{i}", $"Pad.Axis{i}", .8f, .1f, i % 4 + 1)).ToArray();
            map.Configure(bindings);
            const int frames = 16384;
            // Warm the same call sites and the same loop as the measured sample.
            RunFrames(map, frames);
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            float total = RunFrames(map, frames);
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"[input] {size} bindings, {frames} frames, {ms:F3} ms, {bytes} B, sum {total:F5}, reset {map.Axis("Axis1", 2)}");
            Check(MathF.Abs(total / frames - 0.5333333f) < .001f);
            Check(map.Axis("Axis1", 2) == 0);
            Check(bytes == 0);
        }
    }

    // Keep tier transitions in the harness out of the per-thread allocation count.
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private static float RunFrames(InputActions map, int frames)
    {
        float total = 0;
        for (int frame = 0; frame < frames; frame++)
        {
            map.Set("pad.axis0", frame % 2 == 0 ? .9f : -.9f);
            map.Delta("Pad.Axis1", .35f);
            map.Delta("PAD.AXIS1", .35f);
            map.Set("Pad.Axis2", frame % 2);
            total += map.Axis("Axis1", 2);
            map.BeginFixed();
            map.Finish();
            map.Finish();
        }
        return total;
    }

    private static void Phases()
    {
        var map = new InputActions();
        map.Configure([new("Steer", "Pad.Left"), new("Steer", "Pad.Right", -1),
            new("Mirror", "PAD.LEFT", Player: 3), new("Mirror", "Pad2.X", Player: 2),
            new("Turn", "Mouse.X"), new("Turn", "Mouse.Y", -1),
            new("Cancel", "Key.Q"), new("cancel", "key.q", -1)]);
        map.Set("Pad.Left", 1);
        map.Set("Pad.Right", 1);
        map.Set("Pad2.X", 1);
        map.Set("Key.Q", 1);
        Check(!map.Held("Steer") && map.Pressed("Steer") && map.Released("Steer"));
        Check(map.Held("Mirror", 3) && map.Held("Mirror", 2));
        Check(!map.Held("Cancel") && !map.Pressed("Cancel") && !map.Released("Cancel"));
        map.Finish();
        Check(!map.Pressed("Steer") && !map.Released("Steer"));
        map.BeginFixed();
        Check(map.Pressed("Steer") && map.Released("Steer") && map.Pressed("Mirror", 3));
        map.Finish();
        map.DisconnectPad(1);
        Check(!map.Pressed("Steer") && !map.Released("Steer") && map.Released("Mirror", 3));
        Check(map.Held("Mirror", 2));
        map.BeginFixed();
        Check(!map.Pressed("Steer") && !map.Released("Steer") && map.Released("Mirror", 3));
        map.Finish();
        map.Delta("Mouse.X", .2f);
        map.Delta("MOUSE.X", .8f);
        map.Delta("Mouse.Y", 1);
        map.BeginFixed();
        Check(map.Pressed("Turn") && map.Released("Turn"));
        map.Finish();
        map.Finish();
        Check(!map.Held("Turn") && !map.Pressed("Turn") && !map.Released("Turn"));
        map.BeginFixed();
        Check(!map.Pressed("Turn") && !map.Released("Turn"));
        map.Finish();
        map.Delta("Pad.Left", 1);
        map.DisconnectPad(1);
        map.Set("Pad.Left", 1);
        map.Finish();
        Check(map.Held("Steer"));
        map.Reset();
        Check(!map.Held("Mirror", 2) && !map.Pressed("Mirror", 3));
        map.Delta("Mouse.X", 1);
        map.Configure([new("Aim", "Mouse.X")]);
        map.Set("Mouse.X", .7f);
        map.Finish();
        Check(map.Held("Aim") && !map.Held("Turn"));
        Reject<ArgumentOutOfRangeException>(() => map.Delta("Mouse.X", float.NaN));
        Reject<InvalidDataException>(() => map.Configure(null!));
        Check(map.Held("Aim"));
    }

    private static void PadRelease()
    {
        var map = new InputActions();
        const int count = 1024, trials = 256;
        var bindings = Enumerable.Range(0, count).Select(i => new InputBinding($"Action{i}",
            i % 4 == 0 ? $"Pad.Axis{i}" : $"pAD3.Axis{i}", Player: i % 4 + 1)).ToArray();
        map.Configure(bindings);
        for (int i = count - 1; i >= 0; --i) map.Delta(bindings[i].Control, 1);
        map.DisconnectPad(3);
        map.DisconnectPad(3);
        for (int i = 0; i < count; ++i)
        {
            var b = bindings[i];
            Check(map.Held(b.Action, b.Player) == (i % 4 == 0));
            Check(map.Released(b.Action, b.Player) == (i % 4 != 0));
        }
        map.Set(bindings[^1].Control, 1);
        map.Finish();
        Check(!map.Held("Action0") && map.Held(bindings[^1].Action, bindings[^1].Player));
        map.Reset();
        Disconnect(map, bindings, 16);
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        Disconnect(map, bindings, trials);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[input] {count} controls, {trials} pad releases, {ms:F2} ms, {bytes} B");

        Check(bytes == 0);
        for (int player = 1; player <= InputActions.MaxPlayers; player++)
            Check(InputActions.PadPrefix(player) == (player == 1 ? "Pad." : $"Pad{player}."));
        Reject<ArgumentOutOfRangeException>(() => map.DisconnectPad(0));
        Reject<ArgumentOutOfRangeException>(() => map.DisconnectPad(InputActions.MaxPlayers + 1));

        [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
        static void Disconnect(InputActions map, InputBinding[] bindings, int trials)
        {
            for (int trial = 0; trial < trials; ++trial)
            {
                for (int i = bindings.Length - 1; i >= 0; --i) map.Delta(bindings[i].Control, 1);
                map.DisconnectPad(3);
                map.DisconnectPad(1);
                map.Finish();
                map.BeginFixed();
                map.Finish();
            }
        }
    }

    private static void Compare()
    {
        var rng = new Random(971);
        var map = new InputActions();
        var controls = Enumerable.Range(0, 47).Select(i => $"Control.{i}").ToArray();
        var actions = Enumerable.Range(0, 11).Select(i => $"Action{i}").ToArray();
        var bindings = Enumerable.Range(0, 384).Select(_ => new InputBinding(
            actions[rng.Next(actions.Length)], controls[rng.Next(controls.Length)], rng.NextSingle() * 4 - 2,
            rng.NextSingle() * .7f, rng.Next(1, 5))).ToArray();
        map.Configure(bindings);
        var values = controls.ToDictionary(name => name, _ => 0f);
        var groups = bindings.GroupBy(b => (b.Action, b.Player)).ToArray();
        var previous = new bool[groups.Length];
        for (int sample = 0; sample < 1024; sample++)
        {
            string name = controls[rng.Next(controls.Length)];
            float change = rng.NextSingle() * 2 - 1;
            values[name] = change;
            map.Set(name, change);
            for (int i = 0; i < groups.Length; i++)
            {
                var (action, player) = groups[i].Key;
                float sum = 0;
                foreach (var b in groups[i])
                {
                    float raw = values[b.Control];
                    sum += MathF.CopySign(Math.Max(0, MathF.Abs(raw) - b.DeadZone) / (1 - b.DeadZone), raw) * b.Scale;
                }
                bool held = MathF.Abs(sum) >= .5f;
                Check(map.Axis(action, player) == Math.Clamp(sum, -1, 1));
                Check(map.Pressed(action, player) == (!previous[i] && held));
                Check(map.Released(action, player) == (previous[i] && !held));
                previous[i] = held;
            }
            map.Finish();
            map.BeginFixed();
            map.Finish();
        }
    }
}
