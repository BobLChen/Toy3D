using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Toy3D.Shaders;

namespace Toy3D.Assets;

// Persisted numeric tags. Append new kinds without reusing IDs.
public enum AssetKind : ushort
{
    Binary = 0, Shader = 1, Texture = 2, Model = 3, Material = 4, Scene = 5, Prefab = 6, Include = 7,
    ModelScene = 8, Animation = 9, ModelMaterial = 10, Skeleton = 11, Skin = 12, Morph = 13,
    Camera = 14, Light = 15, Pose = 16, Constraint = 17, Geometry = 18, Metadata = 19, Media = 20,
    ImportIndex = 21, Audio = 22,
}

public enum AssetStorage { Legacy, Library, Imported }
public sealed record ImportSettings(Guid Id, bool Srgb = true, bool GenerateMips = true,
    TextureUsage Usage = TextureUsage.Auto, TextureFormat Format = TextureFormat.Auto,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] AudioCodec Codec = AudioCodec.Pcm);
public sealed record AssetRecord(Guid Id, string Path, AssetKind Kind, string Revision, string Blob, int Length, Guid[] Dependencies,
    AssetStorage Storage = AssetStorage.Legacy);
public sealed record AssetManifest(int Version, AssetRecord[] Entries);

public sealed class AssetCatalog
{
    private readonly Dictionary<Guid, AssetRecord> _byId = [];
    private readonly Dictionary<string, AssetRecord> _byPath = new(StringComparer.OrdinalIgnoreCase);
    public IEnumerable<AssetRecord> Entries => _byId.Values;
    public AssetRecord this[Guid id] => _byId.TryGetValue(id, out var record) ? record :
        throw new InvalidDataException($"Unknown asset {id}.");
    public AssetRecord this[string path] => _byPath.TryGetValue(ProjectPaths.Normalize(path), out var record) ? record :
        throw new InvalidDataException($"Unknown asset '{path}'.");

    public bool TryGet(Guid id, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out AssetRecord? asset) =>
        _byId.TryGetValue(id, out asset);

    public bool TryGet(string path, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out AssetRecord? asset) =>
        _byPath.TryGetValue(ProjectPaths.Normalize(path), out asset);

    public AssetCatalog(AssetManifest manifest)
    {
        if (manifest.Version != 1 || manifest.Entries == null) throw new InvalidDataException("Unsupported asset catalog.");
        foreach (var item in manifest.Entries)
        {
            if (item == null || item.Id == Guid.Empty || item.Dependencies == null || !Enum.IsDefined(item.Kind) || !Enum.IsDefined(item.Storage) ||
                item.Length is < 0 or > ProjectPaths.MaxFile || !ValidDigest(item.Revision) || !ValidDigest(item.Blob) ||
                !_byId.TryAdd(item.Id, item) || !_byPath.TryAdd(ProjectPaths.Normalize(item.Path), item))
                throw new InvalidDataException("Invalid or duplicate asset.");
        }
        var visited = new HashSet<Guid>();
        var stack = new HashSet<Guid>();
        foreach (var id in _byId.Keys) Visit(id);

        void Visit(Guid id)
        {
            if (visited.Contains(id)) return;
            if (stack.Count >= 128 || !stack.Add(id)) throw new InvalidDataException("Invalid asset dependency graph.");
            foreach (var other in this[id].Dependencies) Visit(other);
            stack.Remove(id);
            visited.Add(id);
        }
    }

    public static AssetCatalog Open(ProjectPaths paths) => new(ProjectPaths.ReadJson<AssetManifest>(paths.Manifest));
    public IEnumerable<AssetRecord> Dependents(Guid id) => Entries.Where(r => r.Dependencies.Contains(id));
    private static bool ValidDigest(string text) => text is { Length: 64 } && text.All(char.IsAsciiHexDigit);
}

/// <summary>Readers hold a lease for as long as they need a particular revision. Old revisions survive a reload.</summary>
public sealed partial class AssetManager : IDisposable
{
    private readonly ProjectPaths? _paths;
    private readonly ResourceCache _cache;
    private volatile AssetCatalog _catalog;
    public AssetCatalog Catalog => _catalog;
    public long ResidentBytes => _cache.ResidentBytes;
    public int ResidentCount => _cache.Count;

