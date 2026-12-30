using System.Numerics;
using System.Security.Cryptography;
using SkiaSharp;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using static Tests;

internal static class ArchiveCases
{
    public static void Format()
    {
        var random = new Random(687);
        foreach (int length in new[] { 0, 1, 7, 511, AssetFile.BlockSize - 1, AssetFile.BlockSize,
            AssetFile.BlockSize + 1, 2 * AssetFile.BlockSize, 3 * AssetFile.BlockSize + 513 })
        foreach (bool noise in new[] { true, false })
        {
            var bytes = new byte[length];
            if (noise) random.NextBytes(bytes);
            using var stream = new MemoryStream();
            stream.Write("prefix"u8);
            AssetFile.Write(stream, AssetKind.Binary, w =>
            {
                w.Field(1, f => f.Write(bytes));
                w.Field(37, f => f.Write("future data"), required: false);
            }, 5);
            long size = stream.Position - 6;
            stream.Write("other file"u8);
            stream.Position = 6;
            var reader = AssetFile.Open(stream, AssetKind.Binary, size);
            reader.Expect(1);
            Check(reader.MinorVersion == 5 && reader.Size(1) == length && reader.Bytes(1).AsSpan().SequenceEqual(bytes));
            Check(reader.Read(37, f => f.Text()) == "future data");
            Reject<InvalidDataException>(() => reader.Expect(37));
            Reject<InvalidDataException>(() => reader.Bytes(2));
            if (length > 0) Reject<InvalidDataException>(() => reader.Read(1, _ => 0));
        }
        var blob = AssetFile.Encode(AssetKind.Binary, w => w.Field(1, f => f.Write(new byte[1024])));
        void Load(byte[] b)
        {
            using var input = new MemoryStream(b, false);
            _ = AssetFile.Open(input, AssetKind.Binary).Bytes(1);
        }
        for (int i = 0; i < blob.Length; i++) Reject<InvalidDataException>(() => Load(blob[..i]));
        foreach (int i in new[] { 0, 4, 6, 8, 12, 14, 16, 20, 24, 28, 32 })
        {
            var copy = blob.ToArray();
            copy[i] ^= 0x80;
            Reject<InvalidDataException>(() => Load(copy));
        }
        Reject<InvalidDataException>(() => AssetFile.Encode(AssetKind.Binary, w =>
        {
            w.Field(1, _ => { });
            w.Field(1, _ => { });
        }));
        using var old = new MemoryStream();
        using var binary = new BinaryWriter(old);
        binary.Write("T3DT"u8);
        foreach (var n in new[] { 1, 1, 1, 1 }) binary.Write(n);
        binary.Write(false);
        binary.Write(0x12345678);
        var texture = TextureData.Decode(old.ToArray()).Item1;
        Check(texture.Format == TextureFormat.Rgba8 && texture.Pixels[0] == 0x78);
        old.SetLength(0);
        binary.Write("T3DM"u8);
        binary.Write(1);
        binary.Write(3);
        binary.Write(new byte[3 * 32]);
        foreach (var n in new[] { 3, 0, 1, 2, 1, 0, 3 }) binary.Write(n);
        binary.Write(new byte[32]);
        binary.Write(-1);
        binary.Write(new byte[16]);
        Check(MeshData.Decode(old.ToArray()).Item1.Indices[2] == 2);
    }

