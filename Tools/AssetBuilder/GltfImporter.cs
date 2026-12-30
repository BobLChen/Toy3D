using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Toy3D.Core.Geometry;

namespace Toy3D.Assets.Build;

public sealed class GltfImporter : IAssetImporter
{
    public AssetKind Kind => AssetKind.Model;
    public string Version => "gltf-static-2-" + TextureImporter.CodecVersion;

    public IEnumerable<string> Dependencies(string file) =>
        Parse(file, doc => doc.Dependencies().Distinct(StringComparer.Ordinal).ToArray());

    public byte[] Import(string file, ImportSettings settings, Func<string, Guid> resolve) =>
        Load(file, settings, resolve).Encode();

    internal MeshData Load(string file, ImportSettings settings, Func<string, Guid> resolve) =>
        Parse(file, doc => new Importer(doc, settings, resolve).Build());

    private static T Parse<T>(string file, Func<GltfDocument, T> read)
    {
        try
        {
            using var doc = new GltfDocument(file);
            return read(doc);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or FormatException or InvalidOperationException
            or KeyNotFoundException or IndexOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException($"Invalid glTF: {Path.GetFileName(file)}.", ex);
        }
    }

    private sealed class Importer(GltfDocument doc, ImportSettings settings, Func<string, Guid> resolve)
    {
        private readonly List<Vertex> _vertices = [];
        private readonly List<uint> _indices = [];
        private readonly List<MeshPart> _parts = [];
        private readonly List<TextureData> _images = [];
        private readonly Dictionary<int, int> _embedded = [];
        private readonly HashSet<int> _visited = [];
        private long _size;
        private JsonElement Root => doc.Root;

        public MeshData Build()
        {
            if (Root.TryGetProperty("scenes", out var scenes))
            {
                foreach (var node in scenes[Root.Int("scene")].Items("nodes"))
                    Visit(node.GetInt32(), Matrix4x4.Identity, 0);
            }
            else if (Root.TryGetProperty("nodes", out var nodes))
            {
                var children = nodes.EnumerateArray().SelectMany(n => n.Items("children")).Select(n => n.GetInt32()).ToHashSet();
                for (int i = 0; i < nodes.GetArrayLength(); i++)
                    if (!children.Contains(i)) Visit(i, Matrix4x4.Identity, 0);
                if (_visited.Count != nodes.GetArrayLength()) throw new InvalidDataException("Invalid node graph.");
            }
            else foreach (var mesh in Root.Items("meshes")) Mesh(mesh, Matrix4x4.Identity);
            return new([.. _vertices], [.. _indices], [.. _parts], [.. _images]);
        }

        private void Visit(int index, Matrix4x4 parent, int depth)
        {
            if (depth >= 128 || !_visited.Add(index) || _visited.Count > 65536)
                throw new InvalidDataException("Invalid glTF node hierarchy.");
            var node = Root.GetProperty("nodes")[index];
            if (node.TryGetProperty("skin", out _)) throw new InvalidDataException("Skinned meshes are unsupported.");
            var world = Local(node) * parent;
            if (node.TryGetProperty("mesh", out var mesh)) Mesh(Root.GetProperty("meshes")[mesh.GetInt32()], world);
            foreach (var child in node.Items("children")) Visit(child.GetInt32(), world, depth + 1);
        }

        private static Matrix4x4 Local(JsonElement node)
        {
            if (node.TryGetProperty("matrix", out _))
            {
                var m = node.Floats("matrix", 16);
                return new(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7],
                    m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
            }
            Quaternion rotation = Quaternion.Identity;
            if (node.TryGetProperty("rotation", out _))
            {
                var q = node.Floats("rotation", 4);
                rotation = new(q[0], q[1], q[2], q[3]);
            }
            return new Transform3(Vec("translation", default), rotation, Vec("scale", Vector3.One)).Matrix;

            Vector3 Vec(string name, Vector3 fallback) =>
                node.TryGetProperty(name, out _) ? new Vector3(node.Floats(name, 3)) : fallback;
        }