    public AssetManager(ProjectPaths? paths = null, long? budgetBytes = null)
    {
        _paths = paths;
        _store = paths == null ? null : new ProjectAssetStore(paths);
        _catalog = paths == null ? new(new(1, [])) : AssetCatalog.Open(paths);
        _cache = new(budgetBytes ?? (long)(paths?.Settings.CacheMB ?? 0) * 1024 * 1024);
    }

    public void Reload()
    {
        if (_paths == null) throw new InvalidOperationException("No project loaded.");
        var next = AssetCatalog.Open(_paths);
        var old = Interlocked.Exchange(ref _catalog, next);
        HashSet<string>? changed = null;
        int length = 0;
        foreach (var record in old.Entries)
        {
            if (next.TryGet(record.Id, out var current) && current.Revision == record.Revision) continue;
            // The GUID and revision digest have fixed lengths. Invalidate
            // all decoded types, mip ranges and shader variants in one pass.
            string prefix = Prefix(record);
            length = prefix.Length;
            (changed ??= new(StringComparer.Ordinal)).Add(prefix);
        }
        if (changed == null) return;
        var prefixes = changed.GetAlternateLookup<ReadOnlySpan<char>>();
        _cache.InvalidateWhere(key => key.Length >= length && prefixes.Contains(key.AsSpan(0, length)));
    }

    public AssetLease<byte[]> Acquire(Guid id) => Acquire(id, static bytes => (bytes, bytes.Length));
    public Task<AssetLease<byte[]>> AcquireAsync(Guid id, CancellationToken token = default) =>
        AcquireAsync(id, static bytes => (bytes, bytes.Length), token);

    public AssetLease<T> Acquire<T>(Guid id, Func<byte[], (T Resource, long Bytes)> decode) where T : class
    {
        var record = Catalog[id];
        return _cache.Acquire(Prefix(record), () => decode(Read(record)));
    }

    public Task<AssetLease<T>> AcquireAsync<T>(Guid id, Func<byte[], (T Resource, long Bytes)> decode,
        CancellationToken token = default) where T : class
    {
        var record = Catalog[id];
        return _cache.AcquireAsync(Prefix(record), () => decode(Read(record)), token);
    }

    public AssetLease<ShaderVariant> Shader(Guid id, IReadOnlyCollection<string>? keywords = null)
    {
        var record = Catalog[id];
        if (record.Kind != AssetKind.Shader) throw new InvalidDataException("Expected a shader.");
        if (_paths == null) throw new NotSupportedException("Shader variants require a project shader location.");
        string stem = ProjectPaths.Resolve(_paths.Library, record.Blob + "/program");
        return LoadShader(Prefix(record), stem, keywords);
    }

    public AssetLease<ShaderVariant> BuiltInShader(string name, IReadOnlyCollection<string>? keywords = null)
    {
        string stem = ProjectPaths.Resolve(Path.Combine(AppContext.BaseDirectory, "resources"), name);
        return LoadShader("builtin:" + name, stem, keywords);
    }

    private AssetLease<ShaderVariant> LoadShader(string key, string stem, IReadOnlyCollection<string>? keywords)
    {
        var names = keywords?.Order(StringComparer.Ordinal).ToArray();
        return _cache.Acquire(key + ":" + JsonSerializer.Serialize(names), () =>
        {
            var variant = ShaderVariant.Load(stem, names);
            // Conservative cache weight. No SPIR-V is read until the caller creates the pipeline.
            return (variant, (long)variant.VertexBytes + variant.FragmentBytes);
        });
    }

    private static string Prefix(AssetRecord record) => $"{record.Id:N}:{record.Revision}:";

    private byte[] Read(AssetRecord record)
    {
        if (record.Kind == AssetKind.Shader) throw new InvalidOperationException("Use Shader to select a variant.");
        using var file = _store!.OpenRead(record);
        using var source = record.Storage == AssetStorage.Legacy ? new BrotliStream(file, CompressionMode.Decompress, true) : null;
        Stream input = source ?? file;
        var result = new byte[record.Length];
        try { input.ReadExactly(result); }
        catch (EndOfStreamException error) { throw new InvalidDataException("Truncated asset.", error); }
        if (input.ReadByte() != -1 || Convert.ToHexString(SHA256.HashData(result)) != record.Blob)
            throw new InvalidDataException("Damaged asset.");
        return result;
    }

    public void Dispose() => _cache.Dispose();
}
