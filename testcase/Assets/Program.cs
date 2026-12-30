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
