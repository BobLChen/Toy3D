using System.Numerics;
using System.Text.Json;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class SurroundImportCases
{
    private const int Rate = 48000;
    private static readonly (int Channels, uint Mask)[] Layouts = [(6, 0x3F), (6, 0x60F), (8, 0x63F), (12, 0x2D63F)];

    public static void Run()
    {
        foreach (var (channels, mask) in Layouts)
        {
            var pcm = Wave(channels, mask, Rate, 24, 17051);
            var sound = AudioClip.Decode(pcm);
            Check(sound.ChannelMask == mask && sound.Frames == 17051 && sound.Channels == channels);
            Check(AudioClip.Decode(Wave(channels, mask, Rate, 32, 101)).ChannelMask == mask);
            for (int i = 0; i < sound.Samples.Length; i += 29)
                Check(Math.Abs(Tone(i / channels, i % channels, Rate) - sound.Samples[i]) < 1e-6f);
            foreach (var codec in Enum.GetValues<AudioCodec>()) Pages(sound, codec);
            Routing(channels, mask);
            Invalid(pcm);
        }
        Project(8, 0x63F);
        Project(12, 0x2D63F);
    }

    private static float Tone(int frame, int channel, int rate)
    {
        int hz = channel == 3 ? 65 : 293 + 113 * channel;
        return 0.32f * (float)Math.Sin(2 * Math.PI * hz * frame / rate);
    }

    private static byte[] Wave(int channels, uint mask, int rate, int bits, int frames)
    {
        using var bytes = new MemoryStream();
        using var w = new BinaryWriter(bytes);
        int align = channels * bits / 8, data = frames * align;
        w.Write("RIFF"u8); w.Write(60 + data); w.Write("WAVEfmt "u8); w.Write(40);
        w.Write((ushort)0xFFFE); w.Write((ushort)channels); w.Write(rate); w.Write(rate * align);
        w.Write((ushort)align); w.Write((ushort)bits); w.Write((ushort)22); w.Write((ushort)bits); w.Write(mask);
        w.Write(new Guid(bits == 32 ? "00000003-0000-0010-8000-00aa00389b71" :
            "00000001-0000-0010-8000-00aa00389b71").ToByteArray());
        w.Write("data"u8); w.Write(data);
        for (int i = 0; i < frames; i++)
        for (int c = 0; c < channels; ++c)
        {
            float value = Tone(i, c, rate);
            if (bits == 32) w.Write(value);
            else if (bits == 16) w.Write((short)(value * 32768));
            else
            {
                int v = (int)(value * 8388608);
                w.Write((byte)v); w.Write((byte)(v >> 8)); w.Write((byte)(v >> 16));
            }
        }
        return bytes.ToArray();
    }

    private static void Invalid(byte[] bytes)
    {
        foreach (int offset in new[] { 20, 22, 28, 32, 36, 38, 40, 44, 54, 64 })
        {
            var broken = bytes.ToArray();
            broken[offset] ^= 0x80;
            Reject<InvalidDataException>(() => AudioClip.Decode(broken));
        }
        var invalid = AudioClip.Decode(bytes) with { ChannelMask = 0xF };
        foreach (var codec in Enum.GetValues<AudioCodec>())
            Reject<InvalidDataException>(() => AudioStream.Save(Stream.Null, invalid, codec));
        Reject<InvalidDataException>(() => AudioClip.Decode(bytes.AsSpan(0, bytes.Length - 1)));
        Reject<InvalidDataException>(() => AudioClip.Decode(Wave(6, 0, Rate, 16, 9)));
        Reject<InvalidDataException>(() => AudioClip.Decode(Wave(4, 0x33, Rate, 32, 12)));
        Reject<InvalidDataException>(() => AudioClip.Decode(Wave(12, 0x2E63F, Rate, 16, 12)));
        Reject<InvalidDataException>(() => AudioClip.Decode(Wave(8, 0x2D63F, Rate, 16, 12)));
    }

    private static void Pages(AudioClip clip, AudioCodec codec)
    {
        using var file = new MemoryStream();
        AudioStream.Save(file, clip, codec);
        var id = Guid.NewGuid();
        using var assets = OpusCases.Memory(id, file.ToArray());
        using var stream = assets.StreamAudio(id);
        Check(stream.BufferedBytes == 0 && stream.ChannelMask == clip.ChannelMask && stream.Codec == codec);
        using var lease = assets.AcquireAudio(id);
        var decoded = lease.Value;
        int channels = clip.Channels;
        Check(decoded.ChannelMask == clip.ChannelMask && decoded.Frames == clip.Frames);
        double worst = 0;
        for (int c = 0; c < channels; ++c)
        {
            double error = 0;
            for (int i = c; i < decoded.Samples.Length; i += channels)
            {
                double delta = decoded.Samples[i] - clip.Samples[i];
                error += delta * delta;
            }
            worst = Math.Max(worst, Math.Sqrt(error / decoded.Frames));
        }
        Console.WriteLine($"[Surround] {codec}, mask {clip.ChannelMask:X}, {file.Length} B, worst channel RMS {worst:F5}");
        Check(codec == AudioCodec.Pcm ? worst == 0 : worst < 0.08 && file.Length < decoded.Samples.Length);
        int page = (codec == AudioCodec.Pcm ? AssetFile.BlockSize / sizeof(float) : 30720) / channels;
        foreach (int frame in new[] { page - 1, page, 2 * page - 1, clip.Frames - 1, 0, page + 3 })
        {
            Check(SpinWait.SpinUntil(() => stream.PrepareWindow(frame, true) > frame, 5000), "Asynchronous boundary");
            long reads = stream.PageReads;
            for (int i = 0; i < 2 * channels; i++)
            {
                int index = (frame * channels + i) % decoded.Samples.Length;
                Check(stream.Sample(index) == decoded.Samples[index]);
            }
            Check(reads == stream.PageReads && stream.BufferedBytes <= 256 * 1024);
        }
        var corrupt = file.ToArray();
        corrupt[^1] ^= 0x40;
        using var broken = OpusCases.Memory(id, corrupt);
        using var damaged = broken.StreamAudio(id);
        Reject<InvalidDataException>(() => damaged.Sample(decoded.Samples.Length - 1));
        var wrongVersion = file.ToArray();
        wrongVersion[5] -= 2;
        using var malformed = OpusCases.Memory(id, wrongVersion);
        Reject<InvalidDataException>(() => malformed.StreamAudio(id));
    }

    private static void Routing(int channels, uint mask)
    {
        var impulses = new float[channels * channels];
        for (int i = 0; i < channels; ++i) impulses[i * channels + i] = 0.25f;
        var id = Guid.NewGuid();
        using var bytes = new MemoryStream();
        AudioStream.Save(bytes, new(Rate, channels, impulses) { ChannelMask = mask });
        using var assets = OpusCases.Memory(id, bytes.ToArray());
        using var world = new SceneWorld();
        var voice = world.Add<AudioSource>(world.Create("Bed"));
        voice.Sound = id;
        voice.Loop = true;
        voice.Spatial = false;
        var mixer = world.Audio;
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(world, assets));
        engine.Start();
        foreach (bool streaming in new[] { false, true })
        {
            voice.Stop();
            voice.Streaming = streaming;
            voice.Play();
            foreach (var layout in Enum.GetValues<SpeakerLayout>())
            {
                int stride = (int)layout;
                var output = new float[stride * channels];
                voice.Spatial = false;
                voice.Seek(0);
                mixer.Mix(output, layout);
                for (int input = 0; input < channels; ++input)
                for (int target = 0; target < stride; ++target)
                {
                    float expect = input == target ? 1 : 0;
                    if (stride == 2 && input > 1)
                        expect = input == 2 ? 0.70710678f : input == 3 || input % 2 != target ? 0 : channels == 6 ? 0.70710678f : 0.5f;
                    else if (input >= 8 && stride < 12)
                        expect = target == (input < 10 ? input - 8 : input - 6) ? 0.70710678f : 0;
                    else if (stride == 6 && channels >= 8 && input >= 4)
                        expect = target == 4 + input % 2 ? 0.70710678f : 0;
                    else if (stride >= 8 && mask == 0x60F && input >= 4) expect = target == input + 2 ? 1 : 0;
                    Check(Math.Abs(output[input * stride + target] - 0.25f * expect) < 1e-6f);
                }
                mixer.MixRealtime(output, layout);
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 128; ++i) mixer.MixRealtime(output, layout);
                Check(GC.GetAllocatedBytesForCurrentThread() == before, "Resident surround mixing allocated");
            }
            voice.Spatial = true;
            voice.Node.Transform.Position = -Vector3.UnitZ;
            var spatial = new float[8 * channels];
            voice.Seek(0);
            mixer.Mix(spatial, SpeakerLayout.Surround71);
            for (int i = 0; i < channels; ++i)
            for (int j = 0; j < 8; ++j)
            {
                float expected = i == 3 ? j == 3 ? 0.25f : 0 : j == 2 ? 0.25f / (channels - 1) : 0;
                Check(Math.Abs(spatial[i * 8 + j] - expected) < 1e-6f);
            }
        }
        voice.Stop();
        Check(voice.BufferedBytes == 0 && mixer.Voices == 0);
    }

    private static void Project(int channels, uint mask)
    {
        using var temp = new TestDirectory();
        var project = ProjectPaths.Create(temp.Root, "Surround");
        var file = Path.Combine(project.Sources, "Score.wav");
        File.WriteAllBytes(file, Wave(channels, mask, 44100, 16, 11025));
        var builder = new ProjectBuilder(project);
        var sound = builder.Build().Catalog["Score.wav"];
        ProjectPaths.WriteAtomic(file + ".meta", JsonSerializer.SerializeToUtf8Bytes(
            new ImportSettings(sound.Id, Codec: AudioCodec.Opus), ProjectPaths.Json));
        var result = builder.Build();
        Check(result.Built == 1 && result.Catalog[sound.Id].Revision != sound.Revision && builder.Build().Reused == 1);
        using var assets = new AssetManager(project);
        using var stream = assets.StreamAudio(sound.Id);
        Check(stream.ChannelMask == mask && stream.SampleRate == Rate && stream.Frames == 12000);
        using var lease = assets.AcquireAudio(sound.Id);
        for (int c = 0; c < channels; c++)
        {
            double error = 0;
            for (int frame = 0; frame < stream.Frames; frame++)
                error += Math.Pow(lease.Value.Samples[channels * frame + c] - Tone(frame, c, Rate), 2);
            Check(Math.Sqrt(error / stream.Frames) < 0.08);
        }
    }
}
