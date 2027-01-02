using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Scenes;
using static Tests;

if (args is ["--hearing"])
{
    Measure("Spatial audio and AI hearing", Sound);
    return;
}

if (args is [] or ["--audio-queue"]) Measure("Audio page dispatch and retirement", RealtimeAudioCases.PageQueue);
if (args is ["--audio-queue"]) return;
if (args is [] or ["--integrity"]) Measure("Library integrity, shared blobs and recovery", IntegrityCases.Run);
if (args is ["--integrity"]) return;
if (args is [] or ["--moves"]) Measure("Project moves, trash and concurrent builds", MoveCases.Run);
if (args is ["--moves"]) return;
if (args is [] or ["--clip-io"]) Measure("Animation storage, cues and legacy reads", ClipStorageCases.Run);
if (args is ["--clip-io"]) return;
if (args is [] or ["--sparse-poses"]) Measure("Sparse animation playback and track handoff", SparsePoseCases.Run);
if (args is ["--sparse-poses"]) return;
if (args is ["--release"])
{
    Measure("Windows release verification, ZIP and content patch", ReleaseCases.Run);
    return;
}
if (args is [] or ["--cook"]) Measure("Verified game content and publication", CookingCases.Run);
if (args is ["--cook"]) return;
if (args is [] or ["--rescan"]) Measure("Project path lookups and incremental scans", RescanCases.Run);
if (args is ["--rescan"]) return;
if (args is ["--watch"])
{
    Measure("live reload", () => Watch().GetAwaiter().GetResult());
    return;
}
if (args is [] or ["--raw-import"]) Measure("Streaming raw imports and source consistency", RawImportCases.Run);
if (args is ["--raw-import"]) return;
if (args is [] or ["--atomic"]) Measure("Atomic span and stream writes", AtomicWrites);
if (args is ["--atomic"]) return;

if (args is ["--merge-project", var mergeDirectory])
{
    MergeCases.Create(mergeDirectory);
    return;
}
if (args is ["--skin"])
{
    Measure("Skin weight expansion and normalized poses", SkinBindingCases.Run);
    return;
}
if (args is ["--catalog"])
{
    Measure("Catalog depth, cycle detection and reverse references", CatalogCases.Run);
    return;
}
if (args is ["--cache"])
{
    Measure("cache", Cache);
    CacheCases.Run();
    return;
}
if (args is ["--live"])
{
    Measure("Concurrent live scene and prefab exchange", LiveCases.Run);
    return;
}
if (args is ["--merge"])
{
    Measure("Shared scene and prefab revisions, conflicts and stale saves", MergeCases.Run);
    return;
}
if (args is ["--surface-project", var surfaceProject])
{
    var project = StarterProject.Create(surfaceProject);
    project.Configure(project.Settings with { Name = "Shader graph smoke test" });
    return;
}
if (args is ["--map-project", var mapProject])
{
    var project = StarterProject.Create(mapProject);
    project.Configure(project.Settings with { Name = "Texture map smoke test" });
    return;
}
if (args is ["--shader-build"])
{
    Measure("shader imports", Shader);
    return;
}
if (args is [] or ["--surface"]) Measure("Surface graph validation and embedded shader includes", ShaderGraphCases.Template);
if (args is ["--surface"])
{
    Measure("Surface graph compilation, layouts and packaging", ShaderGraphCases.Run);
    return;
}
if (args is ["--map"])
{
    Measure("Material texture graphs and cooked inputs", TextureGraphCases.Run);
    return;
}
if (args is [] or ["--rollback"]) Measure("Replacing a spawned prefab on world rollback", RollbackSpawnCases.Run);
if (args is ["--rollback"]) return;
if (args is [] or ["--replicas"]) Measure("Prefab failure during an authoritative update", NetworkCases.FailedUpdate);
if (args is ["--replicas"]) return;
if (args is ["--network"])
{
    Measure("Network prefab authority, late join, churn and revision checks", NetworkCases.Run);
    return;
}
if (args is ["--secure"])
{
    Measure("TLS prefab replication, late join, churn and revision checks", NetworkCases.Secure);
    return;
}
if (args is ["--timeline"])
{
    Measure("Timeline motion and sound", TimelineMediaCases.Run);
    return;
}
if (args is ["--retarget-project", var fixture])
{
    Console.WriteLine(RetargetCases.Create(fixture).Root);
    return;
}
if (args is ["--retarget"])
{
    Measure("FK transfer, joint mapping, motion and FBX export", RetargetCases.Run);
    return;
}
if (args is ["--prism"])
{
    Measure("Solid cutting, impacts, fragment hulls and saved geometry", SolidCases.Run);
    return;
}
if (args is ["--cloth"])
{
    Measure("Cooked mesh cloth, seams and tears", ClothMeshCases.Run);
    return;
}
if (args is ["--motion"])
{
    Measure("Motion search, trajectories, direction and leases", MotionCases.Run);
    return;
}
if (args is ["--blend"])
{
    Measure("2D blend space geometry", BlendCases.Geometry);
    Measure("Phase-synced blend trees", BlendCases.Run);
    return;
}
if (args is ["--mixer"])
{
    Measure("Resident and streamed voice mixing, loop boundaries and release", MixerCases.Run);
    return;
}
if (args is ["--realtime-audio"])
{
    Measure("Real-time audio pages", RealtimeAudioCases.Run);
    return;
}
if (args is ["--streaming"])
{
    Measure("Streaming cells", StreamingCases.Run);
    return;
}
if (args is ["--hrtf"] or ["--hrtf", _])
{
    Measure("Headphone response, rotation, streaming and timing", HeadphoneCases.Run);
    if (args.Length == 2) HeadphoneCases.Preview(args[1]);
    return;
}
if (args is ["--surround"])
{
    Measure("Surround panning, bass sends and format changes", SurroundCases.Run);
    Measure("Multichannel WAV, Opus, page boundaries and downmix", SurroundImportCases.Run);
    return;
}
if (args is ["--audio-output"])
{
    Measure("Windows 48 kHz output, selection and fallback", OpusCases.Output);
    return;
}
if (args is ["--opus"])
{
    Measure("Opus pages", OpusCases.Run);
    return;
}
if (args is ["--launch"])
{
    Measure("Packaged startup selection and profiles", SaveCases.Launch);
    Measure("Scene switching, scoped saves and rollback", Saves);
    Measure("Versioned saves, checksums, opt-in transfer and incompatible parents", SaveCases.Upgrade);
    Measure("Cooked game content", Cook);
    return;
}
if (args is ["--upgrade-from", var installed])
{
    Measure("Upgrade Signal Run from a previous release", () => SaveCases.Relay(installed));
    return;
}
if (args is ["--verify-imports", var root])
{
    Measure("Read all imported assets", () => ImportCases.Validate(new ProjectPaths(root)));
    return;
}
Measure("Nested animation player bindings and unrelated scene branches", ImportCases.ModelBindings);
if (args is ["--model-bindings"]) return;
Measure("FBX and source-independent imports", ImportCases.RoundTrip);
Measure("FBX skin and progressive morph import", Rig);
Measure("Skin weight expansion and normalized poses", SkinBindingCases.Run);
Measure("FK transfer, joint mapping, motion and FBX export", RetargetCases.Run);
if (args is ["--imports"]) return;
Measure("Tagged assets and legacy readers", ArchiveCases.Format);
Measure("Block compression and channel mapping", ArchiveCases.Textures);
Measure("VFS range reads and lease budget", ArchiveCases.Vfs);
Measure("cache", Cache);
CacheCases.Run();
Measure("Catalog depth, cycle detection and reverse references", CatalogCases.Run);
Measure("project", Project);
Measure("PNG, JPEG and mipmaps", GraphicsCases.Texture);
Measure("Material texture graphs and cooked inputs", TextureGraphCases.Run);
Measure("glTF and GLB", GraphicsCases.Models);
Measure("Starter project", Starter);
Measure("Cooked game content", Cook);
Measure("Timeline motion and sound", TimelineMediaCases.Run);
Measure("Async cells, physics, cancellation and save restore", StreamingCases.Run);
Measure("Network prefab authority, late join, churn and revision checks", NetworkCases.Run);
Measure("TLS prefab replication, late join, churn and revision checks", NetworkCases.Secure);
Measure("Windows release verification, ZIP and content patch", ReleaseCases.Run);
Measure("Scene switching, scoped saves and rollback", Saves);
Measure("Versioned saves, checksums, opt-in transfer and incompatible parents", SaveCases.Upgrade);
Measure("Concurrent live scene and prefab exchange", LiveCases.Run);
Measure("Shared scene and prefab revisions, conflicts and stale saves", MergeCases.Run);
Measure("Packaged startup selection and profiles", SaveCases.Launch);
Measure("Spatial audio, resampling, buses and release", Sound);
Measure("Resident and streamed voice mixing, loop boundaries and release", MixerCases.Run);
Measure("Headphone response, rotation, streaming and timing", HeadphoneCases.Run);
Measure("Surround panning, bass sends and format changes", SurroundCases.Run);
Measure("Multichannel WAV, Opus, page boundaries and downmix", SurroundImportCases.Run);
Measure("Streamed PCM, page boundaries, occlusion and reverb", StreamedSound);
Measure("Non-blocking PCM and Opus paging, pitch, loops, starvation and stop", RealtimeAudioCases.Run);
Measure("Paged Opus, rate conversion, seeking, quality and malformed packets", OpusCases.Run);
Measure("Clip events, blending, leases and skinning", Animation);
Measure("2D blend space geometry", BlendCases.Geometry);
Measure("Phase-synced blend trees and on-demand clip residency", BlendCases.Run);
Measure("Motion search, trajectories, direction and leases", MotionCases.Run);
Measure("Solid cutting, impacts, fragment hulls and saved geometry", SolidCases.Run);
Measure("Cooked mesh cloth, seams and tears", ClothMeshCases.Run);
Measure("shader imports", Shader);
Measure("live reload", () => Watch().GetAwaiter().GetResult());

