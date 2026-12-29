using System.Buffers.Binary;
using System.Text.Json;

namespace Toy3D.Assets.Build;

internal static class GltfJson
{
    public static int Int(this JsonElement obj, string name, int fallback = 0) =>
        obj.TryGetProperty(name, out var value) ? value.GetInt32() : fallback;

    public static IEnumerable<JsonElement> Items(this JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var array) ? array.EnumerateArray() : [];

    public static float[] Floats(this JsonElement obj, string name, int count)
    {
        var array = obj.GetProperty(name);
        if (array.GetArrayLength() != count) throw new InvalidDataException($"Invalid {name}.");
        var values = array.EnumerateArray().Select(x => x.GetSingle()).ToArray();
        if (!values.All(float.IsFinite)) throw new InvalidDataException($"Invalid {name}.");
        return values;
    }
}

internal sealed class GltfDocument : IDisposable
{
    private readonly JsonDocument _json;
    private readonly string _directory;
    private readonly ReadOnlyMemory<byte> _binary;
    private readonly Dictionary<int, ReadOnlyMemory<byte>> _buffers = [];
    private long _bytes;
    public JsonElement Root => _json.RootElement;

    public GltfDocument(string file)
    {
        _directory = Path.GetDirectoryName(Path.GetFullPath(file))!;
        ReadOnlyMemory<byte> source = ProjectPaths.ReadBytes(file);
        ReadOnlyMemory<byte> json = source;
        if (Path.GetExtension(file).Equals(".glb", StringComparison.OrdinalIgnoreCase))
        {
            int offset = 0;
            if (UInt() != 0x46546C67 || UInt() != 2 || UInt() != source.Length)
                throw new InvalidDataException("Invalid GLB header.");
            json = Chunk(0x4E4F534A);
            if (offset < source.Length) _binary = Chunk(0x004E4942);
            if (offset != source.Length) throw new InvalidDataException("Unsupported GLB chunks.");

            uint UInt()
            {
                if (source.Length - offset < 4) throw new InvalidDataException("Truncated GLB.");
                uint value = BinaryPrimitives.ReadUInt32LittleEndian(source.Span[offset..]);
                offset += 4;
                return value;
            }

            ReadOnlyMemory<byte> Chunk(uint expected)
            {
                uint length = UInt();
                if (UInt() != expected || length % 4 != 0 || length > source.Length - offset)
                    throw new InvalidDataException("Invalid GLB chunk.");
                var result = source.Slice(offset, (int)length);
                offset += (int)length;
                return result;
            }
        }
        _json = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 64 });
        try
        {
            if (Root.GetProperty("asset").GetProperty("version").GetString() != "2.0" || Root.Items("extensionsRequired").Any())
                throw new InvalidDataException("Expected glTF 2.0 without required extensions.");
        }
        catch { _json.Dispose(); throw; }
    }

    public IEnumerable<string> Dependencies()
    {
        foreach (var item in Root.Items("buffers").Concat(Root.Items("images")))
            if (External(item) is { } path) yield return path;
    }

    public string? External(JsonElement source)
    {
        if (!source.TryGetProperty("uri", out var uri)) return null;
        string name = uri.GetString() ?? throw new InvalidDataException("Missing URI.");
        if (name.StartsWith("data:", StringComparison.Ordinal)) return null;
        name = Uri.UnescapeDataString(name);
        if (string.IsNullOrWhiteSpace(name) || Path.IsPathRooted(name) || name.IndexOfAny([':', '?', '#', '\\']) >= 0)
            throw new InvalidDataException("Expected a local relative glTF URI.");
        // The builder checks this resolved path against enumerated project files before any external reads.
        return Path.GetFullPath(name, _directory);
    }

    public static byte[] DataUri(JsonElement source)
    {
        string uri = source.GetProperty("uri").GetString()!;
        int comma = uri.IndexOf(',');
        if (!uri.StartsWith("data:", StringComparison.Ordinal) || comma < 0 ||
            !uri.AsSpan(0, comma).EndsWith(";base64", StringComparison.Ordinal))
            throw new InvalidDataException("Expected base64 data URI.");
        return Convert.FromBase64String(uri[(comma + 1)..]);
    }

    public ReadOnlyMemory<byte> View(int index, Func<string, Guid> resolve, out int stride)
    {
        var view = Root.GetProperty("bufferViews")[index];
        int buffer = view.GetProperty("buffer").GetInt32();
        if (!_buffers.TryGetValue(buffer, out var data))
        {
            var source = Root.GetProperty("buffers")[buffer];
            int size = source.GetProperty("byteLength").GetInt32();
            if (size <= 0 || (_bytes += size) > ProjectPaths.MaxFile) throw new InvalidDataException("Invalid glTF buffer size.");
            if (External(source) is { } path)
            {
                resolve(path);
                data = ProjectPaths.ReadBytes(path, size);
            }
            else if (source.TryGetProperty("uri", out _)) data = DataUri(source);
            else if (buffer == 0) data = _binary;
            if (data.Length < size || data.Length - size > 3) throw new InvalidDataException("Invalid buffer length.");
            _buffers.Add(buffer, data = data[..size]);
        }
        int offset = view.Int("byteOffset"), length = view.GetProperty("byteLength").GetInt32();
        stride = view.Int("byteStride");
        if (offset < 0 || length <= 0 || offset > data.Length - length ||
            stride != 0 && (stride is < 4 or > 252 || stride % 4 != 0))
            throw new InvalidDataException("Invalid glTF buffer view.");
        return data.Slice(offset, length);
    }

    public Accessor Read(int index, string type, Func<string, Guid> resolve)
    {
        var source = Root.GetProperty("accessors")[index];
        if (source.TryGetProperty("sparse", out _) || source.GetProperty("type").GetString() != type)
            throw new InvalidDataException($"Expected a dense {type} accessor.");
        int count = source.GetProperty("count").GetInt32(), component = source.GetProperty("componentType").GetInt32();
        bool normalized = source.TryGetProperty("normalized", out var flag) && flag.GetBoolean();
        if (!(type switch
        {
            "SCALAR" => !normalized && component is 5121 or 5123 or 5125,
            "VEC2" when normalized => component is 5121 or 5123,
            _ => !normalized && component == 5126,
        })) throw new InvalidDataException("Unsupported glTF component type.");
        var view = View(source.GetProperty("bufferView").GetInt32(), resolve, out int stride);
        int width = component switch { 5121 => 1, 5123 => 2, _ => 4 };
        int size = width * (type switch { "VEC3" => 3, "VEC2" => 2, _ => 1 });
        int start = source.Int("byteOffset");
        if (stride == 0) stride = size;
        if (stride < size || start < 0 || start % width != 0 || count <= 0 ||
            start + (long)(count - 1) * stride + size > view.Length)
            throw new InvalidDataException("Invalid glTF accessor range.");
        return new(view[start..], count, stride, width);
    }

    public void Dispose() => _json.Dispose();
}

internal readonly record struct Accessor(ReadOnlyMemory<byte> Data, int Count, int Stride, int Width)
{
    public uint Index(int i)
    {
        var span = Data.Span[(i * Stride)..];
        return Width switch
        {
            1 => span[0],
            2 => BinaryPrimitives.ReadUInt16LittleEndian(span),
            _ => BinaryPrimitives.ReadUInt32LittleEndian(span),
        };
    }

    public float Value(int i, int c)
    {
        var span = Data.Span[(i * Stride + c * Width)..];
        return Width switch
        {
            1 => span[0] / 255f,
            2 => BinaryPrimitives.ReadUInt16LittleEndian(span) / 65535f,
            _ => BinaryPrimitives.ReadSingleLittleEndian(span),
        };
    }

    public System.Numerics.Vector3 Vector(int i) => new(Value(i, 0), Value(i, 1), Value(i, 2));
}
