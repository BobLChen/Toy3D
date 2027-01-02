using System.IO.Compression;
using System.Security.Cryptography;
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
    AssetStorage Storage = AssetStorage.Legacy)
{
    // Keep the serialized array contract without allowing a caller to change
    // a validated graph (and its reverse index) through an array alias.
    private Guid[] _dependencies = Copy(Dependencies);
    public Guid[] Dependencies
    {
        get => _dependencies.AsSpan().ToArray();
        init => _dependencies = Copy(value);
    }
    internal ReadOnlySpan<Guid> References => _dependencies;
    private static Guid[] Copy(Guid[] ids) => ids == null
        ? throw new InvalidDataException("Missing asset dependency list.") : ids.AsSpan().ToArray();
}

public sealed record AssetManifest(int Version, AssetRecord[] Entries);

public sealed class AssetCatalog
{
    private const int MaxDepth = 128;
    private readonly Lazy<Dictionary<Guid, IReadOnlyList<AssetRecord>>> _dependents;
    private readonly Dictionary<Guid, AssetRecord> _byId;
    private readonly Dictionary<string, AssetRecord> _byPath;
    public IEnumerable<AssetRecord> Entries => _byId.Values;
    public AssetRecord this[Guid id] => _byId.TryGetValue(id, out var record) ? record :
        throw new InvalidDataException($"Unknown asset {id}.");
    public AssetRecord this[string path] => _byPath.TryGetValue(ProjectPaths.Normalize(path), out var record) ? record :
        throw new InvalidDataException($"Unknown asset '{path}'.");

    public bool TryGet(Guid id, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out AssetRecord? asset) =>
        _byId.TryGetValue(id, out asset);

    public bool TryGet(string path, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out AssetRecord? asset) =>
        _byPath.TryGetValue(ProjectPaths.Normalize(path), out asset);

    /// <summary>Look up a formatted path without materializing a string for forward-slash paths.</summary>
    public bool TryGet(ReadOnlySpan<char> path, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out AssetRecord? asset)
    {
        if (path.Contains('\\')) return TryGet(path.ToString(), out asset);
        ProjectPaths.ValidateNormalized(path);
        return _byPath.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(path, out asset);
    }

    public AssetCatalog(AssetManifest manifest)
    {
        if (manifest is not { Version: 1, Entries: not null }) throw new InvalidDataException("Unsupported asset catalog.");
        _byId = new(manifest.Entries.Length);
        _byPath = new(manifest.Entries.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var item in manifest.Entries)
        {
            if (item == null || item.Id == Guid.Empty || !Enum.IsDefined(item.Kind) || !Enum.IsDefined(item.Storage) ||
                item.Length is < 0 or > ProjectPaths.MaxFile || !ValidDigest(item.Revision) || !ValidDigest(item.Blob) ||
                !_byId.TryAdd(item.Id, item) || !_byPath.TryAdd(ProjectPaths.Normalize(item.Path), item))
                throw new InvalidDataException("Invalid or duplicate asset.");
        }
        // A visited bit loses the depth of shared suffixes. Record the longest
        // path starting at each asset, with zero denoting the active DFS stack.
        var heights = new Dictionary<Guid, int>(_byId.Count);
        foreach (var id in _byId.Keys) Visit(id, 0);
        _dependents = new(BuildDependents);

        int Visit(Guid id, int depth)
        {
            if (depth >= MaxDepth) throw new InvalidDataException("Asset dependency graph too deep.");
            if (heights.TryGetValue(id, out int height))
            {
                if (height == 0) throw new InvalidDataException("Cyclic asset dependency.");
                if (height > MaxDepth - depth) throw new InvalidDataException("Asset dependency graph too deep.");
                return height;
            }
            heights.Add(id, 0);
            height = 1;
            foreach (var other in this[id].References) height = Math.Max(height, 1 + Visit(other, depth + 1));
            return heights[id] = height;
        }
    }

    public static AssetCatalog Open(ProjectPaths paths) => new(ProjectPaths.ReadJson<AssetManifest>(paths.Manifest));
    /// <summary>Compare the full ordered manifest, including dependency order, without copying any arrays.</summary>
    public bool Matches(AssetManifest manifest)
    {
        if (manifest is not { Version: 1, Entries: not null } || manifest.Entries.Length != _byId.Count) return false;
        int index = 0;
        foreach (var current in _byId.Values)
        {
            var next = manifest.Entries[index++];
            if (ReferenceEquals(current, next)) continue;
            if (next == null || current.Id != next.Id || current.Path != next.Path || current.Kind != next.Kind ||
                current.Revision != next.Revision || current.Blob != next.Blob || current.Length != next.Length ||
                current.Storage != next.Storage || !current.References.SequenceEqual(next.References)) return false;
        }
        return true;
    }

