using Starfall;
using Toy3D.Scenes;
using static Tests;

internal static class SoundCases
{
    internal static void Run(string root, bool device, string? preview = null)
    {
        var solo = new Game(new Turn([2,2,4,4, 0,0,0,0, 0,0,0,0, 0,0,0,0], 2, 0, 0, 0, 22, false));
        using var session = new Session(solo);
        using var sound = new Soundtrack(false);
        var events = new List<Cue>();
        session.Sound += (cue, rank) => { events.Add(cue); sound.Play(cue, rank); };
        var buffer = new float[9600];
        var mixer = sound.Mixer;
        sound.Update(.01, false, false);
        Check(mixer.Voices == 1 && sound.Music.Loop && sound.Music.Streaming);
        mixer.Mix(buffer);
        Check(buffer.All(float.IsFinite) && buffer.Max(v => Math.Abs(v)) is > .01f and < .25f);
        Check(sound.Music.Duration > 48 && sound.Music.BufferedBytes < 512 * 1024);
        sound.Music.Seek(sound.Music.Duration - .05);
        mixer.Mix(buffer);
        Check(sound.Music.Time is > .049 and < .051);
        Check(Math.Abs(buffer[4800] - buffer[4798]) < .05f);
        session.Move(Direction.Left);
        session.Tick(Session.Travel - .02f);
        Check(events.Count == 0 && session.Strikes.Count == 0);
        session.Tick(.03f);
        Check(events.SequenceEqual([Cue.Charge]) && session.Strikes.Count == 2 && mixer.Voices == 3);
        Check(session.Strikes.All(s => s.From != s.To && s.Charged));
        mixer.Mix(buffer);
        Check(buffer.Max(v => Math.Abs(v)) is > .10f and < 1);
        session.Tick(.15f);
        session.Move(Direction.Right);
        session.Tick(.15f);
        Check(events.Count == 2 && session.Strikes.Count >= 2);
        session.Tick(.6f);
        Check(session.Strikes.Count == 0);
        session.Activate(Button.Music);
        Check(solo.MusicMuted && !solo.Muted);
        sound.Update(.01, false, solo.MusicMuted);
        var paused = sound.Music.Time;
        mixer.Mix(buffer);
        Check(sound.Music.Time == paused && buffer.Any(p => p != 0));
        session.Activate(Button.Sound);
        sound.Update(.01, solo.Muted, solo.MusicMuted);
        mixer.Mix(buffer);
        Check(buffer.All(v => v == 0));
        var path = Path.Combine(root, "music.json");
        solo.Store(path);
        var restored = Game.Load(path);
        Check(restored.MusicMuted && restored.Muted);
        sound.Update(.02, false, false);
        using var pcm = preview == null ? null : new BinaryWriter(File.Open(preview, FileMode.CreateNew));
        for (int step = 0; step < 50; step++)
        {
            if (step is 6 or 12 or 14 or 16 or 28) sound.Play(Cue.Merge, 2 + step % 7);
            if (step == 21) sound.Play(Cue.Charge, 9);
            if (step == 36) sound.Play(Cue.Win, 11);
            mixer.Mix(buffer);
            Check(buffer.All(v => float.IsFinite(v) && Math.Abs(v) < 1));
            if (pcm != null) foreach (float sample in buffer) pcm.Write((short)(sample * short.MaxValue));
        }
        Check(mixer.Voices == 1 && sound.Music.Time > 4.9);
        if (!device) return;
        // Open the actual driver with a silent master. Do not change the system's volume.
        using var live = new Soundtrack(true);
        live.Play(Cue.Merge, 5);
        live.Update(.02, true, false);
        Console.WriteLine($"[Starfall] PCM device open={live.Mixer.DeviceOpen}");
        if (live.Mixer.DeviceOpen)
            Check(SpinWait.SpinUntil(() => live.Mixer.MixedFrames >= 1024, 2000));
    }
}
