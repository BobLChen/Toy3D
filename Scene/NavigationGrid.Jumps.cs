using System.Numerics;
using System.Runtime.InteropServices;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

/// <summary>A possible crossing between floor samples. Motor-specific clearance is tested at query and takeoff.</summary>
public readonly record struct NavigationJump(Vector3 Start, Vector3 End, bool Bidirectional);

public sealed partial class NavigationGrid
{
    [EngineProperty(Minimum = 0, Maximum = 12)] public float AutoJumpDistance { get; set; }
    [EngineProperty(Minimum = 0, Maximum = 10)] public float JumpRise { get; set; } = 1;
    [EngineProperty(Minimum = 0, Maximum = 20)] public float JumpDrop { get; set; } = 2;
    [EngineProperty(Minimum = 0.1, Maximum = 32)] public float JumpSpacing { get; set; } = 1.5f;

    public const int MaxGeneratedJumps = 64;
    private readonly List<NavigationJump> _jumps = [];
    private int[] _islands = [];
    private Queue<int>? _flood;
    public ReadOnlySpan<NavigationJump> GeneratedJumps => CollectionsMarshal.AsSpan(_jumps);
    public bool JumpLimitReached { get; private set; }

    private void BuildJumps()
    {
        _jumps.Clear();
        JumpLimitReached = false;
        if (AutoJumpDistance == 0 || Mode != NavigationMode.Grid)
        {
            _islands = [];
            _flood = null;
        }
        if (AutoJumpDistance == 0) return;
        int span = (int)MathF.Floor(AutoJumpDistance / CellSize);
        int inset = (int)Math.Min(256, MathF.Ceiling(Radius / CellSize));
        int range = span - 2 * inset;
        if (range < 1) return;

        // Scan only positive X and Z. The elevation limits determine which direction(s) are usable.
        for (int i = 0; i < _heights.Length && !JumpLimitReached; ++i)
        {
            if (!float.IsFinite(_heights[i])) continue;
            int cell = i % _area;
            Scan(i, cell % Columns, Columns, 1);
            Scan(i, cell / Columns, Rows, Columns);
        }

        if (Mode == NavigationMode.Grid && _jumps.Count != 0) LabelIslands();

        void Scan(int edge, int at, int length, int stride)
        {
            int limit = Math.Min(range, length - at - 1 - inset);
            if (at < inset || limit < 1 || JumpLimitReached) return;
            int column = edge % _area;
            if (Adjacent(edge, column + stride) >= 0) return;
            int start = Inset(edge, -stride);
            if (start < 0) return;
            for (int d = 1; d <= limit; ++d)
            {
                bool foundFloor = false;
                for (int next = column + d * stride; next < _heights.Length; next += _area)
                {
                    float dy = _heights[next] - _heights[edge];
                    if (!(Math.Abs(dy) <= Math.Max(JumpRise, JumpDrop))) continue;
                    foundFloor = true;
                    if (Adjacent(next, column + (d - 1) * stride) >= 0) continue;
                    int landing = Inset(next, stride);
                    if (landing < 0) continue;
                    var a = Point(start);
                    var b = Point(landing);
                    float delta = b.Y - a.Y;
                    bool forward = delta <= JumpRise && -delta <= JumpDrop;
                    bool reverse = -delta <= JumpRise && delta <= JumpDrop;
                    if (!forward && !reverse) continue;
                    if (!forward) (a, b) = (b, a);
                    if (Nearby(a, b)) continue;
                    if (_jumps.Count == MaxGeneratedJumps) { JumpLimitReached = true; return; }
                    _jumps.Add(new(a, b, forward && reverse));
                }
                if (foundFloor) break;
            }
        }

        int Adjacent(int from, int cell)
        {
            int best = -1;
            float distance = float.PositiveInfinity;
            for (int i = cell; i < _heights.Length; i += _area)
            {
                float difference = Math.Abs(_heights[from] - _heights[i]);
                if (difference <= MaxStep && difference < distance) { best = i; distance = difference; }
            }
            return best;
        }

        // Keep both ends on a continuous run of floor, one capsule radius away from the lip.
        int Inset(int i, int stride)
        {
            for (int n = 0; n < inset; n++)
            {
                i = Adjacent(i, i % _area + stride);
                if (i < 0) break;
            }
            return i;
        }

        bool Nearby(Vector3 a, Vector3 b)
        {
            foreach (var jump in _jumps)
            {
                if ((jump.Start.X == jump.End.X) != (a.X == b.X)) continue;
                if (NearJump(a, b, jump.Start, jump.End)) return true;
            }
            return false;
        }
    }

    private void LabelIslands()
    {
        // A grid diagonal always requires a connected cardinal corner. A four-way flood gives the same islands.
        var flood = _flood ??= new Queue<int>();
        flood.Clear();
        if (_islands.Length != _heights.Length) _islands = new int[_heights.Length];
        else Array.Clear(_islands);
        int island = 0;
        for (int i = 0; i < _heights.Length; ++i)
        {
            if (_islands[i] != 0 || !float.IsFinite(_heights[i])) continue;
            _islands[i] = ++island;
            flood.Enqueue(i);
            while (flood.TryDequeue(out int at))
            {
                int cell = at % _area;
                if (cell % Columns != 0) Visit(at, cell - 1);
                if (cell % Columns != Columns - 1) Visit(at, cell + 1);
                if (cell >= Columns) Visit(at, cell - Columns);
                if (cell < _area - Columns) Visit(at, cell + Columns);
            }
        }

        void Visit(int at, int cell)
        {
            for (int next = cell; next < _heights.Length; next += _area)
                if (_islands[next] == 0 && Pass(at, next))
                {
                    _islands[next] = island;
                    flood.Enqueue(next);
                }
        }
    }

    internal bool NearJump(Vector3 a, Vector3 b, Vector3 start, Vector3 end) =>
        Close(a, start) && Close(b, end) || Close(b, start) && Close(a, end);

    private bool Close(Vector3 a, Vector3 b) => Math.Abs(a.Y - b.Y) <= MaxStep + 0.005f &&
        Vector3.DistanceSquared(a, b) < JumpSpacing * JumpSpacing;
}