    public IEnumerable<AssetRecord> Dependents(Guid id) => _dependents.Value.GetValueOrDefault(id) ?? [];

    private Dictionary<Guid, IReadOnlyList<AssetRecord>> BuildDependents()
    {
        var reverse = new Dictionary<Guid, List<AssetRecord>>();
        foreach (var record in _byId.Values)
        foreach (var id in record.References)
        {
            if (!reverse.TryGetValue(id, out var list)) reverse.Add(id, list = []);
            // Multiple references from the same asset count only once.
            if (list.Count == 0 || !ReferenceEquals(list[^1], record)) list.Add(record);
        }
        return reverse.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<AssetRecord>)pair.Value.AsReadOnly());
    }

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
        Interlocked.Exchange(ref _catalog, next);
        // Inspect only resident revisions, including every decoded type and mip range.
        // If another reload wins, leave its entries to the newer pass.
        _cache.InvalidateWhere(key => key.Asset is { } previous && ReferenceEquals(_catalog, next) &&
            (!next.TryGet(previous.Id, out var current) || !ResourceKey.SameContent(previous, current)));
    }

    public AssetLease<byte[]> Acquire(Guid id) => Acquire(id, static bytes => (bytes, bytes.Length));
    public Task<AssetLease<byte[]>> AcquireAsync(Guid id, CancellationToken token = default) =>
        AcquireAsync(id, static bytes => (bytes, bytes.Length), token);

    public AssetLease<T> Acquire<T>(Guid id, Func<byte[], (T Resource, long Bytes)> decode) where T : class
    {
        var record = Catalog[id];
        ArgumentNullException.ThrowIfNull(decode);
        return _cache.Acquire(new(record), (manager: this, record, decode), static s => s.decode(s.manager.Read(s.record)));
    }

    public Task<AssetLease<T>> AcquireAsync<T>(Guid id, Func<byte[], (T Resource, long Bytes)> decode,
        CancellationToken token = default) where T : class
    {
        var record = Catalog[id];
        ArgumentNullException.ThrowIfNull(decode);
        return _cache.AcquireAsync(new ResourceKey(record), () => decode(Read(record)), token);
    }

    public AssetLease<ShaderVariant> Shader(Guid id, IReadOnlyCollection<string>? keywords = null)
    {
        var record = Catalog[id];
        if (record.Kind != AssetKind.Shader) throw new InvalidDataException("Expected a shader.");
        if (_paths == null) throw new NotSupportedException("Shader variants require a project shader location.");
        return LoadShader(record, null, keywords);
    }

    public AssetLease<ShaderVariant> BuiltInShader(string name, IReadOnlyCollection<string>? keywords = null) =>
        LoadShader(null, ProjectPaths.Normalize(name), keywords);

    private AssetLease<ShaderVariant> LoadShader(AssetRecord? record, string? builtin, IReadOnlyCollection<string>? keywords)
    {
        // Null selects the archived default, whereas an empty set explicitly turns off optional macros.
        // Neither a normalized resource path nor a macro name can contain the ':' separator.
        string? flags = keywords == null ? null : KeywordKey(keywords);
        string name = builtin == null ? flags ?? ":" : flags == null ? builtin : builtin + ":" + flags;
        return _cache.Acquire(new(record, name), (paths: _paths, record, builtin, flags), static s =>
        {
            // Resolve and check every path segment only when opening an archive.
            var stem = s.record == null
                ? ProjectPaths.Resolve(Path.Combine(AppContext.BaseDirectory, "resources"), s.builtin!)
                : ProjectPaths.Resolve(s.paths!.Library, s.record.Blob + "/program");
            string[]? names = s.flags == null ? null : s.flags.Length == 0 ? [] : s.flags.Split(' ');
            var variant = ShaderVariant.Load(stem, names);
            // Conservative cache weight. No SPIR-V is read until the caller creates the pipeline.
            return (variant, (long)variant.VertexBytes + variant.FragmentBytes);
        });
    }

    private static string KeywordKey(IReadOnlyCollection<string> keywords)
    {
        // Never sort the caller's array or retain it as a cache key.
        if (keywords is string[] array && array.Length <= 2)
        {
            if (array.Length == 0) return "";
            var first = Checked(array[0]);
            if (array.Length == 1) return first;
            var second = Checked(array[1]);
            return string.CompareOrdinal(first, second) <= 0 ? first + " " + second : second + " " + first;
        }
        var names = keywords.ToArray();
        foreach (var name in names) Checked(name);
        Array.Sort(names, StringComparer.Ordinal);
        return string.Join(' ', names);

        static string Checked(string name) => !string.IsNullOrEmpty(name) && name.AsSpan().IndexOfAny(' ', ':') < 0
            ? name : throw new InvalidDataException("Expected one shader keyword per entry.");
    }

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
