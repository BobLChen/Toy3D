using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using fNbt;

namespace WestLake;

// Arnis local projection, vanilla-height Java 1.21.4. Never open the input world for writing.
internal sealed class Anvil
{
    public readonly Lake Lake = new();
    private readonly bool[] _changed = new bool[Lake.Plane * Lake.Height];
    private readonly HashSet<(int X, int Z)> _dirty = [];
    private static readonly string[] Names =
    [
        "air", "water", "grass_block", "dirt", "stone", "stone_bricks", "sand", "oak_leaves", "spruce_leaves",
        "cherry_leaves", "azalea_leaves", "oak_log", "oak_planks", "smooth_stone", "andesite", "quartz_block",
        "deepslate_tiles", "red_terracotta", "gold_block", "shroomlight", "gray_concrete", "light_blue_stained_glass",
        "bricks", "white_concrete", "lily_pad", "pink_tulip", "short_grass", "terracotta", "dark_oak_planks",
        "oxidized_copper", "bedrock", "snow_block", "gravel", "moss_block", "white_wool",
    ];

    private static Tile Map(string name)
    {
        int i = Array.IndexOf(Names, name);
        if (i >= 0) return (Tile)i;
        if (name.Contains("leaves")) return name.Contains("birch") ? Tile.Willow : Tile.Leaves;
        if (name.Contains("wood") || name.EndsWith("_log")) return Tile.Trunk;
        if (name is "cave_air" or "void_air" or "light" or "barrier" or "structure_void") return Tile.Air;
        if (name.Contains("glass")) return Tile.Window;
        if (name.Contains("concrete_powder") || name.Contains("asphalt") || name.Contains("black_concrete")) return Tile.Road;
        if (name.Contains("copper")) return Tile.Copper;
        if (name.Contains("deepslate") || name.Contains("blackstone") || name.Contains("iron_")) return Tile.Roof;
        if (name.Contains("red_") || name.Contains("brick")) return Tile.Brick;
        if (name.Contains("clay") || name.Contains("terracotta")) return Tile.Clay;
        if (name.Contains("dirt") || name.Contains("podzol")) return Tile.Earth;
        if (name.Contains("lantern") || name.Contains("torch") || name.Contains("lamp")) return Tile.Lantern;
        if (name.Contains("tulip") || name.Contains("poppy") || name.Contains("flower")) return Tile.Flower;
        if (name.Contains("fern") || name.Contains("grass") || name.Contains("bush") || name.Contains("vine")) return Tile.Reed;
        if (name.Contains("planks") || name.Contains("fence") || name.Contains("door")) return Tile.Wood;
        if (name.Contains("white") || name.Contains("quartz") || name.Contains("diorite")) return Tile.Plaster;
        if (name.Contains("sand")) return Tile.Sand;
        if (name.Contains("stone") || name.Contains("ore")) return Tile.Rock;
        return Tile.Granite;
    }

    public void Set(int x, int y, int z, Tile tile)
    {
        if (!Lake.Contains(x, y, z)) return;
        int id = Lake.Index(x, y, z);
        Lake.Blocks[id] = (byte)tile;
        _changed[id] = true;
        _dirty.Add((x >> 4, z >> 4));
    }

