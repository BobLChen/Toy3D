using System.Numerics;
using System.Runtime.InteropServices;

namespace Toy3D.Assets;

public enum TextureFormat : byte { Auto, Rgba8, BC1, BC2, BC3, BC4, BC5, BC6H, BC7, Rgba16Float }
public enum TextureUsage : byte
{
    Auto, Color, Normal, Mask, Height, Occlusion, Roughness, Metallic, Opacity, TwoChannel, Linear, Hdr,
}

public readonly record struct TextureInfo(int Width, int Height, int Levels, bool Srgb, TextureFormat Format, TextureUsage Usage)
{
    public int Size => TextureData.ByteCount(Width, Height, Levels, Format);

    public int MipSize(int level)
    {
        if ((uint)level >= (uint)Levels) throw new ArgumentOutOfRangeException(nameof(level));
        return TextureData.LevelSize(Math.Max(1, Width >> level), Math.Max(1, Height >> level), Format);
    }

    internal void Write(BinaryWriter output)
    {
        output.Write((ushort)Width);
        output.Write((ushort)Height);
        output.Write((byte)Levels);
        output.Write(Srgb);
        output.Write((byte)Format);
        output.Write((byte)Usage);
    }

    internal static TextureInfo Read(BinaryReader input)
    {
        var info = new TextureInfo(input.ReadUInt16(), input.ReadUInt16(), input.ReadByte(), input.ReadBoolean(),
            (TextureFormat)input.ReadByte(), (TextureUsage)input.ReadByte());
        info.Validate();
        return info;
    }

    internal void Validate()
    {
        AssetFile.Check(Enum.IsDefined(Usage) && (!Srgb || Format is TextureFormat.Rgba8 or
            TextureFormat.BC1 or TextureFormat.BC2 or TextureFormat.BC3 or TextureFormat.BC7));
        _ = Size;
    }
}

/// <summary>Tightly packed texels or 4×4 blocks. Only requested mip fields need to be resident.</summary>
public sealed partial class TextureData
{
    private const int MipTag = 16;
    public TextureInfo Info { get; }
    public int Width => Info.Width;
    public int Height => Info.Height;
    public int Levels => Info.Levels;
    public bool Srgb => Info.Srgb;
    public TextureFormat Format => Info.Format;
    public TextureUsage Usage => Info.Usage;
    public byte[] Pixels { get; }

    public TextureData(int width, int height, int levels, bool srgb, byte[] pixels,
        TextureFormat format = TextureFormat.Rgba8, TextureUsage usage = TextureUsage.Auto)
        : this(new(width, height, levels, srgb, format, usage), pixels) { }

    public TextureData(TextureInfo info, byte[] pixels)
    {
        info.Validate();
        if (pixels.Length != info.Size) throw new InvalidDataException("Invalid texture payload size.");
        (Info, Pixels) = (info, pixels);
    }

    public static int LevelSize(int width, int height, TextureFormat format) => checked(format switch
    {
        TextureFormat.Rgba8 => width * height * 4,
        TextureFormat.Rgba16Float => width * height * 8,
        TextureFormat.BC1 or TextureFormat.BC4 => ((width + 3) / 4) * ((height + 3) / 4) * 8,
        TextureFormat.BC2 or TextureFormat.BC3 or TextureFormat.BC5 or TextureFormat.BC6H or TextureFormat.BC7 =>
            ((width + 3) / 4) * ((height + 3) / 4) * 16,
        _ => throw new InvalidDataException("Invalid texture format."),
    });

    public static int ByteCount(int width, int height, int levels, TextureFormat format = TextureFormat.Rgba8)
    {
        if (width is <= 0 or > 16384 || height is <= 0 or > 16384 ||
            levels < 1 || levels > 1 + BitOperations.Log2((uint)Math.Max(width, height)))
            throw new InvalidDataException("Invalid texture dimensions.");
        long size = 0;
        for (int i = 0; i < levels; i++)
        {
            if (format == TextureFormat.Rgba16Float && (long)width * height * 8 > ProjectPaths.MaxFile)
                throw new InvalidDataException("Texture is too large.");
            size += LevelSize(Math.Max(1, width >> i), Math.Max(1, height >> i), format);
        }
        return size <= ProjectPaths.MaxFile ? (int)size : throw new InvalidDataException("Texture is too large.");
    }

    public ReadOnlySpan<byte> Mip(int level)
    {
        int length = Info.MipSize(level);
        int offset = level == 0 ? 0 : ByteCount(Width, Height, level, Format);
        return Pixels.AsSpan(offset, length);
    }

    public byte[] Encode() => AssetFile.Encode(AssetKind.Texture, Write);
    public void Save(Stream output) => AssetFile.Write(output, AssetKind.Texture, Write);

    private void Write(AssetWriter fields)
    {
        fields.Field(1, Info.Write);
        for (int i = 0; i < Levels; i++)
            fields.Field((ushort)(MipTag + i), writer => writer.Write(Mip(i)));
    }

    public static TextureInfo Describe(AssetReader file)
    {
        var info = file.Read(1, TextureInfo.Read);
        Span<ushort> tags = stackalloc ushort[info.Levels + 1];
        tags[0] = 1;
        for (int i = 0; i < info.Levels; i++)
        {
            tags[i + 1] = (ushort)(MipTag + i);
            AssetFile.Check(file.Size(tags[i + 1]) == info.MipSize(i));
        }
        file.Expect(tags);
        return info;
    }

