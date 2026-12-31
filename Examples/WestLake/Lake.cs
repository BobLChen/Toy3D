using System.IO.Compression;
using System.Security.Cryptography;

namespace WestLake;

// Stored palette indices are also used by the Vulkan material table.
internal enum Tile : byte
{
    Air, Water, Grass, Earth, Rock, Slate, Sand, Leaves, Pine, Peach,
    Willow, Trunk, Wood, Path, Granite, Ivory, Roof, Red, Gold, Lantern,
    Road, Window, Brick, Plaster, Lotus, Flower, Reed, Clay, DarkWood, Copper,
    Bedrock, Snow, Pebble, Moss, Cloud,
}

internal sealed class Lake
{
    public const int Width = 711, Depth = 684, Height = 144, Sea = 14;
    public const int Plane = Width * Depth;
    public readonly byte[] Blocks = new byte[Plane * Height];
    public static bool Contains(int x, int y, int z) => (uint)x < Width && (uint)y < Height && (uint)z < Depth;
    public static int Index(int x, int y, int z) => x + Width * z + Plane * y;
    public Tile Get(int x, int y, int z) => Contains(x, y, z) ? (Tile)Blocks[Index(x, y, z)] : Tile.Air;
    public static bool Solid(Tile tile) => tile is not (Tile.Air or Tile.Water or Tile.Flower or Tile.Reed or Tile.Lotus);
    public int Surface(int x, int z)
    {
        for (int y = Height - 1; y >= 0; --y)
            if (Solid(Get(x, y, z))) return y;
        return -1;
    }

    public void Write(string path)
    {
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        output.Write("T3DLAKE1"u8);
        output.Write(SHA256.HashData(Blocks));
        using var encoder = new BrotliStream(output, CompressionLevel.Optimal);
        encoder.Write(Blocks);
    }

    public static Lake Read(string path)
    {
        using var input = File.OpenRead(path);
        Span<byte> header = stackalloc byte[40];
        input.ReadExactly(header);
        if (!header[..8].SequenceEqual("T3DLAKE1"u8) || input.Length > Plane * Height)
            throw new InvalidDataException("Unexpected lake format.");
        using var decoder = new BrotliStream(input, CompressionMode.Decompress);
        var lake = new Lake();
        decoder.ReadExactly(lake.Blocks);
        if (decoder.ReadByte() != -1 || !header[8..].SequenceEqual(SHA256.HashData(lake.Blocks)) ||
            lake.Blocks.AsSpan().ContainsAnyExceptInRange((byte)0, (byte)Tile.Cloud))
            throw new InvalidDataException("Invalid lake data.");
        return lake;
    }
}
