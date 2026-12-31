using System.Numerics;

namespace Starfall;

internal enum Direction { Left, Right, Up, Down }
internal readonly record struct Motion(int From, int To, BigInteger Value);
internal sealed record Turn(BigInteger[] Cells, BigInteger Next, int Energy, BigInteger Score, BigInteger Moves, uint Seed, bool Continued);
internal sealed record Transition(Motion[] Pieces, int[] Merges, int Spawn, BigInteger Points);

// Store actual powers of two. Zero denotes an empty square.
// A turn owns its immutable board and generator state, including the visible next piece.
internal sealed partial class Game
{
    public const int Side = 4, Count = Side * Side, Capacity = 3, Goal = 2048;
    private const int HistoryLimit = 32;
    private readonly List<Turn> _history = [];
    public Turn Current { get; private set; }
    public BigInteger Best { get; private set; }
    public bool Muted { get; private set; }
    public bool MusicMuted { get; private set; }
    public bool Dirty { get; private set; }
    public bool CanUndo => _history.Count > 0;
    public bool Charged => Current.Energy == Capacity;
    public BigInteger Peak => Current.Cells.Max();
    public BigInteger Target => Current.Continued ? Peak << 1 : Goal;
    public bool Won => !Current.Continued && Peak >= Goal;
    public bool Stuck => !CanSlide(Current.Cells);
    public bool Lost => Stuck && !Charged;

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
        var cells = new BigInteger[Count];
        ReadOnlySpan<int> opening = [2, 2, 4, 4, 8];
        foreach (int value in opening) Spawn(cells, value, ref seed);
        var next = Draw(cells, ref seed);
        return new(cells, next, 0, 0, 0, seed, false);
    }

    private static int Pick(ref uint seed, int size)
    {
        seed ^= seed << 13;
        seed ^= seed >> 17;
        seed ^= seed << 5;
        return (int)(((ulong)seed * (uint)size) >> 32);
    }

    private static BigInteger Draw(BigInteger[] cells, ref uint seed)
    {
        var floor = BigInteger.Max(2, cells.Max() >> 10);
        if (floor > 2)
        {
            // Merging preserves the sum. Its lowest set bit is the smallest unmatched
            // value after pairing all smaller tiles. Supply its partner before moving up.
            BigInteger total = 0;
            foreach (var cell in cells) total += cell;
            var partner = total & -total;
            if (partner < floor) return partner;
        }
        int offset = Pick(ref seed, 20) switch { < 15 => 0, < 19 => 1, _ => 2 };
        return floor << offset;
    }

    private static int Spawn(Span<BigInteger> cells, BigInteger value, ref uint seed)
    {
        int n = Pick(ref seed, cells.Count(BigInteger.Zero));
        for (int i = 0; i < cells.Length; ++i)
        {
            if (cells[i] != 0 || n-- != 0) continue;
            cells[i] = value;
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

    internal static bool CanSlide(ReadOnlySpan<BigInteger> cells)
    {
        for (int i = 0; i < Count; i++)
        {
            var value = cells[i];
            if (value.IsZero || i % Side != 0 && cells[i - 1] == value ||
                i >= Side && cells[i - Side] == value) return true;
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
        var cells = new BigInteger[Count];
        var motions = new List<Motion>(Count);
        Span<int> merges = stackalloc int[Count / 2];
        Span<int> indices = stackalloc int[Side];
        int pairs = 0;
        BigInteger gain = 0;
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
                var value = before[src];
                motions.Add(new(src, dest, value));
                if (i < n && before[indices[i]] == value)
                {
                    motions.Add(new(indices[i++], dest, value));
                    merges[pairs++] = dest;
                    value <<= 1;
                    gain += value;
                }
                cells[dest] = value;
            }
        }
        if (cells.AsSpan().SequenceEqual(before)) return null;
        uint seed = Current.Seed;
        int spawn = Spawn(cells, Current.Next, ref seed);
        var next = Draw(cells, ref seed);
        int energy = Math.Min(Capacity, Current.Energy + Math.Max(0, pairs - 1));
        Commit(new(cells, next, energy, Current.Score + gain, Current.Moves + 1, seed, Current.Continued));
        return new(motions.ToArray(), merges[..pairs].ToArray(), spawn, gain);
    }

    public Transition? Swap(int a, int b)
    {
        var before = Current.Cells;
        if (Won || !Charged || (uint)a >= Count || (uint)b >= Count || before[a] == before[b]) return null;
        var cells = (BigInteger[])before.Clone();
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
        Best = BigInteger.Max(Best, next.Score);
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

    public void ToggleMusic()
    {
        MusicMuted = !MusicMuted;
        Dirty = true;
    }

    private static void Validate(Turn? turn)
    {
        static bool Tile(BigInteger n) => n >= 2 && BigInteger.IsPow2(n);
        if (turn is not { Cells.Length: Count, Energy: >= 0 and <= Capacity, Seed: > 0 } ||
            turn.Moves.Sign < 0 || turn.Score.Sign < 0 || !Tile(turn.Next) ||
            turn.Cells.Any(n => !n.IsZero && !Tile(n)))
            throw new InvalidDataException("Invalid Starfall board.");
        var peak = turn.Cells.Max();
        if (peak.IsZero || turn.Continued && peak < Goal || turn.Next > BigInteger.Max(8, peak >> 8))
            throw new InvalidDataException("Invalid Starfall progression.");
    }
}