    public void Process(string input, string? destination = null)
    {
        using var stream = File.OpenRead(Path.Combine(input, "metadata.json"));
        if (stream.Length > 65536) throw new InvalidDataException("Unexpected Arnis metadata size.");
        using var metadata = JsonDocument.Parse(stream);
        var m = metadata.RootElement;
        if (m.GetProperty("maxMcX").GetInt32() != Lake.Width - 1 || m.GetProperty("maxMcZ").GetInt32() != Lake.Depth - 1 ||
            m.GetProperty("minMcX").GetInt32() != 0 || m.GetProperty("minMcZ").GetInt32() != 0 ||
            m.GetProperty("minGeoLat").GetDouble() != 30.25730 || m.GetProperty("minGeoLon").GetDouble() != 120.14270 ||
            m.GetProperty("maxGeoLat").GetDouble() != 30.26345 || m.GetProperty("maxGeoLon").GetDouble() != 120.15010 ||
            m.GetProperty("projection").GetString() != "local")
            throw new InvalidDataException("Expected the 711 × 684 West Lake Arnis export.");
        int chunks = 0;
        if (destination != null) Directory.CreateDirectory(Path.Combine(destination, "region"));
        for (int rz = 0; rz < 2; rz++)
        for (int rx = 0; rx < 2; rx++)
        {
            string file = Path.Combine("region", $"r.{rx}.{rz}.mca");
            using var source = File.OpenRead(Path.Combine(input, file));
            if (source.Length is < 8192 or > 134217728 || source.Length % 4096 != 0) throw new InvalidDataException("Bad region size.");
            var header = new byte[8192];
            source.ReadExactly(header);
            using var output = destination == null ? null : new FileStream(Path.Combine(destination, file), FileMode.CreateNew);
            output?.Write(header);
            for (int i = 0; i < 1024; i++)
            {
                var entry = header.AsSpan(i * 4, 4);
                uint location = BinaryPrimitives.ReadUInt32BigEndian(entry);
                if (location == 0) continue;
                long offset = (long)(location >> 8) * 4096;
                int size = (int)(location & 255) * 4096;
                if (offset < 8192 || size == 0 || offset + size > source.Length) throw new InvalidDataException("Invalid chunk offset.");
                source.Position = offset;
                byte[] bytes = new byte[size];
                source.ReadExactly(bytes);
                int length = BinaryPrimitives.ReadInt32BigEndian(bytes);
                if (length < 2 || length > size - 4 || bytes[4] != 2) throw new InvalidDataException("Expected zlib chunks.");
                int cx = (rx << 5) + i % 32, cz = (rz << 5) + i / 32;
                if (cx * 16 < Lake.Width && cz * 16 < Lake.Depth) chunks++;
                if (output == null || _dirty.Contains((cx, cz)))
                {
                    var nbt = Decode(bytes, length);
                    Chunk(nbt.RootTag, cx, cz, output != null);
                    if (output != null)
                    {
                        var data = nbt.SaveToBuffer(NbtCompression.ZLib);
                        int sectors = (data.Length + 5 + 4095) / 4096;
                        if (sectors > 255) throw new InvalidDataException("Chunk too large for Anvil.");
                        bytes = new byte[4096 * sectors];
                        BinaryPrimitives.WriteInt32BigEndian(bytes, data.Length + 1);
                        bytes[4] = 2;
                        data.CopyTo(bytes, 5);
                    }
                }
                if (output == null) continue;
                BinaryPrimitives.WriteUInt32BigEndian(entry, ((uint)(output.Position / 4096) << 8) | (uint)(bytes.Length / 4096));
                output.Write(bytes);
            }
            if (output != null) { output.Position = 0; output.Write(header); }
        }
        if (chunks != 45 * 43) throw new InvalidDataException($"Missing map chunks ({chunks}).");
        Console.WriteLine($"{chunks} chunks · {_dirty.Count} modified");
        if (destination == null) return;
        File.Copy(Path.Combine(input, "metadata.json"), Path.Combine(destination, "metadata.json"));
        var dataDir = Directory.CreateDirectory(Path.Combine(destination, "data"));
        foreach (var name in new[] { "idcounts.dat", "map_1000000.dat" })
        {
            string path = Path.Combine(input, "data", name);
            if (File.Exists(path)) File.Copy(path, Path.Combine(dataDir.FullName, name));
        }
        Level(input, destination);
    }

    private static NbtFile Decode(byte[] bytes, int length)
    {
        using var stream = new MemoryStream(bytes, 5, length - 1, false);
        using var zlib = new ZLibStream(stream, CompressionMode.Decompress);
        return ReadNbt(zlib);
    }

