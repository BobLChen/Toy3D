using System.Diagnostics;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class MixerCases
{
    internal static void Run()
    {
        SilentVoices();
        ExpiredTail();
        Occlusion();
        foreach (bool stream in new[] { false, true })
        foreach (int channels in new[] { 1, 2 })
        {
            Reverb(stream, channels, false);
            Reverb(stream, channels, true);
            Bench(channels, !stream, stream, wet: true);
        }
        foreach (bool streaming in new[] { false, true })
        foreach (int channels in new[] { 1, 2 })
        foreach (bool spatial in new[] { false, true })
            Bench(channels, spatial, streaming);
        foreach (bool streaming in new[] { false, true })
        foreach (int channels in new[] { 1, 2 })
        foreach (int frames in new[] { 1, 3, 7, 31, 512, 1024, 1031 })
            Compare(channels, frames, streaming);
    }

    private static void SilentVoices()
    {
        const int frames = 32771, count = 128, blocks = 80;
        var id = Guid.NewGuid();
        using var assets = Sound(id, frames, 2);
        using var world = new SceneWorld();
        var mixer = world.Audio;
        mixer.SetVolume(AudioBus.Music, 0);
        var voices = new AudioSource[count];
        for (int i = 0; i < count; i++)
        {
            var source = voices[i] = world.Add<AudioSource>(world.Create("Distant"));
            source.Sound = id;
            source.Streaming = source.Loop = true;
            source.Spatial = i % 3 == 2;
            if (i % 3 == 0) source.Volume = 0;
            if (i % 3 == 1) source.Bus = AudioBus.Music;
            source.Node.Transform.Position = new(0, 0, -100);
        }
        using var host = new EngineHost();
        host.Add(new SceneSimulation(world, assets));
        host.Start();
        var samples = new float[1024];
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < blocks; i++) mixer.Mix(samples);
        var elapsed = Stopwatch.GetElapsedTime(start);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        int buffered = voices.Sum(v => v.BufferedBytes);
        Console.WriteLine($"[Silent] {count} streams x {blocks} blocks, {elapsed.TotalMilliseconds:F2} ms, {bytes} B, {buffered} B PCM");
        Check(buffered == 0 && !samples.AsSpan().ContainsAnyExcept(0f));
        mixer.MixRealtime(samples);
        int cursor = ((blocks + 1) * samples.Length / 2) % frames;
        Check(voices.All(v => v.Time == (double)cursor / AudioMixer.SampleRate && v.StarvedFrames == 0));
        voices[0].Volume = 1;
        mixer.Mix(samples);
        using var reference = assets.AcquireAudio(id);
        Check(reference.Value.Samples.AsSpan(cursor * 2, samples.Length).SequenceEqual(samples));
        Check(mixer.Statistics is { Streams: 128, ResidentSampleBytes: 0, StarvedVoiceFrames: 0 } &&
            mixer.Statistics.StreamBufferBytes == voices[0].BufferedBytes);
        Check(voices[0].BufferedBytes > 0 && voices.Skip(1).All(v => v.BufferedBytes == 0));
        voices[0].Stop();
        var voice = voices[2];
        voice.Pitch = 0.625f;
        voice.Seek((frames - 3.5) / AudioMixer.SampleRate);
        mixer.MixRealtime(samples.AsSpan(0, 14));
        Check(Math.Abs(voice.Time * AudioMixer.SampleRate - 0.875) < 1e-9 && voice.StarvedFrames == 0);
        voice.Loop = false;
        voice.Seek((frames - 3.5) / AudioMixer.SampleRate);
        mixer.MixRealtime(samples.AsSpan(0, 10));
        Check(voice.Playing);
        mixer.MixRealtime(samples.AsSpan(0, 2));
        Check(!voice.Playing && voices[1].BufferedBytes == 0);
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
        Check(mixer.Statistics is { Voices: 0, ResidentSampleBytes: 0, ReverbBufferBytes: > 0 });
        for (int frames = tail - 1; frames > 0; frames -= 1024)
            mixer.Mix(silence.AsSpan(0, 2 * Math.Min(frames, 1024)));
        Check(mixer.ReverbBufferBytes == 0 && !mixer.ReverbActive && mixer.Statistics == default);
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

    private static AssetManager Sound(Guid id, int frames, int channels, int copies = 1)
    {
        var samples = new float[frames * channels * copies];
        for (int i = 0; i < samples.Length; i++)
        {
            int index = i / channels / copies * channels + i % channels;
            samples[i] = .6f * MathF.Sin(.071f * index) + .17f * MathF.Cos(.18f * index);
        }
        using var bytes = new MemoryStream();
        AudioStream.Save(bytes, new(AudioMixer.SampleRate, channels, samples));
        return OpusCases.Memory(id, bytes.ToArray());
    }

    private static void Reverb(bool streaming, int channels, bool headphones)
    {
        // Doubling every source frame and playing at 2x forces the interpolation
        // path to visit exactly the same samples, even across pages and loop seams.
        const int frames = 16411;
        var id = Guid.NewGuid();
        float[] Render(int copies)
        {
            using var assets = Sound(id, frames, channels, copies);
            using var world = new SceneWorld();
            world.Audio.SelectOutput("", SpeakerLayout.Stereo, headphones);
            foreach (bool spatial in new[] { true, false })
            {
                var voice = world.Add<AudioSource>(world.Create("Room"));
                voice.Sound = id;
                voice.Spatial = spatial;
                voice.Node.Transform.Position = new(.6f, 0, -.8f);
                voice.Streaming = streaming;
                voice.Pitch = copies;
                voice.Loop = true;
                voice.ReverbSend = spatial ? .713f : .529f;
                voice.Volume = spatial ? .33f : .25f;
            }
            using var host = new EngineHost();
            host.Add(new SceneSimulation(world, assets));
            host.Start();
            var result = new float[2 * (frames * 2 + 513)];
            world.Audio.Mix(result.AsSpan(0, 14));
            world.Audio.Mix(result.AsSpan(14, 1026));
            world.Audio.Mix(result.AsSpan(1040));
            Check(world.Audio.ReverbActive);
            return result;
        }
        var direct = Render(1);
        var reference = Render(2);
        Check(direct.AsSpan().SequenceEqual(reference) && direct.Any(v => v != 0));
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

    private static void Bench(int channels, bool spatial, bool streaming, bool wet = false)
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
            if (wet) voice.ReverbSend = .6f;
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
        var stats = mixer.Statistics;
        Check(stats.Voices == voices && stats.Streams == (streaming ? voices : 0));
        Check(stats.StreamBufferBytes == (streaming ? sources.Sum(s => s.BufferedBytes) : 0));
        Check(stats.ResidentSampleBytes == (streaming ? 0 : sources[0].BufferedBytes));
        long sampled = GC.GetAllocatedBytesForCurrentThread();
        long total = 0;
        for (int i = 0; i < 512; i++) total += mixer.Statistics.Voices;
        Check(GC.GetAllocatedBytesForCurrentThread() == sampled && total == 512 * voices);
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
        Console.WriteLine($"[mixer] {voices} voices, streaming {streaming}, {channels} ch, spatial {spatial}, reverb {wet}, {frames} frames, {ms / blocks:F4} ms/block, {allocated} B, sum {sum:F6}");
    }
}