    public static byte[] Pattern(int width, int height, byte alpha = 255)
    {
        using var bitmap = new SKBitmap(width, height);
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++) bitmap.SetPixel(x, y, new SKColor(200, 98, 31, alpha));
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    public static void Textures()
    {
        foreach (var (name, format) in new (string, TextureFormat)[]
        {
            ("Albedo", TextureFormat.BC1), ("Normal", TextureFormat.BC5), ("AO", TextureFormat.BC4),
            ("Bump", TextureFormat.BC4), ("Height", TextureFormat.BC4), ("Mask", TextureFormat.BC4),
            ("Roughness", TextureFormat.BC4), ("Metallic", TextureFormat.BC4), ("Opacity", TextureFormat.BC4),
            ("Flow", TextureFormat.BC5), ("ORM", TextureFormat.BC7), ("Transparent", TextureFormat.BC7),
        })
        foreach (var (w, h) in new[] { (1, 1), (3, 5), (4, 4), (7, 1), (5, 19), (130, 63) })
        {
            byte alpha = (byte)(name is "Transparent" or "Opacity" ? 87 : 255);
            using var input = new MemoryStream(Pattern(w, h, alpha));
            var result = TextureImporter.Compile(input, "Wood_" + name + ".png", new(Guid.NewGuid()));
            Check(result.Format == format && result.Srgb == (name is "Transparent" or "Albedo"), name);
            var expanded = BlockCompression.Expand(result);
            var bytes = result.Encode();
            var restored = TextureData.Decode(bytes).Item1;
            Check(restored.Info == result.Info && restored.Pixels.SequenceEqual(result.Pixels));
            for (int level = 0; level < result.Levels; level++)
            {
                int width = Math.Max(1, w >> level), height = Math.Max(1, h >> level);
                int expected = ((width + 3) / 4) * ((height + 3) / 4) * (format is TextureFormat.BC1 or TextureFormat.BC4 ? 8 : 16);
                Check(result.Mip(level).Length == expected);
                var cpu = expanded.Mip(level);
                if (name == "Normal" && level != 0) continue;
                int red = name == "Opacity" ? alpha : 200;
                Check(Math.Abs(cpu[0] - red) <= 12 && Math.Abs(cpu[^4] - red) <= 12, $"{name} {w}×{h} red {cpu[0]}");
                if (format != TextureFormat.BC4) Check(Math.Abs(cpu[1] - 98) < 12);
                if (name == "Transparent") Check(Math.Abs(cpu[3] - alpha) <= 7);
            }
        }
        foreach (var format in new[] { TextureFormat.BC2, TextureFormat.BC3, TextureFormat.Rgba8 })
        {
            using var stream = new MemoryStream(Pattern(5, 3, 171));
            var image = TextureImporter.Compile(stream, "a.png", new(Guid.NewGuid(), GenerateMips: false, Format: format));
            Check(image.Format == format && image.Levels == 1 && Math.Abs(BlockCompression.Expand(image).Pixels[3] - 171) < 12);
        }
        using var hdr = new MemoryStream();
        hdr.Write("#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y 2 +X 2\n"u8);
        for (int i = 0; i < 4; i++) hdr.Write([128, 64, 32, 130]);
        hdr.Position = 0;
        var sky = TextureImporter.Compile(hdr, "sky.hdr", new(Guid.NewGuid()));
        Check(sky.Format == TextureFormat.BC6H && sky.Levels == 2 && !sky.Srgb);
        var fp = BlockCompression.Expand(sky);
        for (int i = 0; i < fp.Pixels.Length; i += 8)
            Check(Math.Abs((float)BitConverter.ToHalf(fp.Pixels, i) - 2f) < 0.1f);
        using var rle = new MemoryStream();
        rle.Write("#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y 8 +X 8\n"u8);
        for (int i = 0; i < 8; i++)
        {
            rle.Write([2, 2, 0, 8, 136, 128, 136, 64, 136, 32, 136, (byte)(i < 4 ? 129 : 130)]);
        }
        rle.Position = 0;
        var rows = BlockCompression.Expand(TextureImporter.Compile(rle, "rows.hdr", new(Guid.NewGuid())));
        for (int i = 0; i < 64; ++i)
            Check(Math.Abs((float)BitConverter.ToHalf(rows.Pixels, 8 * i) - (i < 32 ? 1f : 2f)) < 0.1f);
        rle.SetLength(rle.Length - 1);
        rle.Position = 0;
        Reject<InvalidDataException>(() => TextureImporter.Compile(rle, "short.hdr", new(Guid.NewGuid())));
    }

    private sealed class Store(byte[] bytes) : IAssetStore
    {
        public long Read;
        public Stream OpenRead(AssetRecord record) => new Probe(this, bytes);
        private sealed class Probe(Store owner, byte[] bytes) : MemoryStream(bytes, false)
        {
            public override int Read(Span<byte> buffer)
            {
                int got = base.Read(buffer);
                owner.Read += got;
                return got;
            }
        }
    }

    public static void Vfs()
    {
        var info = new TextureInfo(2048, 1024, 12, true, TextureFormat.BC1, TextureUsage.Color);
        var pixels = new byte[info.Size];
        new Random(24).NextBytes(pixels);
        var texture = new TextureData(info, pixels);
        var bytes = texture.Encode();
        var store = new Store(bytes);
        string digest = Convert.ToHexString(SHA256.HashData(bytes));
        var id = Guid.NewGuid();
        var catalog = new AssetCatalog(new(1, [new(id, "test.texture", AssetKind.Texture, digest, digest,
            bytes.Length, [], AssetStorage.Imported)]));
        using var assets = new AssetManager(catalog, store, 0);
        Check(assets.DescribeTexture(id) == info && store.Read < 512);
        store.Read = 0;
        long start = GC.GetAllocatedBytesForCurrentThread();
        using (var tail = assets.AcquireTexture(id, 8, 1))
        {
            Check(tail.Value.Width == 8 && tail.Value.Height == 4 && tail.Value.Levels == 1);
            Check(tail.Value.Pixels.AsSpan().SequenceEqual(texture.Mip(8)));
            Check(assets.ResidentBytes == 16 && store.Read < 512);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Console.WriteLine($"[Import] {info.Size} B BC1 · {bytes.Length} B file · mip 8 reads {store.Read} B, 16 B resident, {allocated} B allocated");
        Check(assets.ResidentBytes == 0 && allocated < 128 * 1024);
        using (var full = assets.AcquireTexture(id)) Check(full.Value.Pixels.SequenceEqual(pixels));
        Check(assets.ResidentBytes == 0);
        bytes[^1] ^= 0xFF;
        using (var first = assets.AcquireTexture(id, 0, 1)) Check(first.Value.Levels == 1);
        Reject<InvalidDataException>(() => assets.AcquireTexture(id));
    }
}
