using System.Diagnostics;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class MixerCases
{
    internal static void Run()
    {
        ExpiredTail();
        Occlusion();
        foreach (bool streaming in new[] { false, true })
        foreach (int channels in new[] { 1, 2 })
        foreach (bool spatial in new[] { false, true })
            Bench(channels, spatial, streaming);
        foreach (bool streaming in new[] { false, true })
        foreach (int channels in new[] { 1, 2 })
        foreach (int frames in new[] { 1, 3, 7, 31, 512, 1024, 1031 })
            Compare(channels, frames, streaming);
    }

    private static void ExpiredTail()
    {
        const int head = 3073, tail = 2 * AudioMixer.SampleRate;
        var id = Guid.NewGuid();
        using var assets = Sound(id, 1, 1);
        using var world = new SceneWorld();
        var voice = world.Add<AudioSource>(world.Create("Impulse"));
        voice.Sound = id;
        voice.Spatial = false;
        voice.PlayOnStart = false;
        voice.ReverbSend = 1;
        // Keep the same delay lines live across two impulses.
        var quiet = world.Add<AudioSource>(world.Create("Silent loop"));
        quiet.Sound = id;
        quiet.Spatial = false;
        quiet.Volume = 0;
        quiet.ReverbSend = 1;
        quiet.Loop = true;
        using var host = new EngineHost();
        host.Add(new SceneSimulation(world, assets));
        host.Start();
        var mixer = world.Audio;
        var silence = new float[12 * 1024];
        foreach (var layout in Enum.GetValues<SpeakerLayout>())
        {
            int stride = (int)layout;
            var first = new float[head * stride];
            var again = new float[first.Length];
            for (int pass = 0; pass < 2; pass++)
            {
                voice.Play();
                mixer.Mix(pass == 0 ? first : again, layout);
                Check(!voice.Playing && mixer.ReverbActive && first[1423 * stride] != 0);
                for (int frames = tail - head - 1; frames > 0; frames -= 1024)
                    mixer.Mix(silence.AsSpan(0, stride * Math.Min(frames, 1024)), layout);
                Check(mixer.ReverbActive);
                mixer.Mix(silence.AsSpan(0, stride), layout);
                Check(!mixer.ReverbActive);
                mixer.Mix(silence.AsSpan(0, stride * 127), layout);
                Check(!silence.AsSpan(0, stride * 127).ContainsAnyExcept(0f));
            }
            float residual = 0;
            for (int i = 0; i < first.Length; i++) residual = Math.Max(residual, Math.Abs(first[i] - again[i]));
            Console.WriteLine($"[Reverb] {layout} after tail expiry, largest difference {residual:G6}");
            Check(again.SequenceEqual(first) && mixer.ReverbBufferBytes == 7100 * sizeof(float));
        }
        quiet.Stop();
        mixer.Mix(silence);
        Check(mixer.ReverbBufferBytes == 0);
        voice.Play();
        mixer.Mix(silence.AsSpan(0, 2));
        Check(mixer.Voices == 0 && mixer.ReverbActive && mixer.ReverbBufferBytes > 0);
        for (int frames = tail - 1; frames > 0; frames -= 1024)
            mixer.Mix(silence.AsSpan(0, 2 * Math.Min(frames, 1024)));
        Check(mixer.ReverbBufferBytes == 0 && !mixer.ReverbActive);
    }

    private static void Occlusion()
    {
        const int voices = 32, walls = 512, blocks = 128;
        var id = Guid.NewGuid();
        using var assets = Sound(id, 1024, 1);
        using var world = new SceneWorld();
        var listener = world.Create("Listener");
        world.Add<AudioListener>(listener);
        world.Add<Collider>(listener);
        var sensor = world.Add<Collider>(world.Create("Sensor"));
        sensor.IsTrigger = true;
        sensor.Size = new(20, 1, 0.1f);
        sensor.Node.Transform.Position = new(0, 0, -1);
        var sources = new AudioSource[voices];
        for (int i = 0; i < voices; i++)
        {
            var node = world.Create("Speaker");
            node.Transform.Position = new((i - 16) * 0.5f, 0, -24);
            world.Add<Collider>(node).Size = new(0.1f);
            var source = sources[i] = world.Add<AudioSource>(node);
            source.Sound = id;
            source.Loop = true;
            source.Volume = 0.01f;
            source.OcclusionLayers = 1;
        }
        for (int i = 0; i < walls; i++)
        {
            var wall = world.Add<Collider>(world.Create("Screen"));
            wall.Layer = 1;
            wall.Node.Transform.Position = new(0, 0, -2 - i * 0.04f);
            wall.Size = new(20, 1, 0.01f);
        }
        using var host = new EngineHost();
        host.Add(new SceneSimulation(world, assets));
        host.Start();
        var samples = new float[64];
        var mixer = world.Audio;
        mixer.Mix(samples);
        Check(sources.All(s => !s.Occluded));
        sensor.IsTrigger = false;
        mixer.Mix(samples);
        Check(sources.All(s => s.Occluded));
        sensor.Enabled = false;
        mixer.Mix(samples);
        Check(sources.All(s => !s.Occluded));
        foreach (var source in sources) source.OcclusionLayers = 2;
        for (int i = 0; i < 8; i++) mixer.Mix(samples);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < blocks; i++) mixer.Mix(samples);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Occlusion] {voices * blocks} rays, {walls} screens, {ms:F3} ms, {allocated} B, " +
            $"{world.Physics.QueryBufferBytes} B retained");
        Check(allocated == 0 && sources.All(s => s.Occluded));
        Check(samples.All(float.IsFinite) && samples.Any(v => v != 0));
    }

    private static AssetManager Sound(Guid id, int frames, int channels)
    {
        var samples = new float[frames * channels];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = .6f * MathF.Sin(.071f * i) + .17f * MathF.Cos(.18f * i);
        using var bytes = new MemoryStream();
        AudioStream.Save(bytes, new(AudioMixer.SampleRate, channels, samples));
        return OpusCases.Memory(id, bytes.ToArray());
    }

    private static void Compare(int channels, int frames, bool streaming)
    {
        var id = Guid.NewGuid();
        using var assets = Sound(id, frames, channels);
        using var data = assets.AcquireAudio(id);
        var input = data.Value.Samples;
        using var world = new SceneWorld();
        var music = world.Add<AudioSource>(world.Create("Music"));
        var effect = world.Add<AudioSource>(world.Create("Effect"));
        music.Sound = effect.Sound = id;
        music.Streaming = effect.Streaming = streaming;
        music.Bus = AudioBus.Music;
        music.Spatial = false;
        effect.Spatial = true;
        effect.Node.Transform.Position = new(.6f, 0, -.8f);
        music.Loop = effect.Loop = true;
        music.Volume = 1.25f;
        effect.Volume = .625f;
        using var host = new EngineHost();
        host.Add(new SceneSimulation(world, assets));
        host.Start();
        var mixer = world.Audio;
        mixer.Master = 1.25f;
        mixer.SetVolume(AudioBus.Music, .75f);
        float filter = 0;
        int cursor = 0;
        foreach (int size in new[] { 0, 1, 2, 3, 4, 7, 8, 15, 16, 17, 191, 1024, 2051 })
        {
            var result = new float[size * 2];
            Array.Fill(result, float.NaN);
            if (size % 2 == 0 || streaming && size == 1) mixer.Mix(result);
            else mixer.MixRealtime(result);
            for (int i = 0; i < size; i++)
            {
                float left = input[cursor * channels], right = input[cursor * channels + channels - 1];
                filter += (left + right) * .5f - filter;
                float a = filter * (effect.Volume * MathF.Sqrt((1 - .6f) / 2));
                float b = filter * (effect.Volume * MathF.Sqrt((1 + .6f) / 2));
                float Expected(float spatial, float sample) =>
                    Math.Clamp((spatial + sample * (music.Volume * .75f)) * mixer.Master, -1, 1);
                Check(MathF.Abs(result[2 * i] - Expected(a, left)) < 1e-6f);
                Check(MathF.Abs(result[2 * i + 1] - Expected(b, right)) < 1e-6f);
                cursor = (cursor + 1) % frames;
            }
            Check(music.Time == (double)cursor / AudioMixer.SampleRate && effect.Time == music.Time);
        }

        effect.Stop();
        music.Paused = true;
        var silence = new float[62];
        mixer.Mix(silence);
        Check(silence.All(x => x == 0) && music.Time == (double)cursor / AudioMixer.SampleRate);
        music.Paused = false;
        music.Volume = mixer.Master = 1;
        mixer.SetVolume(AudioBus.Music, 1);
        music.Seek(.5 / AudioMixer.SampleRate);
        var half = new float[2];
        mixer.Mix(half);
        Check(half[0] == float.Lerp(input[0], input[channels % input.Length], .5f));
        music.Seek(0);
        music.Loop = false;
        var end = new float[frames * 2 + 6];
        mixer.MixRealtime(end);
        for (int i = 0; i < frames; i++)
        {
            Check(end[2 * i] == input[channels * i]);
            Check(end[2 * i + 1] == input[channels * i + channels - 1]);
        }
        Check(end.AsSpan(frames * 2).IndexOfAnyExcept(0f) == -1 && !music.Playing && mixer.Voices == 0);
        music.Play();
        mixer.Mix(end.AsSpan(0, frames * 2));
        Check(!music.Playing && mixer.Voices == 0);
    }

    private static void Bench(int channels, bool spatial, bool streaming)
    {
        const int voices = 128, blocks = 96, frames = 512;
        var id = Guid.NewGuid();
        using var assets = Sound(id, 16381, channels);
        using var world = new SceneWorld();
        var sources = new AudioSource[voices];
        for (int i = 0; i < voices; i++)
        {
            var voice = sources[i] = world.Add<AudioSource>(world.Create("Source"));
            voice.Sound = id;
            voice.Streaming = streaming;
            voice.Loop = true;
            voice.Volume = (i + 1) * .00008f;
            voice.Spatial = spatial;
        }
        using var host = new EngineHost();
        host.Add(new SceneSimulation(world, assets));
        host.Start();
        var mixer = world.Audio;
        Check(mixer.Voices == voices && !mixer.OutputEnabled);
        var samples = new float[frames * 2];
        mixer.Mix(samples); // Load a full page before measuring the steady-state mix.
        for (int i = 1; i < 8; i++) mixer.MixRealtime(samples);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        double sum = 0;
        for (int i = 0; i < blocks; i++)
        {
            mixer.MixRealtime(samples);
            sum += samples[i] + samples[^(i + 1)];
        }
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(sum != 0 && double.IsFinite(sum) && allocated == 0);
        Check(sources.All(v => v.Time == (double)((blocks + 8) * frames % 16381) / AudioMixer.SampleRate));
        Console.WriteLine($"[mixer] {voices} voices, streaming {streaming}, {channels} ch, spatial {spatial}, {frames} frames, {ms / blocks:F4} ms/block, {allocated} B, sum {sum:F6}");
    }
}
