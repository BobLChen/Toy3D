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

    public static void PageQueue()
    {
        const int frames = 16384, count = 256;
        var input = new float[frames * 2 * 3 + 2];
        for (int i = 0; i < input.Length; i++) input[i] = ((i % 101) - 50) / 64f;
        using var output = new MemoryStream();
        AudioStream.Save(output, new(AudioMixer.SampleRate, 2, input));
        byte[] bytes = output.ToArray();
        var id = Guid.NewGuid();
        var record = new AssetRecord(id, "Stream.wav", AssetKind.Audio, new string('C', 64), new string('D', 64),
            bytes.Length, [], AssetStorage.Library);
        using var store = new TestStore(bytes);
        using var assets = new AssetManager(new AssetCatalog(new(1, [record])), store);
        using (var stream = assets.StreamAudio(id))
        {
            store.Watch = true;
            var elapsed = Stopwatch.StartNew();
            void Read(int page)
            {
                int frame = page * frames;
                while (stream.ReadFrames(frame, true, true).IsEmpty)
                {
                    if (elapsed.ElapsedMilliseconds > 15000) throw new TimeoutException("Stream reader stalled.");
                    Thread.Yield();
                }
                Check(stream.Sample(frame * 2) == input[frame * 2]);
            }
            for (int i = 0; i < 16; i++) Read(i % 4);
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < count; i++) Read(i % 4);
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"[Audio queue] {count} page transitions, {ms:F2} ms, {allocated} B on mixing thread");
            Check(stream.PageReads is >= count + 16 and <= count + 17 && store.MainReads == 0);
            Check(stream.BufferedBytes == 256 * 1024);
        }
        Check(SpinWait.SpinUntil(() => Volatile.Read(ref store.Open) == 0, 3000));

        store.Watch = false;
        using (var stream = assets.StreamAudio(id))
        {
            store.Entered.Reset();
            store.Resume.Reset();
            store.Watch = true;
            try
            {
                Check(stream.PrepareWindow(0, true) == 0 && store.Entered.Wait(3000));
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 4096; i++) Check(stream.ReadFrames(i, true, true).IsEmpty);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Console.WriteLine($"[Audio queue] 4096 delayed requests, {allocated} B on mixing thread");
                Check(allocated == 0 && stream.PageReads == 0 && store.MainReads == 0);
            }
            finally { store.Resume.Set(); }
            Check(stream.Sample(0) == input[0] && stream.PageReads == 1);
        }
        store.Watch = false;
        for (int i = 0; i < 128; i++)
        {
            using var stream = assets.StreamAudio(id);
            stream.PrepareWindow((i & 3) * frames, true);
            stream.Dispose();
            Reject<ObjectDisposedException>(() => stream.ReadFrames(0, true, false));
        }
        Check(SpinWait.SpinUntil(() => Volatile.Read(ref store.Open) == 0, 5000));

        // Observe a delayed checksum failure once, then reuse the same worker
        // for a different page. No damaged samples can become visible.
        bytes[^1] ^= 1;
        using (var stream = assets.StreamAudio(id))
        {
            store.Watch = true;
            for (int i = 0; i < 8; i++)
            {
                Reject<InvalidDataException>(() => SpinWait.SpinUntil(() =>
                    !stream.ReadFrames(frames * 3, true, false).IsEmpty, 3000));
                int first = i % 2 * frames;
                Check(SpinWait.SpinUntil(() => !stream.ReadFrames(first, true, false).IsEmpty, 3000));
                Check(stream.Sample(first * 2) == input[first * 2] && store.MainReads == 0);
            }
        }
        Check(SpinWait.SpinUntil(() => Volatile.Read(ref store.Open) == 0, 5000));
    }

    public static void Run()
    {
        foreach (var (codec, channels, rate) in new[] { (AudioCodec.Pcm, 2, 192000), (AudioCodec.Opus, 2, 48000),
            (AudioCodec.Pcm, 1, 44100), (AudioCodec.Opus, 1, 48000),
            (AudioCodec.Pcm, 1, 48000), (AudioCodec.Pcm, 2, 48000),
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
            int pageFrames = (codec == AudioCodec.Opus ? 30720 : 32768) / channels;
            using (var stream = assets.StreamAudio(id))
            {
                Reject<ArgumentOutOfRangeException>(() => stream.ReadFrames(-1, false, false));
                Reject<ArgumentOutOfRangeException>(() => stream.ReadFrames(clip.Frames, true, false));
                foreach (int frame in new[] { 0, pageFrames - 1, pageFrames, pageFrames * 2 - 7, clip.Frames - 1, 0 })
                {
                    int available = Math.Min(pageFrames - frame % pageFrames, clip.Frames - frame);
                    var expected = clip.Samples.AsSpan(frame * channels, available * channels);
                    Check(stream.ReadFrames(frame, false, false).SequenceEqual(expected));
                    Check(stream.BufferedBytes <= 256 * 1024 && stream.Sample(frame * channels) == expected[0]);
                }
            }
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
            if (rate == AudioMixer.SampleRate && channels <= 2)
            {
                fx.Paused = true;
                ReadyTail(scene.Audio, music, clip, pageFrames, store);
                music.Stop();
                music.Play();
                fx.Paused = false;
                store.Entered.Reset();
            }
            store.Resume.Reset();
            store.Watch = true;
            try
            {
                fx.Paused = true;
                music.Volume = 0;
                scene.Audio.MixRealtime(block, layout);
                Check(Math.Abs(music.Time - 256d / AudioMixer.SampleRate) < 1e-12 && music.StarvedFrames == 0);
                Check(!store.Entered.IsSet && music.BufferedBytes == 0 && !block.AsSpan().ContainsAnyExcept(0f));
                long priorStarvation = scene.Audio.Statistics.StarvedVoiceFrames;
                music.Seek(0);
                music.Volume = 1;
                fx.Paused = false;
                scene.Audio.MixRealtime(block, layout);
                Check(store.Entered.Wait(3000) && store.MainReads == 0);
                Check(music.Time == 0 && music.StarvedFrames == block.Length / stride && fx.Time > 0);
                Check(block[0] == clip.Samples[0] && block[stride - 1] == clip.Samples[channels - 1] && block.Any(v => v != 0));
                for (int i = 0; i < 50; i++) scene.Audio.MixRealtime(block, layout);
                Check(music.Time == 0 && music.StarvedFrames == 51 * 256 && fx.Time > 0);
                var totals = scene.Audio.Statistics;
                Check(totals.StarvedVoiceFrames == priorStarvation + music.StarvedFrames);
                Check(totals.Voices == 2 && totals.Streams == 1 && totals.StreamBufferBytes == music.BufferedBytes &&
                    totals.ResidentSampleBytes == fx.BufferedBytes);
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
                long missed = scene.Audio.Statistics.StarvedVoiceFrames;
                music.Stop();
                var retired = scene.Audio.Statistics;
                Check(retired.StreamBufferBytes == 0 && retired.StarvedVoiceFrames == missed && missed > 0);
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

    private static void ReadyTail(AudioMixer mixer, AudioSource source, AudioClip clip, int pageFrames, TestStore store)
    {
        const int tail = 257;
        var output = new float[512 * 2];
        mixer.Mix(new float[2 * (pageFrames - tail)]);
        store.Resume.Reset();
        store.Watch = true;
        try
        {
            mixer.MixRealtime(output);
            Check(store.Entered.Wait(3000) && store.MainReads == 0);
            Check(source.StarvedFrames == 512 - tail && source.Time == (double)pageFrames / clip.SampleRate);
            CheckSamples(pageFrames - tail, tail);
            Check(output.AsSpan(2 * tail).IndexOfAnyExcept(0f) == -1);
        }
        finally { store.Resume.Set(); }
        Check(SpinWait.SpinUntil(() =>
        {
            mixer.MixRealtime(output);
            return source.Time > (double)pageFrames / clip.SampleRate;
        }, 5000));
        Check(source.Time == (double)(pageFrames + 512) / clip.SampleRate && store.MainReads == 0);
        CheckSamples(pageFrames, 512);
        store.Watch = false;

        void CheckSamples(int start, int count)
        {
            for (int i = 0; i < count; i++)
            {
                int frame = (start + i) * clip.Channels;
                Check(output[2 * i] == clip.Samples[frame]);
                Check(output[2 * i + 1] == clip.Samples[frame + clip.Channels - 1]);
            }
        }
    }
}
