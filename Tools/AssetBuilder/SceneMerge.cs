using System.Text.Json;
using Toy3D.Scenes;

namespace Toy3D.Assets.Build;

public enum MergeChoice { Unresolved, Local, Incoming }

public sealed record SceneConflict(Guid Id, string Type, string Name, string Field, string Original, string Local, string Incoming);

/// <summary>Three-way merge of typed Toy3D documents. Conflicts never enter the serialized game data.</summary>
public sealed class SceneMerge
{
    private const int Limit = 16 * 1024 * 1024;
    private readonly SceneSchema _schema;
    private readonly bool _prefab;
    private readonly byte[] _common, _local, _incoming;
    private readonly string? _file;
    private readonly byte[]? _disk;
    private readonly byte[]? _merged;
    private readonly List<SceneConflict> _conflicts = [];
    public IReadOnlyList<SceneConflict> Conflicts => _conflicts.AsReadOnly();
    public ReadOnlyMemory<byte> Incoming => _incoming;
    public bool ExternalChanges => !_common.AsSpan().SequenceEqual(_incoming);

    public SceneMerge(ReadOnlyMemory<byte> common, ReadOnlyMemory<byte> local, ReadOnlyMemory<byte> incoming,
        bool prefab = false, SceneSchema? schema = null)
    {
        _schema = schema ?? new();
        _prefab = prefab;
        _common = Normalize(common);
        _local = Normalize(local);
        _incoming = Normalize(incoming);
        _merged = Combine(null);
    }

    // The editor already holds normalized, validated snapshots for the base and the local state.
    private SceneMerge(string file, byte[] common, byte[] local, SceneSchema schema)
    {
        _schema = schema;
        _file = Path.GetFullPath(file);
        _prefab = Prefab(file);
        _common = common;
        _local = local;
        _disk = Read(_file);
        _incoming = _disk.AsSpan().SequenceEqual(common) ? common : Normalize(_disk);
        _merged = ExternalChanges ? Combine(null) : local;
    }

    public static SceneMerge Review(string file, byte[] common, SceneWorld local)
    {
        if (Prefab(file)) CheckRoot(local);
        return new(file, common.ToArray(), local.Serialize(), local.Schema);
    }

    public static SceneMerge FromFiles(string common, string local, string incoming, string output) =>
        new(Read(common), Read(local), Read(incoming), Prefab(output));

    private static byte[] Read(string file)
    {
        if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Scene merges cannot follow file links.");
        return ProjectPaths.ReadBytes(file, Limit);
    }

    public static bool Prefab(string file) => ProjectBuilder.KindOf(file) switch
    {
        AssetKind.Prefab => true,
        AssetKind.Scene => false,
        _ => throw new InvalidDataException("Choose a .toy3d scene or .prefab file."),
    };

    public static void CheckRoot(SceneWorld world)
    {
        if (world.Nodes.Where(n => n.Parent == null).Take(2).Count() != 1)
            throw new InvalidDataException("A prefab requires exactly one root. Parent the other objects before saving.");
    }

    private byte[] Normalize(ReadOnlyMemory<byte> bytes)
    {
        using var world = SceneWorld.Deserialize(bytes, _schema);
        if (_prefab) CheckRoot(world);
        return world.Serialize();
    }

    public byte[] Resolve(IReadOnlyList<MergeChoice>? choices = null)
    {
        if ((choices?.Count ?? 0) != _conflicts.Count ||
            choices != null && choices.Any(c => c is not (MergeChoice.Local or MergeChoice.Incoming)))
            throw new InvalidOperationException("Resolve every conflicting field before saving.");
        return _merged?.ToArray() ?? Combine(choices!)!;
    }

    internal static FileStream LockForEdit(string file)
    {
        string path = file + ".edit.tmp";
        for (int attempt = 0; ; ++attempt)
        {
            try
            {
                return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows() && attempt < 3)
            {
                // A competing DeleteOnClose can leave the name briefly pending deletion.
                // Retry only acquisition. Persistent permission errors and ordinary lock contention propagate.
                Thread.Sleep(1 << attempt);
            }
        }
    }

    /// <summary>Only commit a reviewed editor snapshot if neither side changed during review.</summary>
    public byte[] Commit(string file, SceneWorld current, IReadOnlyList<MergeChoice>? choices = null)
    {
        if (_file == null || _disk == null || !string.Equals(_file, Path.GetFullPath(file), OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) || !_local.AsSpan().SequenceEqual(current.Serialize()))
            throw new InvalidOperationException("Local changes during review. Save again to refresh the comparison.");
        byte[] output = Resolve(choices);
        // A cooperating writer cannot replace the target between our last read and the atomic rename.
        using var guard = LockForEdit(_file);
        if (!_disk.AsSpan().SequenceEqual(Read(_file)))
            throw new IOException("File changed again on disk. Save again to review the latest version.");
        if (!output.AsSpan().SequenceEqual(_incoming)) ProjectPaths.WriteAtomic(_file, output);
        return output;
    }