static void AtomicWrites()
{
    using var temp = new TestDirectory();
    string path = Path.Combine(temp.Root, "调用栈 export.json");
    ProjectPaths.WriteAtomic(path, "initial"u8, overwrite: false);
    Reject<IOException>(() => ProjectPaths.WriteAtomic(path, stream => stream.Write("ignored"u8), overwrite: false));
    Check(File.ReadAllText(path) == "initial");
    Stream? incomplete = null;
    Reject<InvalidDataException>(() => ProjectPaths.WriteAtomic(path, stream =>
    {
        incomplete = stream;
        stream.Write("partial"u8);
        stream.Flush();
        Check(File.ReadAllText(path) == "initial");
        throw new InvalidDataException("Interrupted export.");
    }));
    Check(incomplete is { CanWrite: false } && File.ReadAllText(path) == "initial");
    Check(Directory.GetFiles(temp.Root).Length == 1);
    ProjectPaths.WriteAtomic(path, stream =>
    {
        for (int i = 0; i < 5000; i++) stream.Write("export"u8);
    });
    Check(File.ReadAllBytes(path).Length == 30000);
    Reject<IOException>(() => ProjectPaths.WriteAtomic(path, "old"u8, overwrite: false));
    ProjectPaths.WriteAtomic(path, "done"u8);
    Check(File.ReadAllText(path) == "done");
    File.Delete(path);
    Reject<OperationCanceledException>(() => ProjectPaths.WriteAtomic(path, _ => throw new OperationCanceledException()));
    Check(Directory.GetFiles(temp.Root).Length == 0);
}

static void Cache()
{
    using var cache = new ResourceCache(12);
    int loads = 0;
    (Item, long) Create()
    {
        Interlocked.Increment(ref loads);
        return (new(), 8);
    }
    var leases = Task.WhenAll(Enumerable.Range(0, 128).Select(_ => cache.AcquireAsync("a", Create))).GetAwaiter().GetResult();
    Check(loads == 1 && cache.ResidentBytes == 8 && leases.All(l => l.Value == leases[0].Value));
    var item = leases[0].Value;
    foreach (var lease in leases) lease.Dispose();
    Check(!item.Disposed);
    Reject<ObjectDisposedException>(() => _ = leases[0].Value);
    using var b = cache.Acquire("b", Create);
    Check(item.Disposed && cache.Count == 1);
    cache.Invalidate("b");
    Check(!b.Value.Disposed && cache.Count == 0);
    using var replacement = cache.Acquire("b", Create);
    Check(cache.ResidentBytes == 16 && b.Value != replacement.Value);
    b.Dispose();
    b.Dispose();
    Check(cache.ResidentBytes == 8);
    Reject<IOException>(() => cache.Acquire<Item>("error", () => throw new IOException()));
    using (var retry = cache.Acquire("error", Create)) Check(!retry.Value.Disposed);
    Reject<OperationCanceledException>(() => cache.AcquireAsync("stop", Create, new CancellationToken(true)).GetAwaiter().GetResult());
    var held = replacement.Value;
    cache.Dispose();
    Check(!held.Disposed);
    replacement.Dispose();
    Check(held.Disposed && cache.ResidentBytes == 0);
    Reject<ObjectDisposedException>(() => cache.Acquire("closed", Create));
    Reject<ArgumentOutOfRangeException>(() => new ResourceCache(-1));
}

