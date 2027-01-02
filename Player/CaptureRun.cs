using System.Diagnostics;
using RuntimeProfiling;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Toy3D.Scenes;
using Toy3D.Vulkan;

namespace Toy3D;

// Only an explicit capture run can change the window, force collection or stop the demo.
internal sealed class CaptureRun(int frameCount, bool exercise)
{
    private readonly Stopwatch _elapsed = Stopwatch.StartNew();
    private long _previousFrame;
    public string? RenderDocPath { get; private init; }
    public bool Due(long presented) => RenderDocPath != null && presented == frameCount - 1;

    public static void ReportNetwork(NetworkStatistics stats) =>
        Console.WriteLine($"[Traffic] {stats.SentBytes} B sent · {stats.ReceivedBytes} B received · " +
            $"{stats.PacketBufferBytes} B buffers · {stats.PendingWrites} pending writes · " +
            $"{stats.EncodedSnapshots} encoded · {stats.DeferredSnapshots} deferred · {stats.ReplayedCommands} replayed commands");

    public static void ReportPhysics(PhysicsStepStatistics stats) =>
        Console.WriteLine($"[PhysX] Step {stats.Step} · {stats.Actors} actors · {stats.DynamicBodies} dynamic · " +
            $"{stats.SleepingBodies} asleep · {stats.Joints} joints · {stats.TouchingPairs} pairs · {stats.PairChanges} changes · " +
            $"sync {stats.SyncMilliseconds:F3} ms · simulate {stats.SimulationMilliseconds:F3} ms · " +
            $"read {stats.ReadBackMilliseconds:F3} ms · dispatch {stats.DispatchMilliseconds:F3} ms · total {stats.TotalMilliseconds:F3} ms");

    public static void ReportAudio(AudioStatistics stats) =>
        Console.WriteLine($"[Mixer] {stats.Voices} voices · {stats.Streams} streams · " +
            $"{stats.ResidentSampleBytes} B samples · {stats.StreamBufferBytes} B pages · " +
            $"{stats.ReverbBufferBytes} B reverb · {stats.BinauralBufferBytes} B binaural · " +
            $"{stats.StarvedVoiceFrames} starved voice frames · {stats.DeviceFrames} device frames");

    public static void ReportParticles(CpuParticleStatistics cpu, ParticleStatistics gpu) =>
        Console.WriteLine($"[Particles] {cpu.Live} CPU live · {cpu.ReservedBytes} B CPU pool ({cpu.GraphBytes} B graph) · " +
            $"{gpu.Slots} GPU slots · {gpu.Dispatches} dispatches · {gpu.Steps} steps · " +
            $"{gpu.UploadedBytes} B uploaded · {gpu.DeviceBytes} B device");

    public static CaptureRun? Parse(string[] args)
    {
        if (args.Length == 0)
        {
            return null;
        }
        if (args is ["--renderdoc", var number, var file] && int.TryParse(number, out int capture) &&
            capture is >= 1 and <= 216000)
        {
            string path = RenderDocCapture.CheckDestination(file);
            RenderDocCapture.Enable();
            return new(capture, false) { RenderDocPath = path };
        }
        if (args is not (["--profile-frames", _] or ["--profile-frames", _, "--exercise"]) ||
            !int.TryParse(args[1], out var frames) || frames is < 1 or > 216000)
        {
            throw new ArgumentException("Usage: Toy3D [--showcase | --triangle | --demo | --project folder [--list-scenes | --scene relative] | --scene path] [--split [stacked]] [--no-ui] [--allocator tlsf|first-fit|linear|buddy] [-DKEYWORD ...] [--profile-frames 1..216000 [--exercise] | --renderdoc 1..216000 new.rdc]");
        }
        return new(frames, args.Length == 3);
    }

    public void Advance(IWindow window, long frame, Profiler profiler)
    {
        if (frame >= frameCount || _elapsed.Elapsed.TotalSeconds > 30 + frameCount / 10.0)
        {
            window.Close();
            return;
        }
        if (!exercise || frame == _previousFrame)
        {
            return;
        }
        _previousFrame = frame;
        if (frame == frameCount / 4)
        {
            window.Size = new Vector2D<int>(800, 480);
        }
        if (frame == frameCount / 2)
        {
            window.Size = new Vector2D<int>(960, 540);
        }
        if (frame == frameCount / 3 || frame == frameCount * 2 / 3)
        {
            using var stage = profiler.Begin("ExerciseGC");
            GC.Collect(frame == frameCount / 3 ? GC.MaxGeneration : 0, GCCollectionMode.Forced, true, true);
        }
    }
}
