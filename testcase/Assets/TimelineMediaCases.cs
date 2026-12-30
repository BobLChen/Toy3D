using System.Numerics;
using System.Text.Json;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class TimelineMediaCases
{
    public static void Run()
    {
        using var temp = new TestDirectory();
        var project = ProjectPaths.Create(temp.Root, "Cut");
        var builder = new ProjectBuilder(project);
        var json = new JsonSerializerOptions(ProjectPaths.Json) { IncludeFields = true };
        var motion = new ModelAnimation(1, 2, [new(0, TrackType.Position, "",
            [new(1, default, 0), new(2, new(8, 0, 0, 0), 0)])]);
        File.WriteAllBytes(Path.Combine(project.Sources, "Move.anim"), JsonSerializer.SerializeToUtf8Bytes(motion, json));
        using (var w = new BinaryWriter(File.Create(Path.Combine(project.Sources, "Tone.wav"))))
        {
            w.Write("RIFF"u8); w.Write(36 + 96000); w.Write("WAVEfmt "u8); w.Write(16);
            w.Write((short)1); w.Write((short)1); w.Write(48000); w.Write(96000); w.Write((short)2); w.Write((short)16);
            w.Write("data"u8); w.Write(96000);
            for (int i = 0; i < 48000; i++) w.Write((short)(i < 12000 ? 4096 : 16384));
        }
        var assets = builder.Build().Catalog;
        var clip = assets["Move.anim"].Id;
        var sound = assets["Tone.wav"].Id;
        using var world = new SceneWorld();
        var director = world.Add<Timeline>(world.Create("Edit"));
        director.Duration = 2;
        var actor = world.Create("Actor");
        actor.Transform.Position = new(9, 0, 0);
        var animator = world.Add<AnimationPlayer>(actor);
        var source = world.Add<AudioSource>(actor);
        source.Spatial = false;
        source.Loop = true;
        var track = world.Add<TimelineTrack>(actor);
        track.Director = director.Node;
        var move = new TimelineClip(AssetKind.Animation, clip, 0.5, 0.75, 0.125);
        var voice = new TimelineClip(AssetKind.Audio, sound, 0.5, 0.25, 0.25);
        Check(track.AddClip(voice) == 0);
        Check(track.AddClip(move) == 0);
        Check(track.AddClip(voice with { Start = 1 }) == 2);
        track.EditClip(2, voice with { Start = 0.75, Offset = 0 });
        Check(track.ClipAt(2).Start == 0.75 && track.ClipCount == 3);
        Reject<InvalidDataException>(() => track.AddClip(move));
        Reject<InvalidDataException>(() => track.EditClip(1, voice with { Asset = Guid.Empty }));
        Reject<InvalidDataException>(() => track.EditClip(0, move with { Offset = double.PositiveInfinity }));
        Reject<InvalidDataException>(() => track.EditClip(1, voice with { Start = 1.9 }));
        Reject<InvalidDataException>(() => track.EditClip(1, voice with { Length = 0 }));
        Reject<InvalidDataException>(() => track.EditClip(1, voice with { Kind = AssetKind.Shader }));
        Check(track.ClipAt(1) == voice);
        world.Save(Path.Combine(project.Sources, "Film.toy3d"));
        project.Configure(project.Settings with { StartupScene = "Film.toy3d" });
        string output = Path.Combine(temp.Root, "Cooked");
        builder.Cook(output);
        using var store = new AssetManager(new ProjectPaths(output), 0);
        Check(store.Catalog["Film.toy3d"].Dependencies.ToHashSet().SetEquals([sound, clip]));
        using var scene = SceneWorld.Deserialize(world.Serialize());
        var lane = scene.Find<TimelineTrack>(track.Id)!;
        Check(lane.ClipCount == 3 && lane.ClipAt(0) == move && lane.ClipAt(1) == voice);
        var sequence = scene.Find<Timeline>(director.Id)!;
        var player = scene.Find<AnimationPlayer>(animator.Id)!;
        var audio = scene.Find<AudioSource>(source.Id)!;
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(scene, store));
        engine.Start();
        Check(store.ResidentCount == 0 && !audio.Playing && player.ActiveClip == Guid.Empty);
        sequence.Seek(0.5);
        Check(store.ResidentCount == 2 && player.ActiveClip == clip && !player.Playing && player.Time == 0.125);
        Check(audio.Playing && audio.Time == 0.25 && audio.Sound == Guid.Empty && audio.Loop && player.Clip == Guid.Empty);
        Check(player.Node.Transform.Position.X == 1);
        var buffer = new float[2 * 13000];
        scene.Audio.Mix(buffer);
        Check(buffer.AsSpan(0, 24000).IndexOfAnyExcept(0.5f) < 0 && buffer.AsSpan(24000).IndexOfAnyExcept(0f) < 0);
        Check(!audio.Playing && store.ResidentCount == 1);
        engine.Tick(0.1);
        Check(!audio.Playing && Math.Abs(player.Time - 0.225) < 1e-6);
        sequence.Seek(0.75);
        Check(audio.Time == 0 && audio.Playing);
        scene.Audio.Mix(buffer.AsSpan(0, 2));
        Check(buffer[0] == 0.125f);
        sequence.Pause();
        Check(!audio.Playing && store.ResidentCount == 1);
        sequence.Seek(0.6);
        Check(!audio.Playing && Math.Abs(player.Node.Transform.Position.X - 1.8f) < 1e-5);
        sequence.Speed = 2;
        sequence.Play();
        scene.Audio.Mix(buffer.AsSpan(0, 960));
        Check(Math.Abs(audio.Time - 0.37) < 1e-6);
        sequence.Seek(1.25);
        Check(!audio.Playing && player.ActiveClip == Guid.Empty && store.ResidentBytes == 0);
        Check(player.Node.Transform.Position.X == 9);
        sequence.Loop = true;
        sequence.Seek(1.9);
        engine.Tick(0.325);
        Check(Math.Abs(sequence.Time - 0.55) < 1e-6 && audio.Playing && player.ActiveClip == clip);
        for (int i = 0; i < 256; i++)
        {
            sequence.Seek(0.51 + i % 30 * 0.01);
            Check(audio.Playing && scene.Audio.Voices == 1 && store.ResidentCount == 2);
            sequence.Seek(1.4);
            Check(!audio.Playing && store.ResidentCount == 0);
        }
        audio.Streaming = true;
        sequence.Seek(0.5);
        Check(audio.Playing && store.ResidentCount == 1);
        scene.Audio.Mix(buffer.AsSpan(0, 48));
        Check(buffer[0] == 0.5f && audio.BufferedBytes > 0);
        lane.Enabled = false;
        engine.Tick(0.01);
        Check(!audio.Playing && audio.BufferedBytes == 0 && store.ResidentCount == 0);
        lane.Enabled = true;
        sequence.Seek(0.5);
        var left = scene.Settings.MainCamera = scene.Add<Camera>(scene.Create("Left"));
        var right = scene.Add<Camera>(scene.Create("Right"));
        left.Node.Transform.Position = -Vector3.UnitX;
        right.Node.Transform.Position = Vector3.UnitX * 3;
        audio.Spatial = true;
        sequence.SetCut(0.5, right);
        sequence.Seek(0.5);
        scene.Audio.Mix(buffer.AsSpan(0, 2));
        Check(buffer[0] > 0.4f && buffer[1] == 0);
        sequence.SetCut(0.5, left);
        scene.Audio.Mix(buffer.AsSpan(0, 2));
        Check(buffer[0] == 0 && buffer[1] > 0.4f);
        lane.RemoveClip(2);
        Check(!audio.Playing && store.ResidentCount == 0 && lane.ClipCount == 2);
        sequence.Seek(0.55);
        scene.Remove(lane);
        Check(!audio.Playing && store.ResidentCount == 0);
        Console.WriteLine("[Timeline] Trimmed sound, paired animation, 256 seeks, streaming, cooked dependencies and release");
    }
}