static void Project()
{
    using var temp = new TestDirectory();
    var project = ProjectPaths.Create(temp.Root, "Demo");
    project.Configure(project.Settings with { CacheMB = 1 });
    Check(new ProjectPaths(temp.Root).Settings.CacheMB == 1);
    Reject<IOException>(() => ProjectPaths.Create(temp.Root, "Overwrite"));
    foreach (string bad in new[] { "", "../escape", "/home", "Z:/outside", "a\\..\\x", "asset:stream", "a//b", "a./b" })
        Reject<InvalidDataException>(() => ProjectPaths.Resolve(temp.Root, bad));
    Directory.CreateDirectory(Path.Combine(project.Sources, "sub"));
    File.WriteAllText(Path.Combine(project.Sources, "sub/a.bin"), "version 1");
    File.WriteAllText(Path.Combine(project.Sources, "b.bin"), "version 1");
    var builder = new ProjectBuilder(project);
    var first = builder.Build();
    Check(first.Built == 2 && builder.Build().Reused == 2);
    var id = first.Catalog["sub/a.bin"].Id;
    Check(first.Catalog[id].Blob == first.Catalog["b.bin"].Blob && first.Catalog["b.bin"].Id != id);
    Check(Directory.GetFiles(project.Library, "*.br").Length == 1);
    builder.Move("sub/a.bin", "sub/new.bin");
    Reject<IOException>(() => builder.Move("sub/new.bin", "b.bin"));
    Check(builder.Build().Catalog["sub/new.bin"].Id == id);
    using var assets = new AssetManager(project);
    using var lease = assets.Acquire(id);
    using var again = assets.AcquireAsync(id).GetAwaiter().GetResult();
    Check(lease.Value == again.Value && Encoding.UTF8.GetString(lease.Value) == "version 1");
    var source = Path.Combine(project.Sources, "sub/new.bin");
    File.WriteAllText(source, "version 2");
    Check(builder.Build().Built == 1);
    assets.Reload();
    using var changed = assets.Acquire(id);
    Check(Encoding.UTF8.GetString(changed.Value) == "version 2" && lease.Value != changed.Value);
    string artifact = Path.Combine(project.Library, assets.Catalog[id].Blob + ".br");
    File.WriteAllBytes(artifact, []);
    using var missing = new AssetManager(project);
    Reject<InvalidDataException>(() => missing.Acquire(id));
    File.Delete(artifact);
    Check(builder.Build().Built == 1);
    var entry = assets.Catalog[id];
    Reject<InvalidDataException>(() => new AssetCatalog(new(1, [entry with { Dependencies = [id] }])));
    Reject<InvalidDataException>(() => new AssetCatalog(new(1, [entry with { Blob = "../x" }])));
    Reject<InvalidDataException>(() => new AssetCatalog(new(1, [entry, entry])));
    Reject<InvalidDataException>(() => new AssetCatalog(new(1, [entry with { Dependencies = [Guid.NewGuid()] }])));
    File.WriteAllText(source + ".meta", JsonSerializer.Serialize(new ImportSettings(first.Catalog["b.bin"].Id)));
    Reject<InvalidDataException>(() => builder.Build());
    Check(AssetCatalog.Open(project)[id].Path == "sub/new.bin");
}