    private byte[]? Combine(IReadOnlyList<MergeChoice>? choices)
    {
        using var common = JsonDocument.Parse(_common);
        using var local = JsonDocument.Parse(_local);
        using var incoming = JsonDocument.Parse(_incoming);
        var before = Index(common);
        var left = Index(local);
        var right = Index(incoming);
        var root = before.Single(p => TypeName(p.Value) == "Scene").Key;
        if (!left.ContainsKey(root) || !right.ContainsKey(root) || TypeName(left[root]) != "Scene" || TypeName(right[root]) != "Scene")
            throw new InvalidDataException("These files do not share a scene identity. Save your work to another file.");
        if (_local.AsSpan().SequenceEqual(_common)) return _incoming;
        if (_local.AsSpan().SequenceEqual(_incoming) || !ExternalChanges) return _local;
        foreach (var side in new[] { left, right })
            if (!before.Keys.Where(side.ContainsKey).SequenceEqual(side.Keys.Where(before.ContainsKey)))
                throw new InvalidDataException("Concurrent object reordering requires manual review. Save a separate copy.");

        int next = 0;
        var groups = DeletedObjects();
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream);
        writer.WriteStartObject();
        writer.WriteString("format", "Toy3D");
        writer.WriteNumber("version", common.RootElement.GetProperty("version").GetInt32());
        writer.WriteStartArray("objects");
        // Stable creation order within each branch. Keep disk additions ahead of local additions.
        foreach (var id in before.Keys.Concat(right.Keys).Concat(left.Keys).Distinct())
        {
            var original = before.GetValueOrDefault(id);
            var mine = left.GetValueOrDefault(id);
            var other = right.GetValueOrDefault(id);
            if (groups.TryGetValue(id, out bool useLocal)) Write(useLocal ? mine : other);
            else if (Same(mine, other) || Same(original, other)) Write(mine);
            else if (Same(original, mine)) Write(other);
            else if (Missing(original) || Missing(mine) || Missing(other))
            {
                var item = Missing(mine) ? other : mine;
                Write(Pick(item, "Object", mine, other));
            }
            else
            {
                string type = TypeName(original);
                if (TypeName(mine) != type || TypeName(other) != type)
                    throw new InvalidDataException("An object changed type while being edited. Save a separate copy.");
                writer.WriteStartObject();
                writer.WriteString("id", id);
                writer.WriteString("type", type);
                writer.WriteNumber("version", original.GetProperty("version").GetInt32());
                writer.WritePropertyName("name");
                Pick(original, "Name", mine.GetProperty("name"), other.GetProperty("name"), original.GetProperty("name")).WriteTo(writer);
                writer.WriteStartObject("data");
                var data = original.GetProperty("data");
                var a = mine.GetProperty("data");
                var b = other.GetProperty("data");
                var fields = _schema.Types.Get(type).Properties;
                // Parallel arrays encode related records (timeline keys, behavior nodes, blend points).
                // Mixing two independently edited sets may be well typed yet pair unrelated values.
                var lists = fields.Where(p => !p.Transient && p.ElementType != null).Select(p => p.Name).ToArray();
                bool Changed(JsonElement x, JsonElement y) => lists.Any(k => !Same(x.GetProperty(k), y.GetProperty(k)));
                JsonElement collections = default;
                if (Changed(data, a) && Changed(data, b) && Changed(a, b))
                {
                    string label = lists.Length == 1 ? lists[0] : "Linked lists";
                    var keys = lists.Where(k => !Same(a.GetProperty(k), b.GetProperty(k))).ToArray();
                    var key = keys[0];
                    int at = FirstChange(a.GetProperty(key), b.GetProperty(key));
                    collections = Decide(original, label, ListSummary(data, key, at), ListSummary(a, key, at),
                        ListSummary(b, key, at)) ? a : b;
                }
                foreach (var field in fields)
                {
                    if (field.Transient) continue;
                    string key = field.Name;
                    writer.WritePropertyName(key);
                    if (field.ElementType != null && !Missing(collections)) collections.GetProperty(key).WriteTo(writer);
                    else Pick(original, key, a.GetProperty(key), b.GetProperty(key), data.GetProperty(key)).WriteTo(writer);
                }
                writer.WriteEndObject();
                writer.WriteEndObject();
            }
            if (stream.Length + writer.BytesPending > Limit) throw new InvalidDataException("Merged scene exceeds 16 MB.");
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
        if (choices == null && next != 0) return null;
        // Reconstruct before writing. Dangling references, duplicate components, invalid constraints and cycles must fail closed.
        try { return Normalize(stream.ToArray()); }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidDataException($"Merged objects are incompatible. Save a separate copy. {ex.Message}", ex);
        }

