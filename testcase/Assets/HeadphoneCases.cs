using System.Diagnostics;
using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class HeadphoneCases
{
    public static void Run()
    {
        SharedResponses();
        Impulses();
        Contiguous();
        MutedStream();
        Moving();
    }

    private static void SharedResponses()
    {
        var first = new AudioMixer();
        first.SelectOutput("", SpeakerLayout.Stereo, true);
        Reject<ArgumentException>(() => first.SelectOutput("Device\u0085Name"));
        Reject<ArgumentException>(() => first.SelectOutput(new string('x', 97)));
        var group = Enumerable.Range(0, 24).Select(_ => new AudioMixer()).ToArray();
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        foreach (var mixer in group) mixer.SelectOutput("", SpeakerLayout.Stereo, true);
        var elapsed = Stopwatch.GetElapsedTime(start);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[HRTF] {group.Length} additional mixers, {elapsed.TotalMilliseconds:F3} ms, {bytes} B");
        Check(bytes == 0 && group.All(mixer => mixer.Headphones));
        Parallel.For(0, group.Length, i =>
        {
            group[i].SelectOutput("", SpeakerLayout.Stereo, false);
            group[i].SelectOutput("", SpeakerLayout.Stereo, true);
        });
        first.SelectOutput("", SpeakerLayout.Surround71, false);
        Check(!first.Headphones && group.All(mixer => mixer.Headphones));
    }

    private static AssetManager Clip(Guid id, AudioClip clip)
    {
        using var output = new MemoryStream();
        AudioStream.Save(output, clip);
        return OpusCases.Memory(id, output.ToArray());
    }

    private static void Impulses()
    {
        var id = Guid.NewGuid();
        using var assets = Clip(id, new(48000, 1, [0.5f]));
        using var scene = new SceneWorld();
        var ear = scene.Add<AudioListener>(scene.Create("Head"));
        var source = scene.Add<AudioSource>(scene.Create("Impulse"));
        source.Sound = id;
        source.PlayOnStart = false;
        source.MinDistance = 3;
        var mixer = scene.Audio;
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(scene, assets));
        engine.Start();
        Check(!mixer.Headphones);
        Reject<ArgumentException>(() => mixer.SelectOutput("", SpeakerLayout.Surround51, true));
        mixer.SelectOutput("", SpeakerLayout.Stereo, true);
        mixer.SelectOutput("Offline");
        Check(mixer.Headphones && mixer.PreferredLayout == SpeakerLayout.Stereo);

        float[] Response(Vector3 position, bool split = false)
        {
            source.Node.Transform.Position = position;
            source.Play();
            var samples = new float[2 * 144];
            if (split)
            {
                mixer.Mix(samples.AsSpan(0, 2));
                Check(source.Playing && source.Time == source.Duration);
                source.Paused = true;
                Span<float> silence = stackalloc float[62];
                mixer.Mix(silence);
                Check(!silence.ContainsAnyExcept(0f));
                source.Paused = false;
                mixer.Mix(samples.AsSpan(2, 284));
                Check(source.Playing);
                mixer.Mix(samples.AsSpan(286));
            }
            else mixer.Mix(samples);
            Check(!source.Playing && mixer.Voices == 0 && source.BufferedBytes == 0);
            Check(samples.All(float.IsFinite));
            return samples;
        }

        var right = Response(Vector3.UnitX);
        var tail = new float[right.Length];
        source.Play();
        mixer.Mix(tail.AsSpan(0, 2));
        source.Volume = 0;
        mixer.Mix(tail.AsSpan(2));
        Check(!source.Playing && tail.SequenceEqual(right));
        source.Volume = 1;
        var left = Response(-Vector3.UnitX);
        var front = Response(-Vector3.UnitZ);
        var back = Response(Vector3.UnitZ);
        var above = Response(Vector3.UnitY);
        Check(Response(Vector3.UnitX, true).SequenceEqual(right));
        Check(!front.SequenceEqual(back) && !front.SequenceEqual(above));
        for (int i = 0; i < right.Length; i += 2)
        {
            Check(left[i] == right[i + 1] && left[i + 1] == right[i]);
            Check(front[i] == front[i + 1] && back[i] == back[i + 1] && above[i] == above[i + 1]);
        }
        var near = Enumerable.Range(0, 144).Select(i => Math.Abs(right[i * 2 + 1])).ToArray();
        var far = Enumerable.Range(0, 144).Select(i => Math.Abs(right[i * 2])).ToArray();
        int delay = Array.IndexOf(far, far.Max()) - Array.IndexOf(near, near.Max());
        float ratio = near.Sum(x => x * x) / far.Sum(x => x * x);
        Console.WriteLine($"[HRTF] Side impulse · peak delay {delay} samples · energy ratio {ratio:F2}");
        Check(delay is >= 32 and <= 45 && ratio > 10);
        ear.Node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        var rotated = Response(Vector3.UnitX);
        Check(rotated.Zip(left, (a, b) => Math.Abs(a - b)).Max() < 1e-5f);
        ear.Node.Transform.Rotation = Quaternion.Identity;
        source.Streaming = true;
        Check(Response(Vector3.UnitX, true).SequenceEqual(right));
        source.Streaming = false;
        source.Spatial = false;
        var flat = Response(Vector3.UnitX);
        Check(flat[0] == flat[1] && flat[0] > 0.49f && flat.AsSpan(2).IndexOfAnyExcept(0f) < 0);
        source.Spatial = true;
        for (int elevation = -80; elevation <= 90; elevation += 5)
        for (int azimuth = -180; azimuth <= 180; azimuth += 3)
        {
            float e = float.DegreesToRadians(elevation), a = float.DegreesToRadians(azimuth);
            var position = new Vector3(MathF.Sin(a) * MathF.Cos(e), MathF.Sin(e), -MathF.Cos(a) * MathF.Cos(e));
            var response = Response(position);
            Check(response.Sum(x => x * x) is > 0.001f and < 1);
        }
        mixer.SelectOutput("", SpeakerLayout.Stereo);
        var plain = Response(Vector3.UnitX);
        Check(!mixer.Headphones && plain[0] == 0 && plain[1] > 0.49f && plain.AsSpan(2).IndexOfAnyExcept(0f) < 0);
    }

    private static void MutedStream()
    {
        var id = Guid.NewGuid();
        int page = AssetFile.BlockSize / sizeof(float);
        var data = new float[page * 3 + 1];
        data[0] = 0.5f;
        for (int i = 1; i < data.Length; ++i) data[i] = 0.25f * MathF.Sin(i * 0.13f);
        using var assets = Clip(id, new(48000, 1, data));
        using var scene = new SceneWorld();
        var source = scene.Add<AudioSource>(scene.Create("Stream"));
        source.PlayOnStart = false;
        source.Sound = id;
        source.Streaming = true;
        scene.Audio.SelectOutput("", SpeakerLayout.Stereo, true);
        using var host = new EngineHost();
        host.Add(new SceneSimulation(scene, assets));
        host.Start();
        foreach (float pitch in new[] { 1, 1.5f })
        {
            source.Pitch = pitch;
            source.Play();
            var response = new float[288];
            scene.Audio.Mix(response.AsSpan(0, 2));
            int buffered = source.BufferedBytes;
            source.Volume = 0;
            scene.Audio.Mix(response.AsSpan(2, 80));
            scene.Audio.Mix(response.AsSpan(82));
            Check(response.AsSpan(2).ContainsAnyExcept(0f) && buffered == AssetFile.BlockSize);

            var samples = new float[1024];
            for (int i = 0; i < 80; i++)
            {
                scene.Audio.MixRealtime(samples);
                Check(!samples.AsSpan().ContainsAnyExcept(0f));
            }
            double time = (144 + 80 * 512) * pitch / (double)AudioMixer.SampleRate;
            Console.WriteLine($"[HRTF] Muted {pitch}x, {source.BufferedBytes} B, {source.StarvedFrames} starved frames");
            Check(source.BufferedBytes == buffered && source.StarvedFrames == 0 && source.Time == time);
            source.Volume = 1;
            scene.Audio.Mix(samples);
            source.Seek(time);
            var fresh = new float[samples.Length];
            scene.Audio.Mix(fresh);
            Check(fresh.SequenceEqual(samples) && samples.Any(v => v != 0));
            source.Stop();
        }
    }

    private static void Contiguous()
    {
        int[] chunks = [3, 137, 5, 29, 512, 7, 1029, 31];
        foreach (int channels in new[] { 1, 2 })
        foreach (bool loop in new[] { false, true })
        foreach (int length in new[] { 1, 7, 143, 145, AssetFile.BlockSize / sizeof(float) / channels + 913 })
        {
            var id = Guid.NewGuid();
            var random = new Random(4958);
            var samples = new float[channels * length];
            for (int i = 0; i < samples.Length; i++) samples[i] = random.NextSingle() * 0.8f - 0.4f;
            using var assets = Clip(id, new(48000, channels, samples));
            using var scene = new SceneWorld();
            var source = scene.Add<AudioSource>(scene.Create("Direction"));
            source.PlayOnStart = false;
            source.Loop = loop;
            source.Sound = id;
            scene.Audio.SelectOutput("", SpeakerLayout.Stereo, true);
            using var host = new EngineHost();
            host.Add(new SceneSimulation(scene, assets));
            host.Start();

            float[] Render(bool single, bool streaming)
            {
                source.Streaming = streaming;
                source.Play();
                int start = Math.Max(0, length - 1425);
                if (start != 0) source.Seek(start / 48000d);
                int frames = loop ? 2031 : length - start + 143;
                var output = new float[frames * 2];
                int cursor = 0;
                for (int block = 0; cursor < frames; block++)
                {
                    source.Node.Transform.Position = new(MathF.Sin(block), 0.5f, -MathF.Cos(block));
                    int end = Math.Min(frames, cursor + chunks[block % chunks.Length]);
                    while (cursor < end)
                    {
                        int size = single ? 1 : end - cursor;
                        scene.Audio.Mix(output.AsSpan(2 * cursor, 2 * size));
                        cursor += size;
                    }
                }
                Check(source.Playing == loop && source.StarvedFrames == 0);
                source.Stop();
                return output;
            }

            var reference = Render(true, false);
            Check(reference.Any(x => x != 0) && reference.All(float.IsFinite));
            Check(Render(false, false).SequenceEqual(reference));
            Check(Render(false, true).SequenceEqual(reference));
        }
    }

    private static void Moving()
    {
        var id = Guid.NewGuid();
        var clip = AudioClip.Decode(File.ReadAllBytes("Examples/Relay/Assets/Chime.wav"));
        using var assets = Clip(id, clip);
        using var scene = new SceneWorld();
        var voice = scene.Add<AudioSource>(scene.Create("Chime"));
        voice.Sound = id;
        voice.Loop = true;
        voice.Volume = 0.2f;
        var mixer = scene.Audio;
        mixer.SelectOutput("", SpeakerLayout.Stereo, true);
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(scene, assets));
        engine.Start();
        float[] reference = new float[4096], chunked = new float[4096];
        voice.Node.Transform.Position = Vector3.UnitX;
        mixer.Mix(reference.AsSpan(0, 2048));
        voice.Node.Transform.Position = -Vector3.UnitX;
        mixer.Mix(reference.AsSpan(2048));
        voice.Seek(0);
        voice.Node.Transform.Position = Vector3.UnitX;
        for (int i = 0; i < chunked.Length; i += 32)
        {
            if (i == 2048) voice.Node.Transform.Position = -Vector3.UnitX;
            mixer.MixRealtime(chunked.AsSpan(i, 32));
        }
        Check(chunked.SequenceEqual(reference) && reference.Any(x => Math.Abs(x) > 1e-4f));
        voice.Seek(0);
        float[] fresh = new float[2048];
        mixer.Mix(fresh);
        Check(!fresh.SequenceEqual(reference[..2048]));
        for (int i = 0; i < 2048; i++) Check(fresh[i] == reference[i ^ 1]);

        const int count = 32, blocks = 128;
        for (int i = 1; i < count; ++i)
        {
            var other = scene.Add<AudioSource>(scene.Create("Chime"));
            other.Node.Transform.Position = new(i % 6 - 3, 1, -1 - i / 6);
            other.Sound = id;
            other.Volume = 0.02f;
            other.Loop = true;
        }
        var ear = scene.Add<AudioListener>(scene.Create("Head"));
        engine.Tick(1.0 / 60);
        Check(mixer.Voices == count);
        foreach (float send in new[] { 0f, .65f })
        {
            foreach (var node in scene.Nodes)
                if (node.Get<AudioSource>() is { } channel) channel.ReverbSend = send;
            for (int i = 0; i < 16; i++) mixer.MixRealtime(fresh);
            long bytes = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
            for (int i = 0; i < blocks; i++)
            {
                ear.Node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, i * 0.02f);
                mixer.MixRealtime(fresh);
            }
            var duration = Stopwatch.GetElapsedTime(start);
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            Console.WriteLine($"[HRTF] {count} moving voices, 1024 frames, reverb {send} · {duration.TotalMilliseconds / blocks:F3} ms/block · {bytes} B for {blocks} blocks");
            Check(bytes == 0 && fresh.All(float.IsFinite));
        }
        Check(mixer.Statistics.BinauralBufferBytes == count * 6 * 144 * sizeof(float));
        mixer.SelectOutput("", SpeakerLayout.Stereo);
        Check(mixer.Statistics.BinauralBufferBytes == 0);
    }

    public static void Preview(string path)
    {
        var id = Guid.NewGuid();
        using var assets = Clip(id, AudioClip.Decode(File.ReadAllBytes("Examples/Relay/Assets/Chime.wav")));
        using var scene = new SceneWorld();
        var voice = scene.Add<AudioSource>(scene.Create("Chime"));
        voice.Sound = id;
        voice.PlayOnStart = false;
        voice.Volume = 0.8f;
        scene.Audio.SelectOutput("", SpeakerLayout.Stereo, true);
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(scene, assets));
        engine.Start();
        var stereo = new float[AudioMixer.SampleRate * 2 * 8];
        for (int i = 0; i < 16; i++)
        {
            float angle = i * MathF.Tau / 16;
            voice.Node.Transform.Position = new(MathF.Sin(angle), 0, -MathF.Cos(angle));
            voice.Play();
            scene.Audio.Mix(stereo.AsSpan(i * 48000, 48000));
        }
        for (int i = 0; i < 16; ++i)
        {
            var pulse = stereo.AsSpan(i * 48000, 48000);
            float left = 0, right = 0;
            for (int n = 0; n < pulse.Length; n += 2)
            {
                left += pulse[n] * pulse[n];
                right += pulse[n + 1] * pulse[n + 1];
            }
            Check(float.IsFinite(left + right) && left > 0 && right > 0);
            if (i is 0 or 8) Check(Math.Abs(left - right) < 0.001f);
            if (i == 4) Check(right > left);
            if (i == 12) Check(left > right);
        }
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var w = new BinaryWriter(file);
        w.Write("RIFF"u8); w.Write(36 + 2 * stereo.Length); w.Write("WAVEfmt "u8); w.Write(16);
        w.Write((short)1); w.Write((short)2); w.Write(48000); w.Write(192000); w.Write((short)4); w.Write((short)16);
        w.Write("data"u8); w.Write(2 * stereo.Length);
        foreach (float sample in stereo) w.Write((short)(sample * short.MaxValue));
    }
}
