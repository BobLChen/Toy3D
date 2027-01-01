using System.Diagnostics;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class MixerCases
{
    internal static void Run()
    {
        foreach (int channels in new[] { 1, 2 })
        foreach (bool spatial in new[] { false, true })
            Bench(channels, spatial);
        foreach (int channels in new[] { 1, 2 })
        foreach (int frames in new[] { 1, 3, 7, 31, 512, 1024, 1031 })
            Compare(channels, frames);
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

    private static void Compare(int channels, int frames)
    {
        var id = Guid.NewGuid();
        using var assets = Sound(id, frames, channels);
        using var data = assets.AcquireAudio(id);
        var input = data.Value.Samples;
        using var world = new SceneWorld();
        var music = world.Add<AudioSource>(world.Create("Music"));
        var effect = world.Add<AudioSource>(world.Create("Effect"));
        music.Sound = effect.Sound = id;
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
            if (size % 2 == 0) mixer.Mix(result);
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

    private static void Bench(int channels, bool spatial)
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
        for (int i = 0; i < 8; i++) mixer.MixRealtime(samples);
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
        Console.WriteLine($"[mixer] {voices} voices, {channels} ch, spatial {spatial}, {frames} frames, {ms / blocks:F4} ms/block, {allocated} B, sum {sum:F6}");
    }
}
