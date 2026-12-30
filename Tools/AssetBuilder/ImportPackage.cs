using System.Security.Cryptography;
using System.Text;

namespace Toy3D.Assets.Build;

// A small, durable receipt lives under Assets. Imported blobs are project data and outlive Library.
internal sealed class ImportPackage(ProjectPaths paths, string path, Guid id)
{
    private const string Parts = ".parts/";
    private readonly Dictionary<Guid, AssetRecord> _entries = [];
    private readonly Dictionary<string, string> _inputs = new(StringComparer.Ordinal);
    public Guid Id => id;
    public string Path => path;
    public IEnumerable<AssetRecord> Entries => _entries.Values;
    public string Fingerprint { get; private set; } = "";

    public Guid Child(string key)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes($"{id:N}/{key}"), hash);
        return new(hash[..16]);
    }

    public void Track(string relative, string hash) => _inputs[ProjectPaths.Normalize(relative)] = hash;

    public bool Current(string fingerprint, string directory)
    {
        if (fingerprint != Fingerprint) return false;
        foreach (var (relative, hash) in _inputs)
        {
            var file = ProjectPaths.Resolve(directory, relative);
            if (!File.Exists(file)) continue; // Cooked resources remain usable after source removal.
            using var stream = File.OpenRead(file);
            if (stream.Length > ProjectPaths.MaxFile || Convert.ToHexString(SHA256.HashData(stream)) != hash) return false;
        }
        return Available();
    }

    public bool Available()
    {
        var store = new ProjectAssetStore(paths);
        foreach (var e in Entries)
        {
            var info = new FileInfo(store.Location(e));
            if (!info.Exists || info.Length != e.Length) return false;
        }
        return true;
    }

    public void Add(Guid key, string name, AssetKind kind, Action<Stream> encode, IEnumerable<Guid>? dependencies = null)
    {
        if (_entries.Count >= 65536) throw new InvalidDataException("Too many imported assets.");
        string logical = key == id ? path : ProjectPaths.Normalize(path + Parts + name);
        var (blob, length) = ArtifactWriter.Save(paths.Imported, encode);
        var deps = dependencies?.Distinct().Order().ToArray() ?? [];
        string revision = Revision(blob, deps);
        _entries.Add(key, new(key, logical, kind, revision, blob, length, deps, AssetStorage.Imported));
    }

    private string Revision(string blob, Guid[] dependencies)
    {
        if (dependencies.Length == 0) return blob;
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        digest.AppendData(Convert.FromHexString(blob));
        foreach (var dep in dependencies)
        {
            if (!_entries.TryGetValue(dep, out var record)) throw new InvalidDataException("Unresolved import dependency.");
            digest.AppendData(dep.ToByteArray());
            digest.AppendData(Convert.FromHexString(record.Revision));
        }
        return Convert.ToHexString(digest.GetHashAndReset());
    }

    public byte[] Encode(string fingerprint, bool linked) => AssetFile.Encode(AssetKind.ImportIndex, fields =>
    {
        fields.Field(1, w =>
        {
            w.WriteGuid(id);
            w.Write(Convert.FromHexString(fingerprint));
            w.Write7BitEncodedInt(_entries.Count);
            foreach (var entry in Entries)
            {
                w.WriteGuid(entry.Id);
                w.Write(entry.Id == id ? "" : entry.Path[(path.Length + Parts.Length)..]);
                w.Write((ushort)entry.Kind);
                w.Write(Convert.FromHexString(entry.Blob));
                w.Write7BitEncodedInt(entry.Length);
                w.Write7BitEncodedInt(entry.Dependencies.Length);
                foreach (var dep in entry.Dependencies) w.WriteGuid(dep);
            }
        });
        if (linked && _inputs.Count > 0) fields.Field(2, w =>
        {
            w.Write7BitEncodedInt(_inputs.Count);
            foreach (var (name, hash) in _inputs)
            {
                w.Write(name);
                w.Write(Convert.FromHexString(hash));
            }
        }, required: false);
    });

    public static ImportPackage Open(ProjectPaths paths, string logical, string index)
    {
        using var file = File.OpenRead(index);
        if (file.Length > 16 * 1024 * 1024) throw new InvalidDataException("Oversized import index.");
        var fields = AssetFile.Open(file, AssetKind.ImportIndex);
        fields.Expect(1, 2);
        var package = fields.Read(1, r =>
        {
            var result = new ImportPackage(paths, logical, r.ReadGuid()) { Fingerprint = Hash(r) };
            int count = r.Count(65536, 53);
            for (int i = 0; i < count; i++)
            {
                Guid key = r.ReadGuid();
                string name = r.Text(4096);
                var kind = (AssetKind)r.ReadUInt16();
                var blob = Hash(r);
                int length = r.Read7BitEncodedInt();
                var deps = new Guid[r.Count(count, 16)];
                for (int j = 0; j < deps.Length; j++) deps[j] = r.ReadGuid();
                if (length is <= 0 or > ProjectPaths.MaxFile ||
                    (key == result.Id ? name != "" || ProjectBuilder.KindOf(logical) != kind :
                        name == "" || kind is not (AssetKind.Texture or AssetKind.Model or >= AssetKind.Animation and <= AssetKind.Media)))
                    throw new InvalidDataException("Invalid import entry.");
                string path = key == result.Id ? logical : ProjectPaths.Normalize(logical + Parts + name);
                if (!result._entries.TryAdd(key, new(key, path, kind, result.Revision(blob, deps), blob, length, deps, AssetStorage.Imported)))
                    throw new InvalidDataException("Duplicate imported asset.");
            }
            if (!result._entries.ContainsKey(result.Id) || ProjectBuilder.KindOf(logical) is not (AssetKind.Texture or AssetKind.ModelScene))
                throw new InvalidDataException("Invalid import root.");
            return result;
        });
        if (fields.Has(2)) fields.Read(2, r =>
        {
            int count = r.Count(65536, 33);
            for (int i = 0; i < count; ++i) package.Track(r.Text(4096), Hash(r));
            return true;
        });
        return package;

        static string Hash(BinaryReader r)
        {
            Span<byte> bytes = stackalloc byte[32];
            r.BaseStream.ReadExactly(bytes);
            return Convert.ToHexString(bytes);
        }
    }
}
