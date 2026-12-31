using System.Text.Json;
using Toy3D.Assets;

namespace Starfall;

internal enum Direction { Left, Right, Up, Down }
internal readonly record struct Motion(int From, int To, byte Rank);
internal sealed record Turn(byte[] Cells, byte Next, int Energy, long Score, int Moves, uint Seed, bool Continued);
internal sealed record Transition(Motion[] Pieces, int[] Merges, int Spawn, long Points);

// A rank is the exponent of two. Zero denotes an empty square.
// A turn owns its immutable board and generator state, including the visible next piece.
internal sealed class Game
{
    public const int Side = 4, Count = Side * Side, Capacity = 3, Goal = 11;
    private const int HistoryLimit = 32, MaxRank = 30;
    private readonly List<Turn> _history = [];
    public Turn Current { get; private set; }
    public long Best { get; private set; }
    public bool Muted { get; private set; }
    public bool Dirty { get; private set; }
    public bool CanUndo => _history.Count > 0;
    public bool Charged => Current.Energy == Capacity;
    public int Peak => Current.Cells.Max();
    public bool Won => !Current.Continued && Peak >= Goal;
    public bool Stuck => !CanSlide(Current.Cells);
    public bool Lost => Stuck && (!Charged || Current.Cells.All(x => x == Current.Cells[0]));

    public Game(uint seed) : this(Opening(seed)) { }

    internal Game(Turn turn)
    {
        Validate(turn);
        Current = turn;
        Best = turn.Score;
    }

    private static Turn Opening(uint seed)
    {
        if (seed == 0) seed = 1;
        var cells = new byte[Count];
        ReadOnlySpan<byte> ranks = [1, 1, 2, 2, 3];
        foreach (var rank in ranks) Spawn(cells, rank, ref seed);
        byte next = Draw(ref seed);
        return new(cells, next, 0, 0, 0, seed, false);
    }

    private static int Pick(ref uint seed, int size)
    {
        seed ^= seed << 13;
        seed ^= seed >> 17;
        seed ^= seed << 5;
        return (int)(((ulong)seed * (uint)size) >> 32);
    }

    private static byte Draw(ref uint seed) => Pick(ref seed, 20) switch { < 15 => 1, < 19 => 2, _ => 3 };

    private static int Spawn(Span<byte> cells, byte rank, ref uint seed)
    {
        int n = Pick(ref seed, cells.Count((byte)0));
        for (int i = 0; i < cells.Length; ++i)
        {
            if (cells[i] != 0 || n-- != 0) continue;
            cells[i] = rank;
            return i;
        }
        throw new InvalidOperationException("A successful slide must leave an empty square.");
    }

    public void Restart(uint seed)
    {
        Current = Opening(seed);
        _history.Clear();
        Dirty = true;
    }

    internal static bool CanSlide(ReadOnlySpan<byte> cells)
    {
        for (int i = 0; i < Count; i++)
        {
            byte rank = cells[i];
            if (rank == 0 || rank < MaxRank && (i % Side != 0 && cells[i - 1] == rank ||
                i >= Side && cells[i - Side] == rank)) return true;
        }
        return false;
    }