        private void Mesh(JsonElement mesh, Matrix4x4 world)
        {
            var normals = Matrix4x4.Transpose(Transform3.Inverse(world));
            bool mirrored = world.GetDeterminant() < 0;
            foreach (var primitive in mesh.Items("primitives"))
            {
                if (primitive.Int("mode", 4) != 4 || primitive.TryGetProperty("targets", out _) || _parts.Count >= 65536)
                    throw new InvalidDataException("Expected static triangle primitives.");
                var attributes = primitive.GetProperty("attributes");
                var positions = doc.Read(attributes.GetProperty("POSITION").GetInt32(), "VEC3", resolve);
                var normal = attributes.TryGetProperty("NORMAL", out var n) ? doc.Read(n.GetInt32(), "VEC3", resolve) : default;
                var uv = attributes.TryGetProperty("TEXCOORD_0", out var t) ? doc.Read(t.GetInt32(), "VEC2", resolve) : default;
                var indices = primitive.TryGetProperty("indices", out var a) ? doc.Read(a.GetInt32(), "SCALAR", resolve) : default;
                int count = indices.Count == 0 ? positions.Count : indices.Count;
                if (normal.Count != 0 && normal.Count != positions.Count || uv.Count != 0 && uv.Count != positions.Count ||
                    count % 3 != 0 || (_size += 32L * positions.Count + 4L * count + 96) > ProjectPaths.MaxFile)
                    throw new InvalidDataException("Invalid primitive size.");

                int start = _vertices.Count, first = _indices.Count;
                for (int i = 0; i < positions.Count; i++)
                    _vertices.Add(new(Vector3.Transform(positions.Vector(i), world),
                        normal.Count == 0 ? default : Vector3.TransformNormal(normal.Vector(i), normals),
                        uv.Count == 0 ? default : new(uv.Value(i, 0), uv.Value(i, 1))));
                for (int i = 0; i < count; i += 3)
                {
                    int x = Index(i), y = Index(i + 1), z = Index(i + 2);
                    if (mirrored) (z, y) = (y, z);
                    _indices.Add((uint)x);
                    _indices.Add((uint)y);
                    _indices.Add((uint)z);
                    if (normal.Count == 0)
                    {
                        var ab = _vertices[y].Position - _vertices[x].Position;
                        var ac = _vertices[z].Position - _vertices[x].Position;
                        var cross = Vector3.Cross(ab, ac);
                        Accumulate(x, cross);
                        Accumulate(y, cross);
                        Accumulate(z, cross);
                    }
                }
                for (int i = start; i < _vertices.Count; i++)
                {
                    var v = _vertices[i];
                    _vertices[i] = v with { Normal = v.Normal.LengthSquared() < 1e-16f ? Vector3.UnitY : Vector3.Normalize(v.Normal) };
                }
                _parts.Add(Part(primitive, first, count));

                int Index(int i)
                {
                    uint index = indices.Count == 0 ? (uint)i : indices.Index(i);
                    if (index >= positions.Count) throw new InvalidDataException("Out-of-range glTF index.");
                    return start + (int)index;
                }

                void Accumulate(int index, Vector3 value)
                {
                    var v = _vertices[index];
                    _vertices[index] = v with { Normal = v.Normal + value };
                }
            }
        }

        private MeshPart Part(JsonElement primitive, int first, int count)
        {
            var part = new MeshPart(first, count, Vector4.One);
            if (!primitive.TryGetProperty("material", out var m)) return part;
            var material = Root.GetProperty("materials")[m.GetInt32()];
            if (!material.TryGetProperty("pbrMetallicRoughness", out var pbr)) return part;
            if (pbr.TryGetProperty("baseColorFactor", out _)) part = part with { Tint = new(pbr.Floats("baseColorFactor", 4)) };
            if (!pbr.TryGetProperty("baseColorTexture", out var slot)) return part;
            if (slot.Int("texCoord") != 0) throw new InvalidDataException("Only TEXCOORD_0 is supported.");
            var texture = Root.GetProperty("textures")[slot.GetProperty("index").GetInt32()];
            if (texture.TryGetProperty("sampler", out var sampler))
                part = part with { Sampler = ReadSampler(Root.GetProperty("samplers")[sampler.GetInt32()]) };
            int key = texture.GetProperty("source").GetInt32();
            var image = Root.GetProperty("images")[key];
            if (doc.External(image) is { } path)
            {
                if (ProjectBuilder.KindOf(path) != AssetKind.Texture) throw new InvalidDataException("Expected a texture.");
                return part with { Texture = resolve(path) };
            }
            if (!_embedded.TryGetValue(key, out var index))
            {
                ReadOnlyMemory<byte> bytes = image.TryGetProperty("bufferView", out var view)
                    ? doc.View(view.GetInt32(), resolve, out _) : GltfDocument.DataUri(image);
                using var stream = MemoryMarshal.TryGetArray(bytes, out var segment)
                    ? new MemoryStream(segment.Array!, segment.Offset, segment.Count, false)
                    : new MemoryStream(bytes.ToArray(), false);
                var decoded = TextureImporter.Compile(stream, "baseColor", settings);
                if ((_size += decoded.Pixels.Length) > ProjectPaths.MaxFile || _images.Count >= 4096)
                    throw new InvalidDataException("Embedded images exceed model size limit.");
                _embedded.Add(key, index = _images.Count);
                _images.Add(decoded);
            }
            return part with { Embedded = index };
        }

        private static Sampling ReadSampler(JsonElement sampler)
        {
            int min = sampler.Int("minFilter", 9987), mag = sampler.Int("magFilter", 9729);
            if (min is not (9728 or 9729 or 9984 or 9985 or 9986 or 9987) || mag is not (9728 or 9729))
                throw new InvalidDataException("Invalid glTF sampler.");
            return new(Wrap("wrapS"), Wrap("wrapT"), mag == 9728, min is 9728 or 9984 or 9986,
                min is 9984 or 9985, min is 9728 or 9729);

            WrapMode Wrap(string name) => sampler.Int(name, 10497) switch
            {
                10497 => WrapMode.Repeat,
                33071 => WrapMode.Clamp,
                33648 => WrapMode.Mirror,
                _ => throw new InvalidDataException("Invalid glTF wrap mode."),
            };
        }
    }
}