    private static NbtFile ReadNbt(Stream stream)
    {
        using var raw = new MemoryStream();
        Span<byte> buffer = stackalloc byte[8192];
        int n;
        while ((n = stream.Read(buffer)) > 0)
        {
            if (raw.Length + n > 4194304) throw new InvalidDataException("NBT expansion limit.");
            raw.Write(buffer[..n]);
        }
        raw.Position = 0;
        var file = new NbtFile();
        file.LoadFromStream(raw, NbtCompression.None);
        return file;
    }

    private void Level(string input, string output)
    {
        using var source = File.OpenRead(Path.Combine(input, "level.dat"));
        using var gzip = new GZipStream(source, CompressionMode.Decompress);
        var file = ReadNbt(gzip);
        var data = (NbtCompound)file.RootTag["Data"]!;
        if (data["DataVersion"]?.IntValue != 4189 || data["GameType"]?.IntValue != 1)
            throw new InvalidDataException("Expected a Java 1.21.4 creative world.");
        const int x = 394, z = 310;
        if (Lake.Surface(x, z) != 16 || Lake.Get(x, 17, z) != Tile.Air || Lake.Get(x, 18, z) != Tile.Air)
            throw new InvalidDataException("The bridge approach is not clear.");
        int y = Lake.Surface(x, z) + 1 - 64;
        data["LevelName"] = new NbtString("LevelName", "杭州西湖 · 断桥与白堤");
        data["SpawnX"] = new NbtInt("SpawnX", x);
        data["SpawnY"] = new NbtInt("SpawnY", y);
        data["SpawnZ"] = new NbtInt("SpawnZ", z);
        data["SpawnAngle"] = new NbtFloat("SpawnAngle", -143);
        var player = (NbtCompound)data["Player"]!;
        player["Pos"] = new NbtList("Pos", new NbtTag[] { new NbtDouble(x + 0.5), new NbtDouble(y), new NbtDouble(z + 0.5) });
        player["Rotation"] = new NbtList("Rotation", new NbtTag[] { new NbtFloat(-143), new NbtFloat(-4) });
        file.SaveToFile(Path.Combine(output, "level.dat"), NbtCompression.GZip);
        Console.WriteLine($"Spawn {x} {y} {z} · {data["LevelName"]!.StringValue}");
    }