    // Scan every line from the receiving edge. A pair consumes both inputs, so
    // a piece produced by a merge is never consumed a second time in that turn.
    public Transition? Slide(Direction direction)
    {
        if (Won) return null;
        var (origin, stride, line) = direction switch
        {
            Direction.Left => (0, 1, Side),
            Direction.Right => (Side - 1, -1, Side),
            Direction.Up => (0, Side, 1),
            Direction.Down => (Count - Side, -Side, 1),
            _ => throw new ArgumentOutOfRangeException(nameof(direction))
        };
        var before = Current.Cells;
        var cells = new byte[Count];
        Span<Motion> motions = stackalloc Motion[Count];
        Span<int> merges = stackalloc int[Count / 2];
        Span<int> indices = stackalloc int[Side];
        int moved = 0, pairs = 0;
        long gain = 0;
        for (int row = 0; row < Side; row++)
        {
            int first = origin + line * row, n = 0;
            for (int i = 0; i < Side; ++i)
            {
                int at = first + i * stride;
                if (before[at] != 0) indices[n++] = at;
            }
            int dest = first;
            for (int i = 0; i < n; dest += stride)
            {
                int src = indices[i++];
                byte rank = before[src];
                motions[moved++] = new(src, dest, rank);
                if (rank < MaxRank && i < n && before[indices[i]] == rank)
                {
                    motions[moved++] = new(indices[i++], dest, rank);
                    merges[pairs++] = dest;
                    gain += 1L << ++rank;
                }
                cells[dest] = rank;
            }
        }
        if (cells.AsSpan().SequenceEqual(before)) return null;
        uint seed = Current.Seed;
        int spawn = Spawn(cells, Current.Next, ref seed);
        byte next = Draw(ref seed);
        int energy = Math.Min(Capacity, Current.Energy + Math.Max(0, pairs - 1));
        Commit(new(cells, next, energy, Current.Score + gain, Current.Moves + 1, seed, Current.Continued));
        return new(motions[..moved].ToArray(), merges[..pairs].ToArray(), spawn, gain);
    }

    public Transition? Swap(int a, int b)
    {
        byte[] before = Current.Cells;
        if (Won || !Charged || (uint)a >= Count || (uint)b >= Count || before[a] == before[b]) return null;
        var cells = (byte[])before.Clone();
        (cells[a], cells[b]) = (cells[b], cells[a]);
        var pieces = new List<Motion>(Count);
        for (int i = 0; i < Count; ++i)
            if (before[i] != 0) pieces.Add(new(i, i == a ? b : i == b ? a : i, before[i]));
        Commit(Current with { Cells = cells, Energy = 0, Moves = Current.Moves + 1 });
        return new(pieces.ToArray(), [], -1, 0);
    }

    private void Commit(Turn next)
    {
        if (_history.Count == HistoryLimit) _history.RemoveAt(0);
        _history.Add(Current);
        Best = Math.Max(Best, next.Score);
        Current = next;
        Dirty = true;
    }

    public bool Undo()
    {
        if (!CanUndo) return false;
        Current = _history[^1];
        _history.RemoveAt(_history.Count - 1);
        Dirty = true;
        return true;
    }

    public void Continue()
    {
        if (!Won) return;
        Current = Current with { Continued = true };
        Dirty = true;
    }

    public void ToggleSound()
    {
        Muted = !Muted;
        Dirty = true;
    }

    private sealed record Save(int Version, Turn Board, Turn[] History, long Best, bool Muted);

    private static void Validate(Turn? turn)
    {
        if (turn is not { Cells.Length: Count, Next: >= 1 and <= 3, Energy: >= 0 and <= Capacity,
                Moves: >= 0 and <= 1_000_000_000, Score: >= 0 and <= 1_000_000_000_000_000, Seed: > 0 } ||
            turn.Cells.Any(x => x > MaxRank) || !turn.Cells.Any(x => x > 0) ||
            turn.Continued && turn.Cells.Max() < Goal)
            throw new InvalidDataException("Invalid Starfall board.");
    }

    public static Game Load(string path)
    {
        var data = JsonSerializer.Deserialize<Save>(ProjectPaths.ReadBytes(path, 32 * 1024));
        if (data is not { Version: 1, History.Length: <= HistoryLimit, Best: >= 0 and <= 1_000_000_000_000_000 })
            throw new InvalidDataException("Invalid Starfall save.");
        var game = new Game(data.Board) { Best = data.Best, Muted = data.Muted };
        int step = data.Board.Moves - data.History.Length;
        foreach (var turn in data.History)
        {
            Validate(turn);
            if (turn.Moves != step++ || turn.Score > data.Best) throw new InvalidDataException("Invalid undo history.");
            game._history.Add(turn);
        }
        if (data.Best < data.Board.Score) throw new InvalidDataException("Invalid high score.");
        return game;
    }

    public void Store(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        ProjectPaths.WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(new Save(1, Current, [.. _history], Best, Muted)));
        Dirty = false;
    }
}
