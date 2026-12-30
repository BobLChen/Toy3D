using System.Numerics;
using System.Text;
using System.Text.Json;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using Toy3D.Scenes;
using static Tests;

if (args is ["--verify-imports", var root])
{
    Measure("Read all imported assets", () => ImportCases.Validate(new ProjectPaths(root)));
    return;
}
Measure("FBX and source-independent imports", ImportCases.RoundTrip);
Measure("FBX skin and progressive morph import", Rig);
if (args is ["--imports"]) return;
Measure("Tagged assets and legacy readers", ArchiveCases.Format);
Measure("Block compression and channel mapping", ArchiveCases.Textures);
Measure("VFS range reads and lease budget", ArchiveCases.Vfs);
Measure("cache", Cache);
Measure("project", Project);
Measure("PNG, JPEG and mipmaps", GraphicsCases.Texture);
Measure("glTF and GLB", GraphicsCases.Models);
Measure("Starter project", Starter);
Measure("Cooked game content", Cook);
Measure("Scene switching, scoped saves and rollback", Saves);
Measure("Spatial audio, resampling, buses and release", Sound);
Measure("Clip events, blending, leases and skinning", Animation);
Measure("shader imports", Shader);
Measure("live reload", () => Watch().GetAwaiter().GetResult());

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
    emitter.Play();
    world.Delete(emitter.Node);
    engine.Tick(0.01);
    Check(assets.ResidentCount == 0);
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
    game.Configure(new(1920, 1080, 144, false, 0.4f, "zh"));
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
    game.World.Nodes[0].Active = false;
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
    game.OpenScene("Invalid.toy3d");
    engine.Tick(0);
    Check(!game.Switching && loadError is InvalidDataException && game.ScenePath == "Second.toy3d");
    var reopened = new GameSession(initial, assets, project, temp.Root);
    Check(reopened.Settings.Language == "zh" && reopened.Settings.Volume == 0.4f);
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
    using var assets = new AssetManager(project);
    using var first = assets.Shader(id, ["GRAYSCALE", "UNCLAMPED"]);
    using var same = assets.Shader(id, ["UNCLAMPED", "GRAYSCALE"]);
    Check(first.Value == same.Value && first.Value.Interface.Material!.Binding == 1);
    Reject<InvalidDataException>(() => assets.Shader(id, ["UNDECLARED"]));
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
    var source = Path.Combine(project.Sources, "change.bin");
    File.WriteAllText(source, "before");
    var builder = new ProjectBuilder(project);
    var first = builder.Build().Catalog["change.bin"];
    var changed = new TaskCompletionSource<BuildResult>(TaskCreationOptions.RunContinuationsAsynchronously);
    await using var watcher = new ProjectWatcher(builder, value => changed.TrySetResult(value), e => changed.TrySetException(e));
    File.WriteAllText(source, "after");
    var result = await changed.Task.WaitAsync(TimeSpan.FromSeconds(8));
    Check(result.Catalog[first.Id].Revision != first.Revision);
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
