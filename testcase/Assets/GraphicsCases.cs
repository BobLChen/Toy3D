using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using SkiaSharp;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using static Tests;

internal static class GraphicsCases
{
    public static void Texture()
    {
        foreach ((int w, int h) in new[] { (1, 1), (7, 1), (1, 5), (4, 4), (9, 13), (512, 127) })
        foreach (var format in new[] { SKEncodedImageFormat.Png, SKEncodedImageFormat.Jpeg })
        foreach (bool srgb in new[] { true, false })
        foreach (bool mips in new[] { true, false })
        {
            var image = TextureImporter.Decode(Pattern(w, h, format), new(Guid.NewGuid(), srgb, mips));
            int levels = mips ? 1 + BitOperations.Log2((uint)Math.Max(w, h)) : 1;
            Check(image.Srgb == srgb && image.Width == w && image.Height == h && image.Levels == levels);
            Check(image.Pixels.Length == Enumerable.Range(0, levels).Sum(i => Math.Max(1, w >> i) * Math.Max(1, h >> i) * 4));
            var bytes = image.Encode();
            Check(TextureData.Decode(bytes).Item1.Pixels.SequenceEqual(image.Pixels));
            Reject<InvalidDataException>(() => TextureData.Decode(bytes[..^1]));
        }
        var test = Pattern(3, 1);
        var linear = TextureImporter.Decode(test, new(Guid.Empty, false));
        var gamma = TextureImporter.Decode(test, new(Guid.Empty));
        Check(linear.Pixels[^4] == 85 && gamma.Pixels[^4] is >= 155 and <= 157);
        Reject<InvalidDataException>(() => TextureData.ByteCount(0, 1, 1));
        Reject<InvalidDataException>(() => TextureData.ByteCount(16384, 16384, 1));
        Reject<InvalidDataException>(() => TextureData.ByteCount(1, 1, 2));
        Reject<InvalidDataException>(() => TextureImporter.Decode([0, 1, 2], new(Guid.Empty)));
    }

