using System.Numerics;
using System.Runtime.InteropServices;
using Toy3D.Core.Geometry;

namespace Toy3D.Assets;

[StructLayout(LayoutKind.Sequential)]
public readonly record struct Vertex(Vector3 Position, Vector3 Normal, Vector2 UV);

public enum WrapMode { Repeat, Clamp, Mirror }
public readonly record struct Sampling(WrapMode U, WrapMode V, bool Nearest = false, bool NearestMin = false,
    bool NearestMip = false, bool DisableMips = false);

public readonly record struct MeshPart(int FirstIndex, int IndexCount, Vector4 Tint, Guid Texture = default,
    int Embedded = -1, Sampling Sampler = default);

/// <summary>One indexed triangle list. All parts share vertex and index buffers.</summary>
public sealed class MeshData
{
    public Vertex[] Vertices { get; }
    public uint[] Indices { get; }
    public MeshPart[] Parts { get; }
    public TextureData[] Images { get; }
    public Bounds[] Bounds { get; }
    public long Size => Vertices.LongLength * Marshal.SizeOf<Vertex>() + Indices.LongLength * sizeof(uint) +
        Parts.LongLength * 96 + Images.Sum(i => (long)i.Pixels.Length);

    public MeshData(Vertex[] vertices, uint[] indices, MeshPart[]? parts = null, TextureData[]? images = null)
    {
        Vertices = vertices;
        Indices = indices;
        Parts = parts ?? [new(0, indices.Length, Vector4.One)];
        Images = images ?? [];
        if (Vertices.Length == 0 || Parts.Length is 0 or > 65536 || Images.Length > 4096 || Size > ProjectPaths.MaxFile)
            throw new InvalidDataException("Invalid mesh size.");
        foreach (var v in vertices)
            if (!float.IsFinite(v.Position.LengthSquared() + v.Normal.LengthSquared() + v.UV.LengthSquared()))
                throw new InvalidDataException("Invalid vertex.");
        Bounds = new Bounds[Parts.Length];
        int cursor = 0;
        for (int i = 0; i < Parts.Length; i++)
        {
            var p = Parts[i];
            if (p.FirstIndex != cursor || p.IndexCount <= 0 || p.IndexCount % 3 != 0 ||
                p.IndexCount > indices.Length - cursor || p.Embedded < -1 || p.Embedded >= Images.Length ||
                !Enum.IsDefined(p.Sampler.U) || !Enum.IsDefined(p.Sampler.V) || !float.IsFinite(p.Tint.LengthSquared()))
                throw new InvalidDataException("Invalid mesh part.");
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            for (; cursor < p.FirstIndex + p.IndexCount; cursor++)
            {
                uint index = indices[cursor];
                if (index >= vertices.Length) throw new InvalidDataException("Index outside mesh.");
                var position = vertices[index].Position;
                min = Vector3.Min(min, position);
                max = Vector3.Max(max, position);
            }
            Bounds[i] = new(min, max);
        }
        if (cursor != indices.Length) throw new InvalidDataException("Unassigned indices.");
    }

