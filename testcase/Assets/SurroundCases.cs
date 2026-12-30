using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class SurroundCases
{
    public static void Run()
    {
        var samples = new float[48000 * 2];
        for (int i = 0; i < 48000; ++i)
        {
            float sign = i >= 24000 && i % 2 != 0 ? -1 : 1;
            samples[2 * i] = 0.375f * sign;
            samples[2 * i + 1] = 0.125f * sign;
        }
        using var bytes = new MemoryStream();
        AudioStream.Save(bytes, new(48000, 2, samples));
        var id = Guid.NewGuid();
        using var assets = OpusCases.Memory(id, bytes.ToArray());
        using var scene = new SceneWorld();
        var listener = scene.Add<AudioListener>(scene.Create("Ears"));
        var source = scene.Add<AudioSource>(scene.Create("Source"));
        source.Sound = id;
        source.Loop = true;
        source.MinDistance = 3;
        var mixer = scene.Audio;
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(scene, assets));
        engine.Start();
        Reject<ArgumentOutOfRangeException>(() => mixer.SelectOutput("", (SpeakerLayout)1));
        Reject<ArgumentOutOfRangeException>(() => mixer.Mix([], (SpeakerLayout)0));
        Reject<ArgumentException>(() => mixer.Mix(new float[7], SpeakerLayout.Surround51));
        Check(!mixer.OutputEnabled && mixer.ActiveLayout == null);
        source.LowFrequencySend = float.NaN;
        Reject<InvalidDataException>(() => mixer.Mix(new float[8], SpeakerLayout.Surround71));
        source.LowFrequencySend = 0;

        foreach (var layout in new[] { SpeakerLayout.Surround51, SpeakerLayout.Surround71 })
        {
            source.Seek(0);
            source.Spatial = true;
            int stride = (int)layout;
            var frame = new float[stride];
            var previous = new float[stride];
            float maxError = 0;
            for (int degrees = -180; degrees <= 180; ++degrees)
            {
                float angle = float.DegreesToRadians(degrees);
                source.Node.Transform.Position = new(MathF.Sin(angle), 0, -MathF.Cos(angle));
                mixer.Mix(frame, layout);
                float power = 0;
                for (int i = 0; i < stride; ++i)
                {
                    Check(frame[i] is >= -0.00001f and <= 0.25001f);
                    if (degrees != -180) Check(Math.Abs(frame[i] - previous[i]) < 0.014f);
                    power += frame[i] * frame[i];
                }
                maxError = Math.Max(maxError, Math.Abs(power - 0.0625f));
                Check(frame[3] == 0);
                int speaker = degrees switch
                {
                    -30 => 0, 30 => 1, 0 => 2, -110 when stride == 6 => 4, 110 when stride == 6 => 5,
                    -150 when stride == 8 => 4, 150 when stride == 8 => 5,
                    -90 when stride == 8 => 6, 90 when stride == 8 => 7, _ => -1,
                };
                if (speaker >= 0) Check(Math.Abs(frame[speaker] - 0.25f) < 0.00001f);
                if (degrees == 180) Check(Math.Abs(frame[4] - frame[5]) < 0.00001f && frame[4] > 0.17f);
                frame.CopyTo(previous, 0);
            }
            Check(maxError < 0.00001f);
            source.Node.Transform.Position = Vector3.UnitZ;
            listener.Node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
            mixer.MixRealtime(frame, layout);
            Check(Math.Abs(frame[2] - 0.25f) < 0.00001f);
            listener.Node.Transform.Rotation = Quaternion.Identity;
            source.Spatial = false;
            mixer.Mix(frame, layout);
            Check(frame[0] == 0.375f && frame[1] == 0.125f && frame.Skip(2).All(x => x == 0));
            var block = new float[4096 * stride];
            source.LowFrequencySend = 0.5f;
            mixer.Mix(block, layout);
            Check(Math.Abs(block[block.Length - stride + 3] - 0.125f) < 0.0001f);
            source.Seek(0.5);
            mixer.Mix(block, layout);
            Check(Math.Abs(block[3]) < 0.0001f && Math.Abs(block[block.Length - stride + 3]) < 0.0001f);
            source.LowFrequencySend = 0;
            source.Seek(0);
            mixer.Mix(block, layout);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 32; i++) mixer.MixRealtime(block, layout);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Check(allocated == 0);
            Console.WriteLine($"[Audio] {stride} channels, 361 directions, peak power error {maxError:E3}, {allocated} B/32 blocks");
        }

        source.Seek(0);
        source.ReverbSend = 0.8f;
        var room = new float[4096 * 8];
        mixer.Mix(room, SpeakerLayout.Surround71);
        for (int i = 4; i < 8; i++) Check(Enumerable.Range(1600, 2400).Any(n => Math.Abs(room[n * 8 + i]) > 0.001f));
        Check(Enumerable.Range(0, 4096).All(i => room[8 * i + 3] == 0));
        mixer.Master = 0;
        mixer.Mix(room, SpeakerLayout.Surround71);
        Check(room.All(x => x == 0));
        source.Stop();
        Check(mixer.Voices == 0);
    }
}