    public static TextureData Load(AssetReader file, int firstMip = 0, int? levels = null)
    {
        var header = Describe(file);
        if ((uint)firstMip >= (uint)header.Levels || levels is <= 0 || levels > header.Levels - firstMip)
            throw new ArgumentOutOfRangeException(nameof(firstMip));
        var info = header with { Width = Math.Max(1, header.Width >> firstMip), Height = Math.Max(1, header.Height >> firstMip),
            Levels = levels ?? header.Levels - firstMip };
        var bytes = GC.AllocateUninitializedArray<byte>(info.Size);
        int offset = 0;
        for (int i = 0; i < info.Levels; i++)
        {
            int n = info.MipSize(i);
            file.Read((ushort)(MipTag + firstMip + i), r =>
            {
                r.BaseStream.ReadExactly(bytes.AsSpan(offset, n));
                return true;
            });
            offset += n;
        }
        return new(info, bytes);
    }
}

public sealed partial class MeshData
{
    public byte[] Encode() => AssetFile.Encode(AssetKind.Model, Write);
    public void Save(Stream output) => AssetFile.Write(output, AssetKind.Model, Write);

    private static void WriteMesh(AssetWriter fields, ReadOnlySpan<Vertex> vertices, uint[] indices, MeshPart[] parts)
    {
        fields.Bytes(1, MemoryMarshal.AsBytes(vertices));
        bool small = vertices.Length <= 65536;
        fields.Field(2, writer =>
        {
            writer.Write(small);
            if (small)
            {
                Span<ushort> block = stackalloc ushort[1024];
                for (int i = 0; i < indices.Length; i += block.Length)
                {
                    var span = block[..Math.Min(block.Length, indices.Length - i)];
                    for (int j = 0; j < span.Length; j++) span[j] = checked((ushort)indices[i + j]);
                    writer.Write(MemoryMarshal.AsBytes(span));
                }
            }
            else writer.Write(MemoryMarshal.AsBytes(indices.AsSpan()));
        });
        fields.Field(3, w =>
        {
            w.Write7BitEncodedInt(parts.Length);
            foreach (var part in parts)
            {
                w.Write7BitEncodedInt(part.IndexCount);
                w.Write(part.Tint.X);
                w.Write(part.Tint.Y);
                w.Write(part.Tint.Z);
                w.Write(part.Tint.W);
                w.WriteGuid(part.Texture);
                w.Write7BitEncodedInt(part.Embedded + 1);
                var s = part.Sampler;
                w.Write((byte)((int)s.U | (int)s.V << 2 | (s.Nearest ? 16 : 0) |
                    (s.NearestMin ? 32 : 0) | (s.NearestMip ? 64 : 0) | (s.DisableMips ? 128 : 0)));
            }
        });
    }

    private void Write(AssetWriter fields)
    {
        WriteMesh(fields, Vertices, Indices, Parts);
        if (Images.Length == 0) return;
        fields.Field(4, w =>
        {
            w.Write7BitEncodedInt(Images.Length);
            foreach (var image in Images)
            {
                image.Info.Write(w);
                w.Write(image.Pixels);
            }
        });
    }

    public static MeshData Load(AssetReader file)
    {
        file.Expect(1, 2, 3, 4);
        int stride = Marshal.SizeOf<Vertex>();
        AssetFile.Check(file.Size(1) % stride == 0 && file.Size(1) > 0);
        var vertices = file.Read(1, reader =>
        {
            var array = GC.AllocateUninitializedArray<Vertex>(file.Size(1) / stride);
            reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(array.AsSpan()));
            return array;
        });
        var indices = file.Read(2, r =>
        {
            bool small = r.ReadBoolean();
            int bytes = file.Size(2) - 1, step = small ? 2 : 4;
            AssetFile.Check(bytes % step == 0 && file.Size(1) + bytes / step * 4L <= ProjectPaths.MaxFile);
            var array = GC.AllocateUninitializedArray<uint>(bytes / step);
            if (small)
            {
                Span<ushort> block = stackalloc ushort[1024];
                for (int i = 0; i < array.Length; i += block.Length)
                {
                    var span = block[..Math.Min(block.Length, array.Length - i)];
                    r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(span));
                    for (int j = 0; j < span.Length; j++) array[i + j] = span[j];
                }
            }
            else r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(array.AsSpan()));
            return array;
        });
        var parts = file.Read(3, r =>
        {
            var array = new MeshPart[r.Count(65536, 35)];
            int first = 0;
            for (int i = 0; i < array.Length; i++)
            {
                int count = r.Read7BitEncodedInt();
                var color = new Vector4(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                Guid texture = r.ReadGuid();
                int image = checked(r.Read7BitEncodedInt() - 1);
                int bits = r.ReadByte();
                array[i] = new(first, count, color, texture, image, new((WrapMode)(bits & 3), (WrapMode)((bits >> 2) & 3),
                    (bits & 16) != 0, (bits & 32) != 0, (bits & 64) != 0, (bits & 128) != 0));
                first = checked(first + count);
            }
            return array;
        });
        TextureData[] images = !file.Has(4) ? [] : file.Read(4, r =>
        {
            var array = new TextureData[r.Count(4096, 8)];
            for (int i = 0; i < array.Length; i++)
            {
                var info = TextureInfo.Read(r);
                AssetFile.Check(info.Size <= r.BaseStream.Length - r.BaseStream.Position);
                array[i] = new(info, r.ReadBytes(info.Size));
            }
            return array;
        });
        return new(vertices, indices, parts, images);
    }
}