        // Deleting a node also removes every component on it. Restoring only modified
        // properties would leave the surviving node stripped of its unchanged components.
        Dictionary<Guid, bool> DeletedObjects()
        {
            var selected = new Dictionary<Guid, bool>();
            var removed = before.Where(p => TypeName(p.Value) == "GameObject" && left.ContainsKey(p.Key) != right.ContainsKey(p.Key))
                .ToDictionary(p => p.Key, p => new HashSet<Guid> { p.Key });
            if (removed.Count == 0) return selected;
            foreach (var snapshot in new[] { before, left, right })
                foreach (var (id, record) in snapshot)
                    if (record.GetProperty("data").TryGetProperty("Node", out var owner) && owner.ValueKind == JsonValueKind.String &&
                        owner.TryGetGuid(out var node) && removed.TryGetValue(node, out var members))
                        members.Add(id);
            // A nested deletion is a single decision for the complete affected subtree.
            var parenting = new Dictionary<Guid, Guid>();
            foreach (var entry in before.Values)
            {
                if (TypeName(entry) != "GameObject") continue;
                var parent = entry.GetProperty("data").GetProperty("Parent");
                if (parent.ValueKind == JsonValueKind.String)
                    parenting[entry.GetProperty("id").GetGuid()] = parent.GetGuid();
            }
            foreach (var (id, members) in removed)
            {
                Guid rootId = id;
                while (parenting.TryGetValue(rootId, out var parent) && removed.ContainsKey(parent) &&
                    left.ContainsKey(id) == left.ContainsKey(parent)) rootId = parent;
                if (rootId == id) continue;
                removed[rootId].UnionWith(members);
                members.Clear();
            }
            foreach (var (id, members) in removed)
            {
                bool deletedHere = !left.ContainsKey(id);
                var survivor = deletedHere ? right : left;
                if (!members.Any(k => !Same(before.GetValueOrDefault(k), survivor.GetValueOrDefault(k)))) continue;
                string keep = $"Keep edited object  ·  {members.Count(survivor.ContainsKey)} records";
                bool mine = Decide(before[id], "Object and components", "Present",
                    deletedHere ? "Deleted" : keep, deletedHere ? keep : "Deleted");
                foreach (var k in members) selected[k] = mine;
            }
            return selected;
        }

        void Write(JsonElement item)
        {
            if (!Missing(item)) item.WriteTo(writer);
        }

        JsonElement Pick(JsonElement record, string field, JsonElement a, JsonElement b, JsonElement original = default)
        {
            if (Same(a, b) || !Missing(original) && Same(original, b)) return a;
            if (!Missing(original) && Same(original, a)) return b;
            return Decide(record, field, Missing(original) && field == "Object" ?
                (before.TryGetValue(record.GetProperty("id").GetGuid(), out var previous) ? Describe(previous) : "New object")
                : Describe(original), Describe(a), Describe(b)) ? a : b;
        }

        bool Decide(JsonElement record, string field, string original, string a, string b)
        {
            if (++next > 512) throw new InvalidDataException("Over 512 conflicts. Merge smaller changes first.");
            if (choices != null) return choices[next - 1] == MergeChoice.Local;
            var owner = record;
            if (record.GetProperty("data").TryGetProperty("Node", out var entry) && entry.ValueKind == JsonValueKind.String &&
                entry.TryGetGuid(out var node) && before.TryGetValue(node, out var found)) owner = found;
            _conflicts.Add(new(record.GetProperty("id").GetGuid(), TypeName(record),
                Short(owner.GetProperty("name").GetString()!), field, original, a, b));
            return true;
        }
    }

    private static Dictionary<Guid, JsonElement> Index(JsonDocument document) =>
        document.RootElement.GetProperty("objects").EnumerateArray().ToDictionary(o => o.GetProperty("id").GetGuid());

    private static bool Missing(JsonElement item) => item.ValueKind == JsonValueKind.Undefined;
    private static bool Same(JsonElement a, JsonElement b) =>
        Missing(a) || Missing(b) ? Missing(a) && Missing(b) : JsonElement.DeepEquals(a, b);

    private static string TypeName(JsonElement element) => element.GetProperty("type").GetString()!;
    private static string Short(string text) => text.Length <= 140 ? text : text[..139] + "…";
    private static string Describe(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Undefined => "Deleted",
        JsonValueKind.String => "“" + Short(element.GetString()!).ReplaceLineEndings(" ") + "”",
        _ => Short(string.Join(" ", Short(element.GetRawText()).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))),
    };

    private static int FirstChange(JsonElement a, JsonElement b)
    {
        if (a.ValueKind != JsonValueKind.Array || b.ValueKind != JsonValueKind.Array) return 0;
        int at = 0;
        var other = b.EnumerateArray();
        foreach (var value in a.EnumerateArray())
        {
            if (!other.MoveNext() || !Same(value, other.Current)) break;
            at++;
        }
        return at;
    }

    private static string ListSummary(JsonElement data, string key, int at)
    {
        var array = data.GetProperty(key);
        if (array.ValueKind != JsonValueKind.Array) return Describe(array);
        int length = array.GetArrayLength();
        return at >= length ? $"{key} ends at {length}" : $"{key}[{at}] = {Describe(array[at])}  ·  {length} items";
    }
}