static void Sound()
{
    using var temp = new TestDirectory();
    var project = ProjectPaths.Create(temp.Root, "Audio");
    var file = Path.Combine(project.Sources, "ping.wav");
    using (var w = new BinaryWriter(File.Create(file)))
    {
        w.Write("RIFF"u8); w.Write(36 + 480); w.Write("WAVEfmt "u8); w.Write(16);
        w.Write((short)1); w.Write((short)1); w.Write(24000); w.Write(48000); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(480);
        for (int i = 0; i < 240; i++) w.Write((short)16384);
    }
    var bytes = File.ReadAllBytes(file);
    Check(AudioClip.Decode(bytes).Duration == 0.01);
    Reject<InvalidDataException>(() => AudioClip.Decode(bytes[..^1]));
    bytes[20] = 10;
    Reject<InvalidDataException>(() => AudioClip.Decode(bytes));
    var builder = new ProjectBuilder(project);
    var sound = builder.Build().Catalog["ping.wav"];
    using var world = new SceneWorld();
    world.Add<AudioListener>(world.Create("Listener"));
    var emitter = world.Add<AudioSource>(world.Create("Bell"));
    emitter.Sound = sound.Id;
    emitter.Node.Transform.Position = Vector3.UnitX;
    emitter.Loop = true;
    world.Save(Path.Combine(project.Sources, "Game.toy3d"));
    project.Configure(project.Settings with { StartupScene = "Game.toy3d" });
    var output = Path.Combine(temp.Root, "Cooked");
    builder.Cook(output);
    using var assets = new AssetManager(new ProjectPaths(output), 0);
    using var engine = new Toy3D.Core.EngineHost();
    engine.Add(new SceneSimulation(world, assets));
    engine.Start();
    Check(world.Audio.Voices == 1 && !world.Audio.DeviceOpen && assets.ResidentCount == 1);
    float[] samples = new float[960 * 2];
    world.Audio.Mix(samples);
    Check(samples[0] == 0 && samples[1] == 0.5f && samples[^1] == 0.5f);
    emitter.Node.Transform.Position *= -1;
    world.Audio.SetVolume(AudioBus.Effects, 0.5f);
    world.Audio.Mix(samples);
    Check(samples[0] == 0.25f && samples[1] == 0);
    emitter.Paused = true;
    world.Audio.Mix(samples);
    Check(samples.All(v => v == 0));
    emitter.Paused = false;
    emitter.Node.Transform.Position *= 100;
    world.Audio.Mix(samples);
    Check(samples.All(v => v == 0));
    emitter.Spatial = false;
    emitter.Loop = false;
    emitter.Pitch = 2;
    world.Audio.Mix(samples);
    Check(samples[479] == 0.25f && samples[480] == 0);
    Check(!emitter.Playing && world.Audio.Voices == 0 && assets.ResidentCount == 0);
    const int calls = 128;
    var actors = world.Create("Actors");
    var early = world.Create("Late listener", actors);
    for (int i = 0; i < 16384; ++i) world.Create("Decor", actors);
    var agents = new NavigationAgent[32];
    for (int i = 0; i < agents.Length; ++i)
        agents[i] = world.Add<NavigationAgent>(world.Create("Guard", actors));
    var self = world.Add<NavigationAgent>(emitter.Node);
    emitter.NoiseRadius = 5;
    emitter.Node.Transform.Position = Vector3.UnitX;
    agents[0].Node.Transform.Position = new(6, 0, 0);
    agents[1].HearingRange = 0.1f;
    agents[2].Enabled = false;
    agents[3].Node.Active = false;
    emitter.Play();
    Check(agents[0].LastStimulus == Vector3.UnitX && agents[1].LastStimulus == default &&
        agents[2].LastStimulus == default && agents[3].LastStimulus == default && self.LastStimulus == default);
    var late = world.Add<NavigationAgent>(early);
    world.Remove(agents[5]);
    emitter.Node.Transform.Position = Vector3.UnitY;
    emitter.Play();
    Check(agents[0].LastStimulus == Vector3.UnitX && agents[5].LastStimulus == Vector3.UnitX &&
        late.LastStimulus == Vector3.UnitY && agents[^1].LastStimulus == Vector3.UnitY);
    actors.Active = false;
    emitter.Node.Transform.Position = Vector3.UnitZ;
    emitter.Play();
    Check(agents[^1].LastStimulus == Vector3.UnitY);
    actors.Active = true;
    long before = GC.GetAllocatedBytesForCurrentThread(), start = System.Diagnostics.Stopwatch.GetTimestamp();
    for (int i = 0; i < calls; ++i) emitter.Play();
    double ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    long bytesAllocated = GC.GetAllocatedBytesForCurrentThread() - before;
    Console.WriteLine($"[Hearing] {calls} sounds, 16384 unrelated nodes, {ms:F3} ms, {bytesAllocated} B");
    Check(agents[^1].LastStimulus == Vector3.UnitZ && self.LastStimulus == default && world.Audio.Voices == 1);
    world.DeleteMany([actors, emitter.Node]);
    engine.Tick(0.01);
    Check(assets.ResidentCount == 0);
}

static void StreamedSound()
{
    using var temp = new TestDirectory();
    var project = ProjectPaths.Create(temp.Root, "Music");
    var builder = new ProjectBuilder(project);
    const int frames = 48000 * 20 + 7;
    static short Pcm(int frame) => (short)(10000 + frame % 4096);
    using (var w = new BinaryWriter(File.Create(Path.Combine(project.Sources, "Music.wav"))))
    {
        w.Write("RIFF"u8); w.Write(36 + 4 * frames); w.Write("WAVEfmt "u8); w.Write(16);
        w.Write((short)1); w.Write((short)2); w.Write(48000); w.Write(192000); w.Write((short)4); w.Write((short)16);
        w.Write("data"u8); w.Write(4 * frames);
        for (int i = 0; i < frames; i++) { w.Write(Pcm(i)); w.Write((short)(Pcm(i) / 2)); }
    }
    var id = builder.Build().Catalog["Music.wav"].Id;
    using var world = new SceneWorld();
    world.Add<AudioListener>(world.Create("Listener"));
    var pillar = world.Create("Pillar");
    pillar.Transform.Position = new(0, 0, 1);
    world.Add<Collider>(pillar).Layer = 4;
    var speaker = world.Create("Speaker");
    speaker.Transform.Position = new(0, 0, 2);
    var source = world.Add<AudioSource>(speaker);
    source.Spatial = false;
    source.Streaming = true;
    source.Sound = id;
    world.Save(Path.Combine(project.Sources, "Main.toy3d"));
    project.Configure(project.Settings with { StartupScene = "Main.toy3d" });
    string game = Path.Combine(temp.Root, "Cooked");
    builder.Cook(game);
    using var assets = new AssetManager(new ProjectPaths(game), 0);
    using (var stream = assets.StreamAudio(id))
    {
        Check(stream.Frames == frames && stream.BufferedBytes == 0 && stream.PageReads == 0);
        Check(stream.Sample(0) == Pcm(0) / 32768f && stream.PageReads == 1);
        Check(stream.Sample(2 * frames - 2) == Pcm(frames - 1) / 32768f && stream.PageReads == 2);
        Reject<ArgumentOutOfRangeException>(() => stream.Sample(2 * frames));
        for (int i = 0; i < frames; i += 12347)
            Check(stream.Sample(i * 2) == Pcm(i) / 32768f && stream.BufferedBytes <= 256 * 1024);
    }
    using var engine = new Toy3D.Core.EngineHost();
    engine.Add(new SceneSimulation(world, assets));
    engine.Start();
    Check(assets.ResidentBytes == 0 && source.Playing && source.BufferedBytes == 0);
    float[] samples = new float[2 * 48000];
    source.Seek(16383.5 / 48000);
    source.Pitch = 0.5f;
    world.Audio.Mix(samples.AsSpan(0, 4));
    Check(Math.Abs(samples[0] - (Pcm(16383) + Pcm(16384)) / 65536f) < 1e-6f);
    Check(Math.Abs(samples[2] - Pcm(16384) / 32768f) < 1e-6f);
    Check(source.BufferedBytes == 256 * 1024 && assets.ResidentBytes == 0);
    source.Pitch = 1;
    source.Loop = true;
    source.Seek((frames - 1.0) / 48000);
    world.Audio.Mix(samples.AsSpan(0, 4));
    Check(Math.Abs(samples[2] - Pcm(0) / 32768f) < 1e-6f);
    Reject<ArgumentOutOfRangeException>(() => source.Seek(-1));
    source.Spatial = true;
    source.OcclusionLayers = 1 << 4;
    world.Audio.Mix(samples.AsSpan(0, 96));
    Check(source.Occluded && samples[0] < 0.02f && samples[95] < 0.1f);
    pillar.Active = false;
    engine.Tick(0.02);
    world.Audio.Mix(samples.AsSpan(0, 96));
    Check(!source.Occluded && samples[0] > 0.15f);
    source.ReverbSend = 1;
    source.Loop = false;
    source.Seek((frames - 500.0) / 48000);
    world.Audio.Mix(samples);
    Check(!source.Playing && source.BufferedBytes == 0 && world.Audio.Voices == 0);
    Check(samples[2000] == 0 && samples[3000] > 0.01f && samples[3001] == 0 && world.Audio.ReverbActive);
    world.Audio.Master = 0;
    world.Audio.Mix(samples);
    Check(samples.All(v => v == 0));
    world.Audio.Mix(samples);
    Check(!world.Audio.ReverbActive);
    var guard = world.Add<NavigationAgent>(world.Create("Guard"));
    source.NoiseRadius = 5;
    source.Play();
    Check(guard.LastStimulus == speaker.World.Translation);
    world.Delete(speaker);
    engine.Tick(0);
    Check(!source.Playing && source.BufferedBytes == 0);
    Console.WriteLine("[Audio] 960007 stereo frames, 256 KB PCM window, page seams and loop verified");
}