    public byte[] Encode()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("T3DM"u8);
        writer.Write(1);
        writer.Write(Vertices.Length);
        writer.Write(MemoryMarshal.AsBytes(Vertices.AsSpan()));
        writer.Write(Indices.Length);
        writer.Write(MemoryMarshal.AsBytes(Indices.AsSpan()));
        writer.Write(Parts.Length);
        foreach (var p in Parts)
        {
            writer.Write(p.FirstIndex);
            writer.Write(p.IndexCount);
            writer.Write(p.Tint.X);
            writer.Write(p.Tint.Y);
            writer.Write(p.Tint.Z);
            writer.Write(p.Tint.W);
            writer.Write(p.Texture.ToByteArray());
            writer.Write(p.Embedded);
            writer.Write((int)p.Sampler.U);
            writer.Write((int)p.Sampler.V);
            writer.Write(p.Sampler.Nearest);
            writer.Write(p.Sampler.NearestMin);
            writer.Write(p.Sampler.NearestMip);
            writer.Write(p.Sampler.DisableMips);
        }
        writer.Write(Images.Length);
        foreach (var image in Images) image.Write(writer);
        return stream.ToArray();
    }

    public static (MeshData, long) Decode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, false);
        using var reader = new BinaryReader(stream);
        if (!reader.ReadBytes(4).AsSpan().SequenceEqual("T3DM"u8) || reader.ReadInt32() != 1)
            throw new InvalidDataException("Unsupported mesh.");
        var vertices = ArrayOf<Vertex>();
        var indices = ArrayOf<uint>();
        int count = reader.ReadInt32();
        if (count is < 1 or > 65536) throw new InvalidDataException("Invalid mesh part count.");
        var parts = new MeshPart[count];
        for (int i = 0; i < count; i++)
            parts[i] = new(reader.ReadInt32(), reader.ReadInt32(),
                new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                new Guid(reader.ReadBytes(16)), reader.ReadInt32(),
                new((WrapMode)reader.ReadInt32(), (WrapMode)reader.ReadInt32(), reader.ReadBoolean(),
                    reader.ReadBoolean(), reader.ReadBoolean(), reader.ReadBoolean()));
        int imageCount = reader.ReadInt32();
        if (imageCount is < 0 or > 4096) throw new InvalidDataException("Invalid image count.");
        var images = new TextureData[imageCount];
        for (int i = 0; i < images.Length; i++) images[i] = TextureData.Read(reader);
        if (stream.Position != stream.Length) throw new InvalidDataException("Trailing mesh bytes.");
        var mesh = new MeshData(vertices, indices, parts, images);
        return (mesh, mesh.Size);

        T[] ArrayOf<T>() where T : unmanaged
        {
            int length = reader.ReadInt32();
            if (length < 0 || length > (stream.Length - stream.Position) / Marshal.SizeOf<T>())
                throw new InvalidDataException("Invalid array length.");
            var array = new T[length];
            stream.ReadExactly(MemoryMarshal.AsBytes(array.AsSpan()));
            return array;
        }
    }
}

/// <summary>RGBA8 mip levels, largest first, tightly packed.</summary>
public sealed class TextureData
{
    public int Width { get; }
    public int Height { get; }
    public int Levels { get; }
    public bool Srgb { get; }
    public byte[] Pixels { get; }

    public TextureData(int width, int height, int levels, bool srgb, byte[] pixels)
    {
        if (pixels.Length != ByteCount(width, height, levels)) throw new InvalidDataException("Invalid pixel count.");
        (Width, Height, Levels, Srgb, Pixels) = (width, height, levels, srgb, pixels);
    }

    public static int ByteCount(int width, int height, int levels)
    {
        if (width is <= 0 or > 16384 || height is <= 0 or > 16384 ||
            levels < 1 || levels > 1 + BitOperations.Log2((uint)Math.Max(width, height)))
            throw new InvalidDataException("Invalid texture dimensions.");
        long bytes = 0;
        for (int i = 0; i < levels; i++) bytes += 4L * Math.Max(1, width >> i) * Math.Max(1, height >> i);
        return bytes <= ProjectPaths.MaxFile ? (int)bytes : throw new InvalidDataException("Texture is too large.");
    }

    public byte[] Encode()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        Write(writer);
        return stream.ToArray();
    }

    internal void Write(BinaryWriter writer)
    {
        writer.Write("T3DT"u8);
        writer.Write(1);
        writer.Write(Width);
        writer.Write(Height);
        writer.Write(Levels);
        writer.Write(Srgb);
        writer.Write(Pixels);
    }

    internal static TextureData Read(BinaryReader reader)
    {
        if (!reader.ReadBytes(4).AsSpan().SequenceEqual("T3DT"u8) || reader.ReadInt32() != 1)
            throw new InvalidDataException("Unsupported texture.");
        int width = reader.ReadInt32(), height = reader.ReadInt32(), levels = reader.ReadInt32();
        bool srgb = reader.ReadBoolean();
        int count = ByteCount(width, height, levels);
        if (count > reader.BaseStream.Length - reader.BaseStream.Position) throw new InvalidDataException("Truncated image.");
        return new(width, height, levels, srgb, reader.ReadBytes(count));
    }

    public static (TextureData, long) Decode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, false);
        using var reader = new BinaryReader(stream);
        var texture = Read(reader);
        if (stream.Position != stream.Length) throw new InvalidDataException("Trailing texture bytes.");
        return (texture, texture.Pixels.Length);
    }
}
