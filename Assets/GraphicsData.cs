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
public sealed partial class MeshData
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
        Bounds = new Bounds[Parts.Length];
        Validate(vertices, indices, Parts, Images.Length, Bounds);
    }

    private static void Validate(ReadOnlySpan<Vertex> vertices, uint[] indices, MeshPart[] parts, int imageCount, Bounds[]? bounds)
    {
        foreach (var v in vertices)
            if (!float.IsFinite(v.Position.LengthSquared() + v.Normal.LengthSquared() + v.UV.LengthSquared()))
                throw new InvalidDataException("Invalid vertex.");
        int cursor = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            if (p.FirstIndex != cursor || p.IndexCount <= 0 || p.IndexCount % 3 != 0 ||
                p.IndexCount > indices.Length - cursor || p.Embedded < -1 || p.Embedded >= imageCount ||
                !Enum.IsDefined(p.Sampler.U) || !Enum.IsDefined(p.Sampler.V) || !float.IsFinite(p.Tint.LengthSquared()))
                throw new InvalidDataException("Invalid mesh part.");
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            for (; cursor < p.FirstIndex + p.IndexCount; cursor++)
            {
                uint index = indices[cursor];
                if (index >= vertices.Length) throw new InvalidDataException("Index outside mesh.");
                if (bounds == null) continue;
                var position = vertices[(int)index].Position;
                min = Vector3.Min(min, position);
                max = Vector3.Max(max, position);
            }
            if (bounds != null) bounds[i] = new(min, max);
        }
        if (cursor != indices.Length) throw new InvalidDataException("Unassigned indices.");
    }

    public static (MeshData, long) Decode(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith("T3DA"u8))
        {
            using var input = new MemoryStream(bytes, false);
            var data = Load(AssetFile.Open(input, AssetKind.Model));
            return (data, data.Size);
        }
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

public sealed partial class TextureData
{
    // T3DT v1 remains readable both by itself and inside older glTF assets.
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
        if (bytes.AsSpan().StartsWith("T3DA"u8))
        {
            var data = Load(AssetFile.Open(stream, AssetKind.Texture));
            return (data, data.Pixels.Length);
        }
        using var reader = new BinaryReader(stream);
        var texture = Read(reader);
        if (stream.Position != stream.Length) throw new InvalidDataException("Trailing texture bytes.");
        return (texture, texture.Pixels.Length);
    }
}
