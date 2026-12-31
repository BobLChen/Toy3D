using System.Numerics;
using System.Text.Json;
using Toy3D.Assets;

namespace Starfall;

internal sealed partial class Game
{
    internal const int MaxSaveBytes = 16 * 1024 * 1024;
    private const int MaxValues = (Count + 3) * (HistoryLimit + 1) + 1;
    private sealed record Save(int Version, SavedTurn Board, SavedTurn[] History, long Best, bool Muted, bool MusicMuted, List<byte[]> Values);
    private sealed record SavedTurn(long[] Cells, long Next, int Energy, long Score, long Moves, uint Seed, bool Continued);
    private sealed record LegacyTurn(byte[] Cells, byte Next, int Energy, long Score, int Moves, uint Seed, bool Continued);

    // Ordinary numbers stay inline. Negative entries refer to shared unsigned little-endian
    // integers (-1 is Values[0]). The same large tile can occur in all 32 undo snapshots.
    public void Store(string path)
    {
        var indices = new Dictionary<BigInteger, long>();
        var values = new List<byte[]>();
        long Encode(BigInteger value)
        {
            if (value <= long.MaxValue) return (long)value;
            if (indices.TryGetValue(value, out long index)) return index;
            index = -1L - values.Count;
            indices.Add(value, index);
            values.Add(value.ToByteArray(isUnsigned: true));
            return index;
        }
        SavedTurn Pack(Turn turn) => new(Array.ConvertAll(turn.Cells, Encode), Encode(turn.Next), turn.Energy,
            Encode(turn.Score), Encode(turn.Moves), turn.Seed, turn.Continued);

        var data = new Save(2, Pack(Current), _history.Select(Pack).ToArray(), Encode(Best), Muted, MusicMuted, values);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(data);
        if (bytes.Length > MaxSaveBytes) throw new IOException("Starfall save exceeds the file size limit.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        ProjectPaths.WriteAtomic(path, bytes);
        Dirty = false;
    }

    private static BigInteger[] ReadValues(JsonElement array)
    {
        if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() > MaxValues)
            throw new InvalidDataException("Invalid Starfall number table.");
        var values = new BigInteger[array.GetArrayLength()];
        int index = 0;
        foreach (var element in array.EnumerateArray())
        {
            var bytes = element.GetBytesFromBase64();
            var value = new BigInteger(bytes, isUnsigned: true);
            if (value <= long.MaxValue || bytes[^1] == 0) throw new InvalidDataException("Invalid large integer.");
            values[index++] = value;
        }
        return values;
    }

    private static BigInteger Decode(long n, BigInteger[] values)
    {
        if (n >= 0) return n;
        if (n < -values.Length) throw new InvalidDataException("Invalid Starfall number reference.");
        return values[-1 - n];
    }

    private static Turn ReadTurn(JsonElement element, int version, BigInteger[] values)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty("Cells", out var cells))
            throw new InvalidDataException("Missing Starfall board.");
        if (version == 1)
        {
            // Only the legacy format supplies exponents. Check the old range before shifting.
            var old = element.Deserialize<LegacyTurn>() ?? throw new InvalidDataException("Missing legacy board.");
            if (old.Cells is not { Length: Count } || old.Cells.Any(n => n > 30) || old.Next is < 1 or > 3)
                throw new InvalidDataException("Invalid legacy board.");
            var grid = Array.ConvertAll(old.Cells, n => n == 0 ? BigInteger.Zero : BigInteger.One << n);
            return new(grid, BigInteger.One << old.Next, old.Energy, old.Score, old.Moves, old.Seed, old.Continued);
        }
        if (cells.ValueKind != JsonValueKind.Array || cells.GetArrayLength() != Count)
            throw new InvalidDataException("Invalid Starfall grid.");
        var data = element.Deserialize<SavedTurn>() ?? throw new InvalidDataException("Missing board.");
        return new(Array.ConvertAll(data.Cells, n => Decode(n, values)), Decode(data.Next, values), data.Energy,
            Decode(data.Score, values), Decode(data.Moves, values), data.Seed, data.Continued);
    }

    public static Game Load(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(ProjectPaths.ReadBytes(path, MaxSaveBytes),
                new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
            var root = document.RootElement;
            int version = root.GetProperty("Version").GetInt32();
            var history = root.GetProperty("History");
            if (version is not (1 or 2) || history.ValueKind != JsonValueKind.Array || history.GetArrayLength() > HistoryLimit)
                throw new InvalidDataException("Invalid Starfall save.");
            BigInteger[] values = version == 1 ? [] : ReadValues(root.GetProperty("Values"));
            var game = new Game(ReadTurn(root.GetProperty("Board"), version, values))
            {
                Best = Decode(root.GetProperty("Best").GetInt64(), values),
                Muted = root.GetProperty("Muted").GetBoolean(),
                MusicMuted = root.TryGetProperty("MusicMuted", out var music) && music.GetBoolean()
            };
            var step = game.Current.Moves - history.GetArrayLength();
            foreach (var item in history.EnumerateArray())
            {
                var turn = ReadTurn(item, version, values);
                Validate(turn);
                if (turn.Moves != step++ || turn.Score > game.Best) throw new InvalidDataException("Invalid undo history.");
                game._history.Add(turn);
            }
            if (game.Best < game.Current.Score) throw new InvalidDataException("Invalid high score.");
            return game;
        }
        catch (Exception e) when (e is JsonException or FormatException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidDataException("Invalid Starfall save.", e);
        }
    }
}
