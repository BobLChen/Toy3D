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

        foreach (var layout in new[] { SpeakerLayout.Surround51, SpeakerLayout.Surround71, SpeakerLayout.Surround714 })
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
                    -150 when stride >= 8 => 4, 150 when stride >= 8 => 5,
                    -90 when stride >= 8 => 6, 90 when stride >= 8 => 7, _ => -1,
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

        Elevation(mixer, source, listener);
        source.Spatial = false;
        source.Seek(0);
        source.ReverbSend = 0.8f;
        var room = new float[4096 * 8];
        mixer.Mix(room, SpeakerLayout.Surround71);
        for (int i = 4; i < 8; i++) Check(Enumerable.Range(1600, 2400).Any(n => Math.Abs(room[n * 8 + i]) > 0.001f));
        Check(Enumerable.Range(0, 4096).All(i => room[8 * i + 3] == 0));
        var heightRoom = new float[4096 * 12];
        mixer.Mix(heightRoom, SpeakerLayout.Surround714);
        for (int i = 4; i < 12; i++)
            Check(Enumerable.Range(1600, 2400).Any(n => Math.Abs(heightRoom[n * 12 + i]) > 0.001f));
        Check(Enumerable.Range(0, 4096).All(i => heightRoom[12 * i + 3] == 0));
        mixer.Master = 0;
        mixer.Mix(room, SpeakerLayout.Surround71);
        Check(room.All(x => x == 0));
        source.Stop();
        Check(mixer.Voices == 0);
    }

    private static void Elevation(AudioMixer mixer, AudioSource source, AudioListener listener)
    {
        const SpeakerLayout layout = SpeakerLayout.Surround714;
        source.Spatial = true;
        source.Seek(0);
        var frame = new float[12];
        var previous = new float[12];
        float error = 0;
        int count = 0;
        for (int azimuth = -180; azimuth <= 180; azimuth += 3)
        {
            var (x, z) = MathF.SinCos(float.DegreesToRadians(azimuth));
            for (int elevation = -90; elevation <= 90; ++elevation)
            {
                var (y, r) = MathF.SinCos(float.DegreesToRadians(elevation));
                source.Node.Transform.Position = new(x * r, y, -z * r);
                mixer.Mix(frame, layout);
                count++;
                float bed = 0, top = 0;
                for (int i = 0; i < 12; i++)
                {
                    if (i < 8) bed += frame[i] * frame[i];
                    else top += frame[i] * frame[i];
                    if (elevation > -89) Check(Math.Abs(previous[i] - frame[i]) < 0.012f);
                    if (elevation == 90 && i >= 8) Check(Math.Abs(frame[i] - 0.125f) < 0.0001f);
                }
                Check(frame[3] == 0);
                error = Math.Max(error, Math.Abs(bed + top - 0.0625f));
                float weight = MathF.Sin(float.DegreesToRadians(2 * Math.Clamp(elevation, 0, 45)));
                Check(Math.Abs(top - weight * weight * 0.0625f) < 1e-5f);
                if (elevation == 45 && Math.Abs(azimuth) is 45 or 135)
                {
                    int target = azimuth switch { -45 => 8, 45 => 9, -135 => 10, _ => 11 };
                    Check(Math.Abs(frame[target] - 0.25f) < 1e-5f);
                }
                frame.CopyTo(previous, 0);
            }
        }
        Check(error < 1e-5f);
        listener.Node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
        source.Node.Transform.Position = Vector3.UnitZ;
        mixer.MixRealtime(frame, layout);
        Check(frame.Skip(8).All(f => Math.Abs(f - 0.125f) < 0.0001f));
        listener.Node.Transform.Rotation = Quaternion.Identity;
        source.Node.Transform.Position = new(1, 1, -1);
        var samples = new float[1024 * 12];
        for (int i = 0; i < 16; i++) mixer.MixRealtime(samples, layout);
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 256; i++) mixer.MixRealtime(samples, layout);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        double us = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMicroseconds / 256;
        Check(allocated == 0);
        Console.WriteLine($"[Heights] {count} directions, max error {error:E3}, {us:F2} us/1024 frames, {allocated} B/256 blocks");
    }
}
