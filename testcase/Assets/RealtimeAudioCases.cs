using System.Diagnostics;
using Toy3D.Assets;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class RealtimeAudioCases
{
    private sealed class TestStore(byte[] bytes) : IAssetStore, IDisposable
    {
        public volatile bool Watch;
        public readonly ManualResetEventSlim Entered = new(), Resume = new(true);
        private readonly int _caller = Environment.CurrentManagedThreadId;
        public int MainReads, Open;

        public Stream OpenRead(AssetRecord record)
        {
            Interlocked.Increment(ref Open);
            return new File(this, bytes);
        }

        private sealed class File(TestStore store, byte[] data) : MemoryStream(data, writable: false)
        {
            public override int Read(Span<byte> buffer)
            {
                if (store.Watch)
                {
                    if (store._caller == Environment.CurrentManagedThreadId) Interlocked.Increment(ref store.MainReads);
                    store.Entered.Set();
                    if (!store.Resume.Wait(5000)) throw new IOException("Timed out waiting for the test reader.");
                }
                return base.Read(buffer);
            }

            protected override void Dispose(bool disposing)
            {
                if (CanRead) Interlocked.Decrement(ref store.Open);
                base.Dispose(disposing);
            }
        }

        public void Dispose()
        {
            Resume.Set();
            Check(SpinWait.SpinUntil(() => Volatile.Read(ref Open) == 0, 5000));
            Entered.Dispose();
            Resume.Dispose();
        }
    }

    public static void Run()
    {
        foreach (var (codec, channels, rate) in new[] { (AudioCodec.Pcm, 2, 192000), (AudioCodec.Opus, 2, 48000),
            (AudioCodec.Pcm, 1, 44100), (AudioCodec.Opus, 1, 48000),
            (AudioCodec.Pcm, 6, 48000), (AudioCodec.Opus, 8, 48000),
            (AudioCodec.Pcm, 12, 48000), (AudioCodec.Opus, 12, 48000) })
        {
            int count = (codec == AudioCodec.Opus ? 30720 : 32768) / channels * channels * 3 + channels;
            var audio = new float[count];
            for (int i = 0; i < count; i++) audio[i] = (float)(0.32 * Math.Sin(0.1 * i) + 0.11);
            using var output = new MemoryStream();
            AudioStream.Save(output, new(rate, channels, audio), codec);
            var bytes = output.ToArray();
            var id = Guid.NewGuid();
            var asset = new AssetRecord(id, "Music.wav", AssetKind.Audio, new string('A', 64), new string('B', 64),
                bytes.Length, [], AssetStorage.Library);
            using var store = new TestStore(bytes);
            using var assets = new AssetManager(new AssetCatalog(new(1, [asset])), store);
            using var reference = assets.AcquireAudio(id);
            var clip = reference.Value;
            using var scene = new SceneWorld();
            var music = scene.Add<AudioSource>(scene.Create("Music"));
            var fx = scene.Add<AudioSource>(scene.Create("FX"));
            fx.Sound = music.Sound = id;
            music.Spatial = fx.Spatial = false;
            fx.Loop = music.Loop = music.Streaming = true;
            using var host = new EngineHost();
            host.Add(new SceneSimulation(scene, assets));
            host.Start();
            int stride = Math.Max(2, channels);
            var layout = (SpeakerLayout)stride;
            var block = new float[256 * stride];
            store.Resume.Reset();
            store.Watch = true;
            try
            {
                scene.Audio.MixRealtime(block, layout);
                Check(store.Entered.Wait(3000) && store.MainReads == 0);
                Check(music.Time == 0 && music.StarvedFrames == block.Length / stride && fx.Time > 0);
                Check(block[0] == clip.Samples[0] && block[stride - 1] == clip.Samples[channels - 1] && block.Any(v => v != 0));
                for (int i = 0; i < 50; i++) scene.Audio.MixRealtime(block, layout);
                Check(music.Time == 0 && music.StarvedFrames == 51 * 256 && fx.Time > 0);
            }
            finally { store.Resume.Set(); }
            fx.Stop();
            var elapsed = Stopwatch.StartNew();
            int played = 0;
            foreach (float pitch in new[] { 0.5f, 1, 4 })
            {
                music.Pitch = pitch;
                double cursor = clip.Frames - 1.5;
                music.Seek(cursor / rate);
                cursor = cursor / rate * rate;
                for (int i = 0; i < 280;)
                {
                    if (elapsed.Elapsed.TotalSeconds > 15) throw new TimeoutException("No streaming progress.");
                    long delayed = music.StarvedFrames;
                    scene.Audio.MixRealtime(block, layout);
                    int outputFrames = block.Length / stride - (int)(music.StarvedFrames - delayed);
                    if (outputFrames == 0) { Thread.Sleep(1); continue; }
                    for (int frame = 0; frame < outputFrames; frame++)
                    {
                        int a = (int)cursor, b = (a + 1) % clip.Frames;
                        for (int side = 0; side < stride; side++)
                        {
                            int channel = side % channels;
                            float expected = float.Lerp(clip.Samples[a * channels + channel],
                                clip.Samples[b * channels + channel], (float)(cursor - a));
                            if (Math.Abs(block[stride * frame + side] - expected) > 1e-6f)
                                throw new InvalidOperationException($"Stream mismatch at {cursor} with {codec} {pitch}x.");
                        }
                        cursor = (cursor + (double)rate * pitch / AudioMixer.SampleRate) % clip.Frames;
                    }
                    Check(Math.Abs(music.Time - cursor / rate) < 1e-9 && music.BufferedBytes <= 256 * 1024);
                    played += outputFrames;
                    i++;
                }
            }
            Check(played > 150000 && store.MainReads == 0);
            Console.WriteLine($"[Realtime] {codec} {rate} Hz {channels} ch · {played} frames · {store.MainReads} mixing-thread page reads");
            music.Stop();
            store.Watch = false;
            Check(SpinWait.SpinUntil(() => Volatile.Read(ref store.Open) == 0, 3000));
            music.Play();
            store.Entered.Reset();
            store.Resume.Reset();
            store.Watch = true;
            try
            {
                scene.Audio.MixRealtime(block, layout);
                Check(store.Entered.Wait(3000));
                music.Stop();
                Check(scene.Audio.Voices == 0 && music.BufferedBytes == 0 && store.Open == 1);
            }
            finally { store.Resume.Set(); }
            Check(SpinWait.SpinUntil(() => Volatile.Read(ref store.Open) == 0, 3000));
            store.Watch = false;
            bytes[^1] ^= 1;
            music.Play();
            music.Seek((clip.Frames - 0.5) / rate);
            for (int i = 0; i < 3000 && music.Playing; i++) { scene.Audio.MixRealtime(block, layout); Thread.Sleep(1); }
            Check(!music.Playing && scene.Audio.Voices == 0);
        }
    }
}
