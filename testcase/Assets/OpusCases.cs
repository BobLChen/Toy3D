using System.Text.Json;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class OpusCases
{
    private sealed class MemoryStore(byte[] bytes) : IAssetStore
    {
        public Stream OpenRead(AssetRecord record) => new MemoryStream(bytes, false);
    }

    internal static AssetManager Memory(Guid id, byte[] bytes)
    {
        var record = new AssetRecord(id, "Clip.wav", AssetKind.Audio, new string('A', 64), new string('B', 64),
            bytes.Length, [], AssetStorage.Library);
        return new(new AssetCatalog(new(1, [record])), new MemoryStore(bytes));
    }

    private static float Tone(int frame, int channel, int rate) =>
        (float)(0.45 * Math.Sin(2 * Math.PI * (channel == 0 ? 440 : 880) * frame / rate));

    public static void Output()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var names = AudioMixer.Outputs();
        Check(names.Length > 0 && names.Distinct().Count() == names.Length);
        using var output = new MemoryStream();
        AudioStream.Save(output, new(48000, 1, new float[9600]), AudioCodec.Opus);
        var id = Guid.NewGuid();
        using var assets = Memory(id, output.ToArray());
        using var world = new SceneWorld();
        var voice = world.Add<AudioSource>(world.Create("Silent device test"));
        voice.Sound = id;
        voice.Loop = voice.Streaming = true;
        voice.Volume = 0;
        var mixer = world.Audio;
        mixer.OutputEnabled = true;
        Reject<ArgumentException>(() => mixer.SelectOutput("bad\nname"));
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(world, assets));
        engine.Start();
        engine.Tick(0.02);
        Check(mixer.DeviceOpen && mixer.ActiveOutput == "");
        Check(mixer.MixerThreadId > 0 && mixer.MixerThreadId != Environment.CurrentManagedThreadId);
        long start = mixer.MixedFrames;
        // The four queued buffers total 4096 frames. Hold back simulation for at least three times that.
        Check(SpinWait.SpinUntil(() => mixer.MixedFrames >= start + 12288 && voice.Time > 0, 3000));
        Console.WriteLine($"[Audio] Worker {mixer.MixerThreadId} mixed {mixer.MixedFrames - start} frames without a game tick");
        mixer.SetPaused(true);
        long paused = mixer.MixedFrames;
        double position = voice.Time;
        Thread.Sleep(150);
        Check(mixer.MixedFrames == paused && voice.Time == position);
        voice.Seek(0.125);
        Check(voice.Time == 0.125);
        mixer.SetPaused(false);
        Check(SpinWait.SpinUntil(() => mixer.MixedFrames > paused && voice.Time != 0.125, 3000));
        for (int i = 0; i < 120; i++)
        {
            if (i % 9 == 0) { voice.Stop(); voice.Play(); }
            voice.Seek((i % 18) * 0.01);
            voice.Pitch = 0.25f + i % 4;
            voice.Paused = i % 7 == 0;
            voice.Node.Transform.Position = new(i % 4, 1, -3);
            voice.OcclusionLayers = -1;
            engine.Tick(0.01);
            Check(mixer.Voices == 1 && voice.Playing && mixer.DeviceOpen);
            Thread.Sleep(1);
        }
        mixer.OutputEnabled = false;
        Check(!mixer.DeviceOpen && mixer.MixerThreadId == 0 && voice.Playing);
        mixer.OutputEnabled = true;
        voice.Paused = false;
        voice.Pitch = 1;
        engine.Tick(0.01);
        Check(mixer.DeviceOpen && mixer.MixerThreadId > 0);
        int supported = 0;
        foreach (string name in names)
        {
            mixer.SelectOutput(name);
            Check(!mixer.DeviceOpen && mixer.PreferredOutput == name);
            engine.Tick(0.02);
            Check(mixer.DeviceOpen && voice.Playing);
            if (mixer.ActiveOutput == name) supported++;
        }
        Console.WriteLine($"[Audio] {names.Length} outputs · {supported} accepted 48 kHz stereo");
        Check(supported > 0);
        foreach (var layout in new[] { SpeakerLayout.Surround51, SpeakerLayout.Surround71, SpeakerLayout.Surround714, SpeakerLayout.Stereo })
        {
            mixer.SelectOutput("", layout);
            Check(!mixer.DeviceOpen && mixer.ActiveLayout == null);
            long before = mixer.MixedFrames;
            engine.Tick(0.02);
            Check(mixer.DeviceOpen && mixer.ActiveLayout is { } actual && Enum.IsDefined(actual) && (int)actual <= (int)layout);
            Check(SpinWait.SpinUntil(() => mixer.MixedFrames >= before + 4096, 3000));
            Console.WriteLine($"[Audio] Requested {(int)layout} channels, opened {(int)mixer.ActiveLayout!.Value}");
        }
        mixer.SelectOutput("", SpeakerLayout.Stereo, true);
        long headphoneStart = mixer.MixedFrames;
        engine.Tick(0.02);
        Check(mixer.DeviceOpen && mixer.Headphones && mixer.ActiveLayout == SpeakerLayout.Stereo);
        Check(SpinWait.SpinUntil(() => mixer.MixedFrames >= headphoneStart + 8192, 3000));
        Console.WriteLine($"[Audio] Headphones · {mixer.MixedFrames - headphoneStart} frames on the worker");
        mixer.SelectOutput("Unavailable test endpoint");
        engine.Tick(0.02);
        Check(mixer.DeviceOpen && mixer.ActiveOutput == "" && voice.Playing && mixer.Headphones);
        mixer.SelectOutput("", SpeakerLayout.Stereo);
        Check(!mixer.Headphones);
        engine.Tick(0.02);
        Check(mixer.DeviceOpen && mixer.ActiveOutput == "");
        voice.Stop();
        voice.Loop = false;
        voice.Play();
        engine.Tick(0.01);
        Check(SpinWait.SpinUntil(() => voice.Time == voice.Duration, 3000));
        engine.Tick(0.01);
        Check(!voice.Playing && voice.BufferedBytes == 0 && mixer.Voices == 0);
        voice.Play();
        engine.Tick(0.01);
        engine.Dispose();
        Check(!mixer.DeviceOpen && !voice.Playing && mixer.MixerThreadId == 0);
    }

    public static void Run()
    {
        foreach (var (rate, channels) in new[] { (48000, 2), (44100, 1), (16000, 2), (96000, 1) })
        {
            int frames = 2 * rate + 13;
            var samples = new float[frames * channels];
            for (int i = 0; i < samples.Length; i++) samples[i] = Tone(i / channels, i % channels, rate);
            using var output = new MemoryStream();
            AudioStream.Save(output, new(rate, channels, samples), AudioCodec.Opus);
            var id = Guid.NewGuid();
            var bytes = output.ToArray();
            using var assets = Memory(id, bytes);
            using var audio = assets.StreamAudio(id);
            Check(audio.SampleRate == 48000 && audio.Channels == channels && audio.Codec == AudioCodec.Opus);
            Check(audio.Frames == Math.Round((double)frames * 48000 / rate) && audio.BufferedBytes == 0 && audio.PageReads == 0);
            using var decoded = assets.AcquireAudio(id);
            var pcm = decoded.Value.Samples;
            double error = 0;
            for (int i = 0; i < pcm.Length; i++)
            {
                double delta = pcm[i] - Tone(i / channels, i % channels, audio.SampleRate);
                error += delta * delta;
            }
            double rms = Math.Sqrt(error / pcm.Length);
            Console.WriteLine($"[Opus] {rate} Hz × {channels} · {bytes.Length} B vs {pcm.Length * 4} B PCM · RMS {rms:F5}");
            Check(rms < 0.09 && bytes.Length * 5 < pcm.Length * sizeof(float));
            Check(audio.Sample(pcm.Length - 1) == pcm[^1] && audio.PageReads == 1);
            for (int i = 30720; i < pcm.Length; i += 30720)
            {
                Check(audio.Sample(i) == pcm[i] && audio.Sample(i - channels) == pcm[i - channels]);
                Check(Math.Abs(pcm[i] - pcm[i - channels]) < 0.12f);
            }
            for (int i = 0; i < 45; i++)
            {
                int index = i * 70193 % pcm.Length;
                Check(audio.Sample(index) == pcm[index] && audio.BufferedBytes <= 240 * 1024);
            }
            var corrupt = bytes.ToArray();
            corrupt[^1] ^= 1;
            using var bad = Memory(id, corrupt);
            using var stream = bad.StreamAudio(id);
            Reject<InvalidDataException>(() => stream.Sample(pcm.Length - 1));
        }
        using var temp = new TestDirectory();
        var project = ProjectPaths.Create(temp.Root, "Audio settings");
        var builder = new ProjectBuilder(project);
        string wav = Path.Combine(project.Sources, "Music.wav");
        using (var w = new BinaryWriter(File.Create(wav)))
        {
            w.Write("RIFF"u8); w.Write(36 + 96000); w.Write("WAVEfmt "u8); w.Write(16);
            w.Write((short)1); w.Write((short)1); w.Write(48000); w.Write(96000); w.Write((short)2); w.Write((short)16);
            w.Write("data"u8); w.Write(96000);
            for (int i = 0; i < 48000; i++) w.Write((short)(Tone(i, 0, 48000) * 32767));
        }
        var original = builder.Build().Catalog["Music.wav"];
        ProjectPaths.WriteAtomic(wav + ".meta", JsonSerializer.SerializeToUtf8Bytes(
            new ImportSettings(original.Id, Codec: AudioCodec.Opus), ProjectPaths.Json));
        var changed = builder.Build();
        Check(changed.Built == 1 && original.Revision != changed.Catalog[original.Id].Revision);
        Check(builder.Build().Reused == 1);
        using var projectAssets = new AssetManager(project);
        using var encoded = projectAssets.StreamAudio(original.Id);
        Check(encoded.Codec == AudioCodec.Opus && encoded.Frames == 48000);
        Reject<InvalidDataException>(() => AudioStream.Save(Stream.Null, new(48000, 1, [float.NaN]), AudioCodec.Opus));
        Reject<InvalidDataException>(() => AudioStream.Save(Stream.Null, new(48000, 1, [1]), (AudioCodec)28));
    }
}