static void Rig()
{
    using var temp = new TestDirectory();
    string source = Path.Combine(temp.Root, "source");
    ModelFixture.Create(source);
    var project = ProjectPaths.Create(Path.Combine(temp.Root, "rig"), "Rig");
    var id = new ProjectBuilder(project).Import(ModelFixture.Rig(source)).Id;
    using var assets = new AssetManager(project, 0);
    var data = assets.ReadFields(id, AssetKind.ModelScene, f => ModelSceneData.Load(f));
    var channel = data.Morphs.Single();
    Check(data.Elements[channel.Element].Name == "Raise");
    Check(channel.Keys.Length == 2 && channel.Keys[0].Weight == 0.5f && channel.Keys[1].Weight == 1);
    var shape = assets.ReadFields(data.Elements[channel.Keys[1].Shape].Asset, AssetKind.Morph, MorphTarget.Load);
    Check(shape.ControlPoints.SequenceEqual(new uint[] { 0, 1 }) && Math.Abs(shape.Positions[0].Y - 0.4f) < 1e-4);
    Guid Asset(ModelElementType type) => data.Elements.Single(e => e.Type == type).Asset;
    var skin = assets.ReadFields(Asset(ModelElementType.SkinCluster), AssetKind.Skin, SkinCluster.Load);
    Check(skin.ControlPoints.SequenceEqual(new uint[] { 2, 3 }) && data.Elements[skin.BoneElement].Name == "Upper");
    using var clip = assets.AcquireAnimation(Asset(ModelElementType.AnimationStack));
    foreach (var track in clip.Value.Tracks)
        Console.WriteLine($"[Import] {track.Element} {track.Type} {track.Property} {ModelAnimation.Sample(track, 0.5)}");
    var curve = clip.Value.Tracks.Single(t => t.Element == channel.Element && t.Property == "DeformPercent");
    Check(Math.Abs(ModelAnimation.Sample(curve, 0.5).X - 50) < 0.001);
}

static void Animation()
{
    using var temp = new TestDirectory();
    var project = ProjectPaths.Create(temp.Root, "Animation");
    var builder = new ProjectBuilder(project);
    var json = new JsonSerializerOptions(ProjectPaths.Json) { IncludeFields = true };
    ModelAnimation Clip(float x) => new(0, 1, [
        new(0, TrackType.Position, "", [new(0, default, 0), new(1, new(x, 0, 0, 0), 0)]),
        new(0, TrackType.Rotation, "", [new(0, Vector4.UnitW, 0), new(1, Vector4.UnitY, 0)])])
        { Events = [new(0.5, "hit")] };
    File.WriteAllBytes(Path.Combine(project.Sources, "A.anim"), JsonSerializer.SerializeToUtf8Bytes(Clip(4), json));
    File.WriteAllBytes(Path.Combine(project.Sources, "B.anim"), JsonSerializer.SerializeToUtf8Bytes(Clip(-4), json));
    var records = builder.Build().Catalog;
    using var assets = new AssetManager(project, 0);
    using var world = new SceneWorld();
    var item = world.Create("Animated");
    var animator = world.Add<AnimationPlayer>(item);
    animator.Clip = records["A.anim"].Id;
    animator.Loop = false;
    int events = 0, ended = 0;
    animator.Cue += name => { Check(name == "hit"); events++; };
    animator.Finished += () => ended++;
    using (var engine = new Toy3D.Core.EngineHost())
    {
        engine.Add(new SceneSimulation(world, assets));
        engine.Start();
        Check(assets.ResidentCount == 1);
        item.Transform.Scale = new(2, 3, 4);
        for (int i = 0; i < 2; i++) engine.Tick(0.25);
        Check(item.Transform.Scale == new Vector3(2, 3, 4));
        Check(events == 1 && ended == 0 && Math.Abs(item.Transform.Position.X - 2) < 0.001);
        Check(Math.Abs(Math.Abs(item.Transform.Rotation.Y) - 0.7071) < 0.001);
        animator.Play(records["B.anim"].Id, 0.5f);
        Check(assets.ResidentCount == 1);
        engine.Tick(0.25);
        Check(Math.Abs(item.Transform.Position.X - 0.5f) < 0.001);
        for (int i = 0; i < 4; i++) engine.Tick(0.25);
        Check(events == 2 && ended == 1 && !animator.Playing);
        Check(item.Transform.Position.X == -4);
    }
    Check(assets.ResidentCount == 0);
    SkinCluster Bone(int id, float weight) => new(id, Matrix4x4.Identity, Matrix4x4.Identity, [1], [weight]);
    var skin = new SkinDeformer([1, 1, 2], [Bone(1, 3), Bone(2, 1)]);
    Vertex[] input = [new(default, Vector3.UnitX, default), new(default, Vector3.UnitZ, Vector2.One),
        new(Vector3.UnitY, Vector3.UnitY, default)];
    var output = new Vertex[3];
    skin.Apply(input, [Matrix4x4.CreateTranslation(4, 0, 0), Matrix4x4.Identity], output);
    Check(output[0].Position.X == 3 && output[1].Position.X == 3 && output[1].UV == Vector2.One);
    Check(output[2] == input[2] && output[0].Normal == Vector3.UnitX);
    Reject<ArgumentException>(() => skin.Apply(input, [], output));
}