    private void Chunk(NbtCompound chunk, int cx, int cz, bool write)
    {
        if (chunk["xPos"]?.IntValue != cx || chunk["zPos"]?.IntValue != cz || chunk["yPos"]?.IntValue != -4)
            throw new InvalidDataException("Unexpected chunk origin.");
        int x0 = cx * 16, z0 = cz * 16;
        int seen = 0;
        foreach (NbtCompound section in (NbtList)chunk["sections"]!)
        {
            int layer = ((NbtByte)section["Y"]!).SignedValue + 4;
            if ((uint)layer >= Lake.Height / 16) continue;
            if ((seen & 1 << layer) != 0) throw new InvalidDataException("Duplicate section.");
            seen |= 1 << layer;
            var states = (NbtCompound)section["block_states"]!;
            var palette = (NbtList)states["palette"]!;
            if (palette.Count is < 1 or > 4096) throw new InvalidDataException("Invalid palette.");
            var tags = palette.Cast<NbtCompound>().Select(v => Map(v["Name"]!.StringValue[10..])).ToArray();
            var packed = states["data"]?.LongArrayValue;
            int bits = Math.Max(4, BitOperations.Log2((uint)(palette.Count - 1)) + 1), stride = 64 / bits;
            if (palette.Count > 1 && packed?.Length != (4096 + stride - 1) / stride) throw new InvalidDataException("Bad packed block count.");
            if (!write && palette.Count == 1 && tags[0] == Tile.Air) continue;
            int[]? values = write ? new int[4096] : null;
            Dictionary<Tile, int>? additional = null;
            for (int i = 0; i < 4096; i++)
            {
                int id = tags.Length == 1 ? 0 : (int)(packed![i / stride] >>> (i % stride * bits)) & ((1 << bits) - 1);
                if ((uint)id >= tags.Length) throw new InvalidDataException("Invalid block index.");
                int x = x0 + (i & 15), z = z0 + (i >> 4 & 15), y = layer * 16 + (i >> 8);
                if (Lake.Contains(x, y, z))
                {
                    int index = Lake.Index(x, y, z);
                    if (!write) Lake.Blocks[index] = (byte)tags[id];
                    else if (_changed[index])
                    {
                        Tile tile = (Tile)Lake.Blocks[index];
                        additional ??= [];
                        if (!additional.TryGetValue(tile, out id))
                        {
                            id = palette.Count;
                            var block = new NbtCompound { new NbtString("Name", "minecraft:" + Names[(int)tile]) };
                            if (tile is Tile.Willow or Tile.Peach or Tile.Leaves or Tile.Pine)
                                block.Add(new NbtCompound("Properties") { new NbtString("persistent", "true") });
                            for (int k = 0; k < palette.Count; k++)
                                if (palette[k].ToString() == block.ToString()) { id = k; break; }
                            if (id == palette.Count) palette.Add(block);
                            additional.Add(tile, id);
                        }
                    }
                }
                if (write) values![i] = id;
            }
            if (additional == null) continue;
            int width = Math.Max(4, BitOperations.Log2((uint)(palette.Count - 1)) + 1);
            states["data"] = new NbtLongArray("data", Pack(values!, width));
        }
        if (seen != (1 << (Lake.Height / 16)) - 1) throw new InvalidDataException("Missing required Arnis sections.");
        if (!write) return;
        chunk["isLightOn"] = new NbtByte("isLightOn", 0);
        var maps = (NbtCompound)chunk["Heightmaps"]!;
        foreach (string name in maps.Names.ToArray())
        {
            var old = maps[name]!.LongArrayValue;
            var values = new int[256];
            for (int i = 0; i < 256; i++)
            {
                int x = x0 + i % 16, z = z0 + i / 16;
                values[i] = (int)(old[i / 7] >>> (9 * (i % 7))) & 511;
                if (x >= Lake.Width || z >= Lake.Depth) continue;
                int y = Lake.Height - 1;
                while (y >= 0 && !_changed[Lake.Index(x, y, z)]) y--;
                if (y < 0) continue;
                for (y = Lake.Height - 1; y >= 0; --y)
                {
                    var tile = Lake.Get(x, y, z);
                    if (tile == Tile.Air || name == "OCEAN_FLOOR" && tile == Tile.Water) continue;
                    if (name == "MOTION_BLOCKING_NO_LEAVES" && tile is Tile.Peach or Tile.Leaves or Tile.Willow or Tile.Pine) continue;
                    if (name != "WORLD_SURFACE" && tile is Tile.Lotus or Tile.Flower or Tile.Reed) continue;
                    break;
                }
                values[i] = y + 1;
            }
            maps[name] = new NbtLongArray(name, Pack(values, 9));
        }
        if (chunk["block_entities"] is NbtList blocks)
            for (int i = blocks.Count - 1; i >= 0; --i)
            {
                var block = (NbtCompound)blocks[i];
                int x = block["x"]!.IntValue, y = block["y"]!.IntValue + 64, z = block["z"]!.IntValue;
                if (Lake.Contains(x, y, z) && _changed[Lake.Index(x, y, z)]) blocks.RemoveAt(i);
            }
    }

    private static long[] Pack(int[] values, int bits)
    {
        int stride = 64 / bits;
        var words = new long[(values.Length + stride - 1) / stride];
        for (int i = 0; i < values.Length; i++)
            words[i / stride] |= (long)values[i] << (i % stride * bits);
        return words;
    }
}