    public static void Models()
    {
        using var temp = new TestDirectory();
        var paths = ProjectPaths.Create(temp.Root, "Model test");
        var builder = new ProjectBuilder(paths);
        var image = Pattern(4, 4);
        File.WriteAllBytes(Path.Combine(paths.Sources, "test image.png"), image);
        var vertices = new float[] { 0, 0, 0, 0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1 };
        var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(vertices.AsSpan()).ToArray();
        File.WriteAllBytes(Path.Combine(paths.Sources, "tri.bin"), bytes);
        var file = Path.Combine(paths.Sources, "tri.gltf");
        var glb = Path.Combine(paths.Sources, "test.glb");
        foreach (int width in new[] { 1, 2, 4 })
        {
            using var data = new MemoryStream();
            data.Write(bytes);
            foreach (int index in new[] { 0, 1, 2 }) data.Write(BitConverter.GetBytes(index), 0, width);
            var binary = data.ToArray();
            var root = JsonNode.Parse("""
            {
                "asset":{"version":"2.0"},
                "buffers":[{"uri":"tri.bin","byteLength":60}],
                "bufferViews":[{"buffer":0,"byteLength":60,"byteStride":20},{"buffer":0,"byteOffset":60}],
                "accessors":[
                    {"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},
                    {"bufferView":0,"componentType":5126,"count":3,"byteOffset":12,"type":"VEC2"},
                    {"bufferView":1,"count":3,"type":"SCALAR"}],
                "meshes":[{"primitives":[
                    {"attributes":{"POSITION":0,"TEXCOORD_0":1},"indices":2,"material":0},
                    {"attributes":{"POSITION":0}}]}],
                "nodes":[{"translation":[0,2,0],"children":[1]},{"mesh":0,"scale":[2,1,1]}],
                "scenes":[{"nodes":[0]}],
                "images":[{"uri":"test%20image.png"}],
                "samplers":[{"wrapS":33071,"wrapT":33648,"magFilter":9728}],
                "textures":[{"source":0,"sampler":0}],
                "materials":[{"pbrMetallicRoughness":{"baseColorFactor":[0.5,0.4,0.3,1],"baseColorTexture":{"index":0}}}]
            }
            """)!;
            root["accessors"]![2]!["componentType"] = width switch { 1 => 5121, 2 => 5123, _ => 5125 };
            root["bufferViews"]![1]!["byteLength"] = width * 3;
            var buffer = root["buffers"]![0]!;
            buffer["byteLength"] = binary.Length;
            File.WriteAllBytes(Path.Combine(paths.Sources, "tri.bin"), binary);
            File.WriteAllText(file, root.ToJsonString());
            buffer.AsObject().Remove("uri");
            root["images"]![0]!["uri"] = "data:image/png;base64," + Convert.ToBase64String(image);
            WriteGlb(glb, root, binary);
            var catalog = builder.Build().Catalog;
            Check(builder.Build().Reused == 4);
            using var assets = new AssetManager(paths, 0);
            Check(catalog["tri.gltf"].Dependencies.Length == 2 && catalog["test.glb"].Dependencies.Length == 0);
            using var first = assets.Acquire(catalog["tri.gltf"].Id, MeshData.Decode);
            using var second = assets.Acquire(catalog["test.glb"].Id, MeshData.Decode);
            var model = first.Value;
            Check(model.Vertices.SequenceEqual(second.Value.Vertices));
            Check(model.Indices.SequenceEqual(new uint[] { 0, 1, 2, 3, 4, 5 }));
            Check(model.Vertices[1] == new Vertex(new(2, 2, 0), Vector3.UnitZ, Vector2.UnitX));
            Check(model.Bounds[0].Min == new Vector3(0, 2, 0) && model.Bounds[0].Max == new Vector3(2, 3, 0));
            Check(model.Parts[0].Tint == new Vector4(0.5f, 0.4f, 0.3f, 1));
            Check(model.Parts[0].Sampler is { Nearest: true, U: WrapMode.Clamp, V: WrapMode.Mirror });
            Check(model.Parts[0].Texture == catalog["test image.png"].Id && model.Images.Length == 0);
            Check(second.Value.Parts[0].Embedded == 0 && second.Value.Images[0].Levels == 3);
            string originalImage = Path.Combine(paths.Sources, "test image.png");
            File.Delete(originalImage);
            Check(builder.Build().Catalog["test image.png"].Id == model.Parts[0].Texture);
            File.WriteAllBytes(originalImage, image);
            Check(model.Parts[1].FirstIndex == 3 && model.Parts[1].IndexCount == 3);
            var encoded = model.Encode();
            Reject<InvalidDataException>(() => MeshData.Decode([.. encoded, 1]));
            Reject<InvalidDataException>(() => new MeshData(model.Vertices, [0, 1, uint.MaxValue]));
            buffer["uri"] = "data:application/octet-stream;base64," + Convert.ToBase64String(binary);
            var importer = new GltfImporter();
            var good = root.ToJsonString();
            Check(Import(good).Images.Length == 1);
            foreach (string invalid in new[] { "../missing.bin", "https://invalid/", "C:/file", "%2fshare" })
            {
                buffer["uri"] = invalid;
                Reject<InvalidDataException>(() => Import(root.ToJsonString()));
            }
            Reject<InvalidDataException>(() => Import(good.Replace("\"count\":3", "\"count\":2147483647")));
            Reject<InvalidDataException>(() => Import(good.Replace("\"children\":[1]", "\"children\":[0]")));
            Reject<InvalidDataException>(() => Import(good.Replace("\"byteStride\":20", "\"byteStride\":4")));
            var old = File.ReadAllBytes(paths.Manifest);
            Reject<InvalidDataException>(() => builder.Build());
            Check(File.ReadAllBytes(paths.Manifest).SequenceEqual(old));

            MeshData Import(string json)
            {
                File.WriteAllText(file, json);
                return MeshData.Decode(importer.Import(file, new(Guid.NewGuid()),
                    _ => throw new InvalidDataException("External file."))).Item1;
            }
        }
    }

    private static byte[] Pattern(int w, int h, SKEncodedImageFormat format = SKEncodedImageFormat.Png)
    {
        using var bmp = new SKBitmap(w, h);
        bmp.Erase(SKColors.Black);
        bmp.SetPixel(w - 1, h - 1, SKColors.Red);
        using var data = bmp.Encode(format, 100);
        return data.ToArray();
    }

    private static void WriteGlb(string file, JsonNode root, byte[] data)
    {
        using var output = File.Create(file);
        using var writer = new BinaryWriter(output);
        writer.Write(0x46546C67);
        writer.Write(2);
        writer.Write(0);
        Chunk(JsonSerializer.SerializeToUtf8Bytes(root), 0x4E4F534A, 32);
        Chunk(data, 0x004E4942, 0);
        output.Position = 8;
        writer.Write((int)output.Length);

        void Chunk(byte[] bytes, int type, byte padding)
        {
            writer.Write((bytes.Length + 3) & ~3);
            writer.Write(type);
            writer.Write(bytes);
            while (output.Position % 4 != 0) writer.Write(padding);
        }
    }
}