static void Saves()
{
    using var temp = new TestDirectory();
    var project = StarterProject.Create(Path.Combine(temp.Root, "Game"));
    using (var world = new SceneWorld())
    {
        world.Settings.Name = "Second";
        world.Create("Treasure");
        world.Save(Path.Combine(project.Sources, "Second.toy3d"));
        var nav = world.Add<NavigationGrid>(world.Create("Invalid navigation grid"));
        nav.Radius = 1;
        nav.Clearance = 1;
        world.Save(Path.Combine(project.Sources, "Invalid.toy3d"));
    }
    var builder = new ProjectBuilder(project);
    builder.Build();
    using var assets = new AssetManager(project, 0);
    using var initial = SceneWorld.Load(ProjectPaths.Resolve(project.Sources, project.Settings.StartupScene!));
    var game = new GameSession(initial, assets, project, temp.Root);
    using var engine = new Toy3D.Core.EngineHost();
    engine.Add(game);
    engine.Start();
    var entity = initial.Entities.Create();
    foreach (var duplicate in new Toy3D.Core.IEngineModule[]
        { game, new GameSession(initial, assets, project, temp.Root), new SceneSimulation(initial, assets) })
    {
        using var second = new Toy3D.Core.EngineHost();
        second.Add(duplicate);
        Reject<InvalidOperationException>(second.Start);
        Check(initial.Session == game && initial.Entities.Alive(entity));
    }
    initial.Entities.Destroy(entity);
    Check(game.Settings.Speakers == SpeakerLayout.Stereo);
    game.Configure(new(1920, 1080, 144, false, 0.4f, "zh", "Preferred endpoint", SpeakerLayout.Surround71));
    Reject<InvalidDataException>(() => game.Configure(new(Speakers: (SpeakerLayout)7)));
    Reject<InvalidDataException>(() => game.Configure(new(Speakers: SpeakerLayout.Surround71, Headphones: true)));
    Check(game.World.Audio.PreferredOutput == "Preferred endpoint" && game.World.Audio.PreferredLayout == SpeakerLayout.Surround71);
    Reject<InvalidDataException>(() => game.Configure(new(AudioOutput: "\t")));
    Reject<InvalidDataException>(() => game.Configure(new(1)));
    Reject<ArgumentOutOfRangeException>(() => game.Save(-1));
    Check(!game.HasSave(1) && game.World.Audio.Master == 0.4f);
    Reject<InvalidDataException>(() => game.OpenScene("Cube.prefab"));
    Reject<InvalidDataException>(() => game.OpenScene("../Second.toy3d"));
    game.OpenScene("Second.toy3d");
    Check(game.Switching && game.World == initial);
    Reject<InvalidOperationException>(() => game.Restart());
    engine.Tick(0);
    Check(game.World.Settings.Name == "Second" && game.World.Session == game && game.World.Input == initial.Input);
    Check(game.World.Audio.PreferredOutput == "Preferred endpoint" && game.World.Audio.PreferredLayout == SpeakerLayout.Surround71);
    game.World.Nodes[0].Active = false;
    SaveCases.Packet(game, engine, assets.Catalog[game.ScenePath], temp.Root);
    game.Save(1);
    game.Restart();
    engine.Tick(0);
    Check(game.ScenePath == project.Settings.StartupScene);
    game.Load(1);
    engine.Tick(0);
    Check(game.ScenePath == "Second.toy3d" && !game.World.Nodes[0].Active);
    var saved = Directory.EnumerateFiles(temp.Root, "Slot-1.save", SearchOption.AllDirectories).Single();
    var raw = File.ReadAllBytes(saved);
    raw[28] ^= 1;
    File.WriteAllBytes(saved, raw);
    Reject<InvalidDataException>(() => game.Load(1));
    File.WriteAllBytes(saved, raw[..7]);
    Reject<InvalidDataException>(() => game.Load(1));
    Check(!game.Switching && game.ScenePath == "Second.toy3d");
    Exception? loadError = null;
    game.LoadFailed += error => loadError = error;
    var live = game.World;
    live.Input.Set("Key.Space", 1);
    Check(live.Input.Held("Jump"));
    game.OpenScene("Invalid.toy3d");
    engine.Tick(0);
    Check(!game.Switching && loadError is InvalidDataException && game.ScenePath == "Second.toy3d");
    Check(game.World == live && live.Input.Held("Jump"));
    SaveCases.FailedSwitch(game, engine);
    var reopened = new GameSession(initial, assets, project, temp.Root);
    Check(reopened.Settings.Language == "zh" && reopened.Settings.Volume == 0.4f &&
        reopened.Settings.AudioOutput == "Preferred endpoint" && reopened.Settings.Speakers == SpeakerLayout.Surround71);
    game.Configure(game.Settings with { Speakers = SpeakerLayout.Stereo, Headphones = true });
    game.Restart();
    engine.Tick(0);
    Check(game.World.Audio.Headphones && new GameSession(initial, assets, project, temp.Root).Settings.Headphones);
    SaveCases.StopDuringLoad(game, engine);
}

