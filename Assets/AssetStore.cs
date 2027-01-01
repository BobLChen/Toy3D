namespace Toy3D.Assets;

/// <summary>Return an owned, seekable stream bounded to one blob. Legacy blobs still contain their Brotli envelope.</summary>
public interface IAssetStore
{
    Stream OpenRead(AssetRecord record);
}

public sealed class ProjectAssetStore(ProjectPaths paths) : IAssetStore
{
    public string Location(AssetRecord record) => Location(record, out _);

    public bool Exists(AssetRecord record)
    {
        Location(record, out bool exists);
        return exists;
    }

    private string Location(AssetRecord record, out bool exists)
    {
        string root = record.Storage == AssetStorage.Imported ? paths.Imported : paths.Library;
        return ProjectPaths.Resolve(root, record.Blob + (record.Storage == AssetStorage.Legacy ? ".br" : ".t3a"), out exists);
    }

    public Stream OpenRead(AssetRecord record) => new FileStream(Location(record), FileMode.Open,
        FileAccess.Read, FileShare.Read | FileShare.Delete, 1, FileOptions.RandomAccess);
}

public sealed partial class AssetManager
{
    private readonly IAssetStore? _store;

    public AssetManager(AssetCatalog catalog, IAssetStore store, long budgetBytes = 0)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _cache = new(budgetBytes);
    }

    private AssetRecord Require(Guid id, AssetKind kind)
    {
        var record = Catalog[id];
        return record.Kind == kind ? record : throw new InvalidDataException($"Expected {kind}.");
    }

    private T ReadFields<T>(AssetRecord record, Func<AssetReader, T> decode)
    {
        if (record.Storage == AssetStorage.Legacy) throw new InvalidDataException("Expected a tagged asset.");
        using var stream = _store!.OpenRead(record);
        if (stream.Length - stream.Position != record.Length) throw new InvalidDataException("Wrong asset length.");
        return decode(AssetFile.Open(stream, record.Kind, record.Length));
    }

    public T ReadFields<T>(Guid id, AssetKind kind, Func<AssetReader, T> decode) => ReadFields(Require(id, kind), decode);

    public AssetLease<T> AcquireFields<T>(Guid id, AssetKind kind,
        Func<AssetReader, (T Value, long Bytes)> decode) where T : class
    {
        var record = Require(id, kind);
        ArgumentNullException.ThrowIfNull(decode);
        return _cache.Acquire(new(record), (manager: this, record, decode), static s => s.manager.ReadFields(s.record, s.decode));
    }

    private (MeshData, long) Mesh(AssetRecord record)
    {
        if (record.Storage == AssetStorage.Legacy) return MeshData.Decode(Read(record));
        var data = ReadFields(record, MeshData.Load);
        return (data, data.Size);
    }

    public AssetLease<MeshData> AcquireMesh(Guid id)
    {
        var record = Require(id, AssetKind.Model);
        return _cache.Acquire(new(record), (manager: this, record), static s => s.manager.Mesh(s.record));
    }

    public Task<AssetLease<MeshData>> AcquireMeshAsync(Guid id, CancellationToken token = default)
    {
        var record = Require(id, AssetKind.Model);
        return _cache.AcquireAsync(new ResourceKey(record), () => Mesh(record), token);
    }

    private (TextureData, long) Texture(AssetRecord record, int firstMip, int? levels)
    {
        if (record.Storage != AssetStorage.Legacy)
        {
            var data = ReadFields(record, f => TextureData.Load(f, firstMip, levels));
            return (data, data.Pixels.Length);
        }
        var (old, bytes) = TextureData.Decode(Read(record));
        if (firstMip == 0 && levels == null) return (old, bytes);
        if ((uint)firstMip >= (uint)old.Levels || levels is <= 0 || levels > old.Levels - firstMip)
            throw new ArgumentOutOfRangeException(nameof(firstMip));
        var info = old.Info with { Width = Math.Max(1, old.Width >> firstMip), Height = Math.Max(1, old.Height >> firstMip),
            Levels = levels ?? old.Levels - firstMip };
        int start = firstMip == 0 ? 0 : TextureData.ByteCount(old.Width, old.Height, firstMip);
        return (new(info, old.Pixels.AsSpan(start, info.Size).ToArray()), info.Size);
    }

    public TextureInfo DescribeTexture(Guid id)
    {
        var record = Require(id, AssetKind.Texture);
        if (record.Storage != AssetStorage.Legacy) return ReadFields(record, TextureData.Describe);
        using var lease = AcquireTexture(id);
        return lease.Value.Info;
    }

    public AssetLease<TextureData> AcquireTexture(Guid id, int firstMip = 0, int? levels = null)
    {
        var record = Require(id, AssetKind.Texture);
        string? range = firstMip == 0 && !levels.HasValue ? null : $"mip:{firstMip}:{levels}";
        return _cache.Acquire(new(record, range), (manager: this, record, firstMip, levels),
            static s => s.manager.Texture(s.record, s.firstMip, s.levels));
    }

    public Task<AssetLease<TextureData>> AcquireTextureAsync(Guid id, CancellationToken token = default)
    {
        var record = Require(id, AssetKind.Texture);
        return _cache.AcquireAsync(new ResourceKey(record), () => Texture(record, 0, null), token);
    }
}
