using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Toy3D.Core.Objects;
using Toy3D.Core.Reflection;

namespace Toy3D.Core.Serialization;

/// <summary>Versioned, UTF-8 object graphs. Only explicitly registered factories can be called by a document.</summary>
public sealed partial class ObjectSerializer
{
    public const int FormatVersion = 1;
    private readonly TypeRegistry _registry;
    private readonly Dictionary<(string Type, int Version), Action<JsonObject>> _migrations = [];
    private readonly int _maxBytes, _maxObjects, _maxElements;

    public ObjectSerializer(TypeRegistry registry, int maxBytes = 16 * 1024 * 1024,
        int maxObjects = 65536, int maxElements = 1_048_576)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxObjects);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxElements);
        _registry = registry;
        _maxBytes = maxBytes;
        _maxObjects = maxObjects;
        _maxElements = maxElements;
    }

    // Each migration upgrades the data of one type by exactly one version.
    public void AddMigration<T>(int fromVersion, Action<JsonObject> upgrade) where T : EngineObject
    {
        ArgumentNullException.ThrowIfNull(upgrade);
        var type = _registry.Get<T>();
        if (fromVersion < 1 || fromVersion >= type.Version) throw new ArgumentOutOfRangeException(nameof(fromVersion));
        _migrations.Add((type.Name, fromVersion), upgrade);
    }

    public byte[] Serialize(ObjectStore store, IReadOnlySet<EngineObject>? omit = null) =>
        Serialize(store, omit, null);

    /// <summary>Overwrite the supplied buffer only after successful validation and only on an exact size match.</summary>
    public byte[] Serialize(ObjectStore store, IReadOnlySet<EngineObject>? omit, byte[]? reusable)
    {
        using var bytes = new DocumentBuffer(_maxBytes);
        Write(bytes, store, omit);
        return bytes.ToArray(reusable);
    }

    // Transfer ownership of a complete, validated snapshot to a synchronous or background writer.
    internal DocumentBuffer Capture(ObjectStore store, IReadOnlySet<EngineObject>? omit, int maxBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        var bytes = new DocumentBuffer(Math.Min(maxBytes, _maxBytes));
        try
        {
            Write(bytes, store, omit);
            return bytes;
        }
        catch { bytes.Dispose(); throw; }
    }

    /// <summary>Validate and compare the complete serialized graph without allocating a second snapshot.</summary>
    public bool ContentEquals(ObjectStore store, ReadOnlySpan<byte> expected, IReadOnlySet<EngineObject>? omit = null)
    {
        using var bytes = new DocumentBuffer(_maxBytes);
        Write(bytes, store, omit);
        return bytes.Matches(expected);
    }

    private void Write(DocumentBuffer bytes, ObjectStore store, IReadOnlySet<EngineObject>? omit)
    {
        ArgumentNullException.ThrowIfNull(store);
        using var read = store.BeginRead();
        if (store.Count > _maxObjects) throw new InvalidDataException("Too many objects.");
        int remaining = _maxElements;
        using var writer = new Utf8JsonWriter(bytes, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        writer.WriteString("format", "Toy3D");
        writer.WriteNumber("version", FormatVersion);
        writer.WriteStartArray("objects");
        foreach (var item in store.Objects)
        {
            if (omit?.Contains(item) == true) continue;
            var type = _registry.Get(item.GetType());
            writer.WriteStartObject();
            writer.WriteString("id", item.Id);
            writer.WriteString("type", type.Name);
            writer.WriteNumber("version", type.Version);
            writer.WriteString("name", item.Name ?? throw new InvalidDataException("Missing object name."));
            writer.WriteStartObject("data");
            foreach (ref readonly var field in PropertyWriter.For(type))
            {
                writer.WritePropertyName(field.Name);
                if (field.WriteValue != null)
                {
                    field.WriteValue(writer, item);
                    CheckSize(writer.BytesCommitted + writer.BytesPending);
                    continue;
                }
                var property = field.Property;
                var value = property.GetValue(item);
                if (omit != null)
                {
                    if (value is EngineObject link && omit.Contains(link))
                    {
                        if (!property.AllowsNull) throw new InvalidDataException($"Required reference to omitted object in {property.Name}.");
                        value = null;
                    }
                    if (property.ElementType?.IsAssignableTo(typeof(EngineObject)) == true &&
                        value is System.Collections.IList list && list.OfType<EngineObject>().Any(omit.Contains))
                        throw new InvalidDataException($"Collection references an omitted object in {property.Name}.");
                }
                property.Validate(item, value);
                PropertyJson.Write(writer, value, property.ElementType, ref remaining);
                CheckSize(writer.BytesCommitted + writer.BytesPending);
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
            CheckSize(writer.BytesCommitted + writer.BytesPending);
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
    }

    public ObjectStore Deserialize(ReadOnlyMemory<byte> utf8)
    {
        CheckSize(utf8.Length);
        var store = new ObjectStore();
        try
        {
            using var batch = store.GuardMembership();
            using var document = JsonDocument.Parse(utf8, new JsonDocumentOptions { MaxDepth = 32, AllowDuplicateProperties = false });
            var root = document.RootElement;
            if (root.GetPropertyCount() != 3 || root.GetProperty("format").GetString() != "Toy3D" ||
                root.GetProperty("version").GetInt32() != FormatVersion)
                throw new InvalidDataException("Unknown document format or version.");
            var objects = root.GetProperty("objects");
            if (objects.GetArrayLength() > _maxObjects) throw new InvalidDataException("Too many objects.");
            var records = new List<(EngineObject Item, EngineTypeInfo Type, JsonElement Data)>(objects.GetArrayLength());
            foreach (var record in objects.EnumerateArray())
            {
                if (record.GetPropertyCount() != 5) throw new InvalidDataException("Unexpected object record.");
                var id = record.GetProperty("id").GetGuid();
                var type = _registry.Get(record.GetProperty("type").GetString()!);
                var data = Upgrade(type, record.GetProperty("version").GetInt32(), record.GetProperty("data"));
                var item = type.Factory();
                item.Name = record.GetProperty("name").GetString() ?? throw new InvalidDataException("Missing object name.");
                batch.Attach(item, id);
                records.Add((item, type, data));
            }

            int remaining = _maxElements;
            foreach (var (item, type, data) in records)
            {
                foreach (var field in data.EnumerateObject())
                {
                    if (!type.TryGet(field.Name, out var property) || property == null || property.Transient)
                        throw new InvalidDataException($"Unexpected property on {type.Name}: {field.Name}.");
                    var value = PropertyJson.Read(field.Value, property, store, ref remaining);
                    property.Restore(item, value);
                }
                foreach (var property in type.StoredProperties)
                {
                    if (property.Required && !data.TryGetProperty(property.Name, out _))
                        throw new InvalidDataException($"Missing required property {type.Name}.{property.Name}.");
                    property.Validate(item, property.GetValue(item));
                }
            }
            batch.ActivateAll();
            return store;
        }
        catch (Exception error)
        {
            try { store.Dispose(); }
            catch (Exception cleanup) { throw new AggregateException(error, cleanup); }
            if (error is JsonException or FormatException or OverflowException or ArgumentException or
                InvalidOperationException or KeyNotFoundException or TargetInvocationException)
                throw new InvalidDataException("Invalid Toy3D object graph.", error);
            throw;
        }
    }

    private JsonElement Upgrade(EngineTypeInfo type, int version, JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || version < 1 || version > type.Version)
            throw new InvalidDataException($"Invalid data or version for {type.Name}.");
        if (version == type.Version) return data;
        var fields = JsonNode.Parse(data.GetRawText())!.AsObject();
        while (version < type.Version)
        {
            if (!_migrations.TryGetValue((type.Name, version), out var upgrade))
                throw new InvalidDataException($"Missing {type.Name} migration from v{version}.");
            upgrade(fields);
            version++;
        }
        return JsonSerializer.SerializeToElement(fields);
    }

    public ObjectStore Load(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        long size = input.Length;
        CheckSize(size);
        var bytes = new byte[(int)size];
        input.ReadExactly(bytes);
        return Deserialize(bytes);
    }

    public void Save(string path, ObjectStore store, IReadOnlySet<EngineObject>? omit = null)
    {
        var destination = Path.GetFullPath(path);
        using var bytes = Capture(store, omit, _maxBytes);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
            {
                bytes.WriteTo(output.Write);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, destination, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private void CheckSize(long length)
    {
        if (length > _maxBytes) throw new InvalidDataException("Object document exceeds byte limit.");
    }
}