static void Cook()
{
    using var temp = new TestDirectory();
    var project = StarterProject.Create(temp.Root);
    var builder = new ProjectBuilder(project);
    File.WriteAllText(Path.Combine(project.Sources, "private.txt"), "unused");
    string game = Path.Combine(temp.Root, "Game");
    builder.Cook(game);
    Reject<IOException>(() => builder.Cook(game));
    var paths = new ProjectPaths(game);
    Check(!Directory.Exists(paths.Sources) && !Directory.EnumerateFiles(game, "*.meta", SearchOption.AllDirectories).Any());
    using var assets = new AssetManager(paths);
    Check(assets.Catalog.Entries.Count() == 5 && !assets.Catalog.TryGet("private.txt", out _));
    using var start = assets.Acquire(assets.Catalog[paths.Settings.StartupScene!].Id);
    using var scene = SceneWorld.Deserialize(start.Value);
    var material = scene.Materials.First(m => m.Texture != Guid.Empty);
    using var map = assets.AcquireTexture(material.Texture);
    Check(map.Value != null && scene.Settings.MainCamera != null);
    using (var gameAssets = new AssetManager(paths, 0))
    using (var engine = new Toy3D.Core.EngineHost())
    {
        var parent = scene.Create("Parent");
        var cube = gameAssets.Catalog["Cube.prefab"].Id;
        var coral = gameAssets.Catalog["Coral.material"].Id;
        Reject<InvalidOperationException>(() => scene.Instantiate(cube));
        engine.Add(new SceneSimulation(scene, gameAssets));
        engine.Start();
        Reject<InvalidDataException>(() => scene.Instantiate(coral));
        Reject<InvalidDataException>(() => scene.LoadMaterial(cube));
        Reject<InvalidDataException>(() => scene.Instantiate(Guid.Empty));
        int before = scene.Materials.Count();
        var tint = scene.LoadMaterial(coral);
        Check(tint.Texture == material.Texture);
        for (int i = 0; i < 40; i++)
        {
            var first = scene.Instantiate(cube, parent);
            var second = scene.Instantiate(cube);
            var firstMaterial = first.Get<MeshRenderer>()!.Material!;
            Check(first.Parent == parent && second.Parent == null && first.Id != second.Id);
            Check(firstMaterial.Texture == tint.Texture && firstMaterial != second.Get<MeshRenderer>()!.Material);
            var shared = scene.Duplicate(first);
            scene.Delete(first);
            Check(firstMaterial.IsAlive && shared.Get<MeshRenderer>()!.Material == firstMaterial);
            scene.Delete(shared);
            scene.Delete(second);
            Check(!firstMaterial.IsAlive && scene.Materials.Count() == before + 1);
            Check(gameAssets.ResidentCount == 0 && gameAssets.ResidentBytes == 0);
        }
        MaterialReferenceCases.Run(scene, cube, temp.Root);
        scene.DeleteMaterial(tint);
        Check(scene.Materials.Count() == before);
    }
    project.Configure(project.Settings with { StartupScene = null });
    Reject<InvalidDataException>(() => builder.Cook(Path.Combine(temp.Root, "NoScene")));
    if (OperatingSystem.IsWindows()) Reject<IOException>(() => builder.PublishWindowsAsync(Path.Combine(project.Sources, "Game")).GetAwaiter().GetResult());
}

static void Starter()
{
    using var temp = new TestDirectory();
    var project = StarterProject.Create(temp.Root);
    Reject<IOException>(() => StarterProject.Create(temp.Root));
    var builder = new ProjectBuilder(project);
    var build = builder.Build();
    Check(build.Reused == 5 && build.Built == 0);
    var catalog = build.Catalog;
    var map = catalog["Textures/Weave.png"];
    Check(catalog.Dependents(map.Id).Count() == 3);
    Check(catalog[project.Settings.StartupScene!].Dependencies.Length == 2);
    using var world = SceneWorld.Load(ProjectPaths.Resolve(project.Sources, project.Settings.StartupScene!));
    var instance = world.Instantiate(ProjectPaths.Resolve(project.Sources, "Cube.prefab"));
    var material = world.LoadMaterial(ProjectPaths.Resolve(project.Sources, "Coral.material"));
    Check(instance.Get<MeshRenderer>()!.Material!.Texture == map.Id && material.Texture == map.Id);
    Check(instance.Get<MeshRenderer>()!.Material != material);
    builder.Move(map.Path, "Textures/Pattern.png");
    Check(builder.Build().Catalog["Textures/Pattern.png"].Id == map.Id);
    var path = ProjectPaths.Resolve(project.Sources, "Textures/Pattern.png.meta");
    ProjectPaths.WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(new ImportSettings(map.Id, true, false), ProjectPaths.Json));
    Check(builder.Build().Built == 4);
    File.Delete(ProjectPaths.Resolve(project.Sources, "Textures/Pattern.png"));
    Check(builder.Build().Catalog[map.Id].Storage == AssetStorage.Imported);
    File.Delete(ProjectPaths.Resolve(project.Sources, "Textures/Pattern.png.toyimport"));
    Reject<InvalidDataException>(() => builder.Build());
}

static void Shader()
{
    using var temp = new TestDirectory();
    var project = ProjectPaths.Create(temp.Root, "Shader");
    var original = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "triangle.shader"));
    var source = Path.Combine(project.Sources, "sample.shader");
    File.WriteAllText(source, original.Replace("vec3(0.2126, 0.7152, 0.0722)", "WEIGHTS")
        .Replace("float luminance =", "\n#include \"color.inc\"\nfloat luminance ="));
    var include = Path.Combine(project.Sources, "color.inc");
    File.WriteAllText(include, "#define WEIGHTS vec3(0.2126, 0.7152, 0.0722)");
    var builder = new ProjectBuilder(project);
    var catalog = builder.Build().Catalog;
    var id = catalog["sample.shader"].Id;
    Check(catalog.Dependents(catalog["color.inc"].Id).Single().Id == id);
    Check(builder.Build().Reused == 2);
    string folder = ProjectPaths.Resolve(project.Library, catalog[id].Blob);
    string stem = Path.Combine(folder, "program");
    var originalVertex = File.ReadAllBytes(stem + ".vert.spv");
    var originalArchive = File.ReadAllBytes(stem + ".variants");
    var previousManifest = File.ReadAllBytes(project.Manifest);
    byte[] marker = [7, 8, 9];
    File.WriteAllBytes(stem + ".vert.spv", marker);
    File.Delete(stem + ".frag.spv");
    if (OperatingSystem.IsWindows())
    {
        using var held = File.OpenRead(stem + ".variants");
        Blocked();
    }
    using (var guard = new FileStream(stem + ".variants.publish.tmp", FileMode.CreateNew, FileAccess.Write,
        FileShare.None, 1, FileOptions.DeleteOnClose))
    {
        Blocked();
    }
    Check(builder.Build().Built == 1 && File.ReadAllBytes(stem + ".vert.spv").SequenceEqual(originalVertex) &&
        File.Exists(stem + ".frag.spv") && Directory.EnumerateFiles(folder).Count() == 3);

    var corruptArchive = originalArchive.ToArray();
    corruptArchive[^1] ^= 1;
    File.WriteAllBytes(stem + ".variants", corruptArchive);
    Check(builder.CheckLibrary().Single().Id == id);
    File.WriteAllBytes(stem + ".variants", originalArchive);
    var corruptVertex = originalVertex.ToArray();
    corruptVertex[0] ^= 1;
    File.WriteAllBytes(stem + ".vert.spv", corruptVertex);
    Check(builder.CheckLibrary().Single().Id == id);
    Check(builder.RepairLibrary().Built == 1 && builder.CheckLibrary().Length == 0);
    Check(File.ReadAllBytes(stem + ".vert.spv").SequenceEqual(originalVertex) &&
        File.ReadAllBytes(stem + ".variants").SequenceEqual(originalArchive));

    void Blocked()
    {
        try
        {
            builder.Build();
            throw new InvalidOperationException("A competing shader publication should fail.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        Check(File.ReadAllBytes(stem + ".vert.spv").SequenceEqual(marker));
        Check(!File.Exists(stem + ".frag.spv"));
        Check(File.ReadAllBytes(stem + ".variants").SequenceEqual(originalArchive));
        Check(File.ReadAllBytes(project.Manifest).SequenceEqual(previousManifest));
    }

    using var assets = new AssetManager(project);
    using var first = assets.Shader(id, ["GRAYSCALE", "UNCLAMPED"]);
    using var same = assets.Shader(id, ["UNCLAMPED", "GRAYSCALE"]);
    Check(first.Value == same.Value && first.Value.Interface.Material!.Binding == 1);
    Reject<InvalidDataException>(() => assets.Shader(id, ["UNDECLARED"]));
    Reject<InvalidDataException>(() => assets.Shader(id, ["GRAYSCALE UNCLAMPED"]));
    using (var preset = assets.Shader(id))
    using (var empty = assets.Shader(id, []))
    {
        Check(preset.Value.IsDefault && empty.Value != preset.Value);
        Reject<InvalidDataException>(() => assets.Shader(id, [":"]));
        Reject<InvalidDataException>(() => assets.Shader(id, [""]));
        Reject<InvalidOperationException>(() => assets.Acquire(id, _ => (preset.Value, 0L)));
    }
    File.WriteAllText(include, "#define WEIGHTS vec3(1.0, 0.0, 0.0)");
    Check(builder.Build().Built == 2);
    assets.Reload();
    using var current = assets.Shader(id, ["GRAYSCALE", "UNCLAMPED"]);
    Check(first.Value.Interface.Fragment.CodeHash != current.Value.Interface.Fragment.CodeHash);
    first.Value.ReadFragment(new uint[first.Value.FragmentBytes / 4]);
    var old = File.ReadAllBytes(project.Manifest);
    File.WriteAllText(include, "#error broken include");
    Reject<InvalidDataException>(() => builder.Build());
    Check(File.ReadAllBytes(project.Manifest).SequenceEqual(old));
    current.Value.ReadFragment(new uint[current.Value.FragmentBytes / 4]);
}

static async Task Watch()
{
    using var temp = new TestDirectory();
    var project = ProjectPaths.Create(temp.Root, "Watch");
    var source = Path.Combine(project.Sources, "change.inc");
    File.WriteAllText(source, "before");
    var importer = new WatchImporter();
    var builder = new ProjectBuilder(project, importer);
    var first = builder.Build().Catalog["change.inc"];
    var changes = Channel.CreateUnbounded<object>();
    await using var watcher = new ProjectWatcher(builder, value => changes.Writer.TryWrite(value),
        error => changes.Writer.TryWrite(error));
    File.WriteAllText(source, "after");
    var result = (BuildResult)await Next();
    Check(result.Catalog[first.Id].Revision != first.Revision);
    File.Move(source, source + ".tmp");
    var removed = (BuildResult)await Next();
    Check(!removed.Catalog.TryGet(first.Id, out _));
    File.Move(source + ".tmp", source);
    var restored = (BuildResult)await Next();
    Check(restored.Catalog[first.Id].Revision == result.Catalog[first.Id].Revision);

    // No further file notifications after the failed import.
    importer.Failures = 2;
    ProjectPaths.WriteAtomic(source, "retry"u8);
    var retried = (BuildResult)await Next();
    Check(retried.Built == 1 && importer.Failures == 0);
    importer.Failures = 20;
    ProjectPaths.WriteAtomic(source, "busy"u8);
    Check(await Next() is IOException && importer.Failures == 16);
    Check(AssetCatalog.Open(project)[first.Id].Revision == retried.Catalog[first.Id].Revision);
    importer.Failures = 0;
    for (int i = 0; i < 32; i++) ProjectPaths.WriteAtomic(source, new byte[i + 1]);
    var latest = (BuildResult)await Next();
    Check(latest.Catalog[first.Id].Length == 32);
    // Edits during the import must survive the current batch.
    importer.DuringImport = () => ProjectPaths.WriteAtomic(source, "next"u8);
    ProjectPaths.WriteAtomic(source, "current"u8);
    Check(((BuildResult)await Next()).Catalog[first.Id].Length == 7);
    Check(((BuildResult)await Next()).Catalog[first.Id].Length == 4);

    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    importer.Failures = 20;
    importer.DuringImport = started.SetResult;
    ProjectPaths.WriteAtomic(source, "shutdown"u8);
    await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    await watcher.DisposeAsync();
    Check(!changes.Reader.TryRead(out _));

    Task<object> Next() => changes.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
}

internal sealed class WatchImporter : IAssetImporter
{
    public AssetKind Kind => AssetKind.Include;
    public string Version => "watch";
    public volatile int Failures;
    public Action? DuringImport;
    public IEnumerable<string> Dependencies(string file) => [];
    public byte[] Import(string file, ImportSettings settings, Func<string, Guid> resolve)
    {
        var data = File.ReadAllBytes(file);
        Interlocked.Exchange(ref DuringImport, null)?.Invoke();
        if (Failures <= 0) return data;
        Failures--;
        throw new IOException("File is still open.");
    }
}

internal sealed class Item : IDisposable
{
    public bool Disposed { get; private set; }
    public void Dispose()
    {
        if (Disposed) throw new Exception("Double dispose.");
        Disposed = true;
    }
}
