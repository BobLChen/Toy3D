using System.Numerics;
using Toy3D.Core.Geometry;
using GeometrySnapshot = System.Collections.Generic.Dictionary<uint, Toy3D.Scenes.PhysicsWorld.NavigationGeometry>;

namespace Toy3D.Scenes;

public sealed partial class NavigationGrid
{
    private readonly record struct Configuration(Vector3 Position, NavigationMode Mode, int Columns, int Rows,
        int Levels, float Size, float Radius, float Clearance, float Step, float Slope, int Ground, int Obstacles,
        float Distance, float Rise, float Drop, float Spacing);
    private Configuration Parameters => new(Node.World.Translation, Mode, Columns, Rows, Levels, CellSize, Radius,
        Clearance, MaxStep, MaxSlope, GroundLayers, ObstacleLayers, AutoJumpDistance, JumpRise, JumpDrop, JumpSpacing);
    private Configuration? _baked;
    internal bool Current => _baked is { } previous && previous == Parameters;
    private GeometrySnapshot _previous = new(), _latest = new();
    private readonly List<int> _changed = [];
    private bool[] _marked = [];

    public int LastSampled { get; private set; }
    public int LastChanged { get; private set; }
    public int LastRebuiltTiles { get; private set; }
    public int TileCount => _mesh?.TileCount ?? 0;

    private void ClearBake()
    {
        _baked = null;
        _jumps.Clear();
        _islands = [];
        JumpLimitReached = false;
        _previous.Clear();
        _latest.Clear();
        _changed.Clear();
        _marked = [];
        LastSampled = LastChanged = LastRebuiltTiles = 0;
    }

    // Refresh before resolving links and running any agents, regardless of their scene order.
    internal void Refresh(double dt)
    {
        if (RebuildSeconds > 0 && (_elapsed += dt) >= RebuildSeconds) BakeChanges();
    }

    /// <summary>Refresh changed PhysX columns using the last completed simulation step.</summary>
    public void BakeChanges()
    {
        if (!Current) { Bake(); return; }
        _elapsed = 0;
        LastSampled = LastChanged = LastRebuiltTiles = 0;
        Node.Scene.Physics.CaptureGeometry(GroundLayers | ObstacleLayers, _latest);
        _changed.Clear();
        foreach (var (id, old) in _previous)
            if (!_latest.TryGetValue(id, out var next) || old.Pose != next.Pose) Mark(old.Bounds);
        foreach (var (id, next) in _latest)
            if (!_previous.TryGetValue(id, out var old) || old.Pose != next.Pose) Mark(next.Bounds);
        if (_changed.Count != 0)
        {
            try
            {
                ulong tiles = Sample(false);
                if (LastChanged != 0)
                {
                    if (_mesh != null) LastRebuiltTiles = _mesh.Rebuild(this, _heights, tiles);
                    BuildJumps();
                    Revision++;
                }
            }
            catch
            {
                // Never serve routes through partially updated geometry. The next bake starts from scratch.
                _baked = null;
                throw;
            }
        }
        (_previous, _latest) = (_latest, _previous);
    }

    private void Mark(Bounds box)
    {
        if (box.Max.Y < _first.Y - 100 || box.Min.Y > _first.Y + 100 + Clearance + 0.02f) return;
        float margin = Radius + (Mode == NavigationMode.Polygons ? CellSize * 0.5f : 0) + 0.001f;
        var min = (box.Min - _first - new Vector3(margin)) / CellSize;
        var max = (box.Max - _first + new Vector3(margin)) / CellSize;
        int x0 = (int)Math.Clamp(MathF.Floor(min.X), 0, Columns);
        int x1 = (int)Math.Clamp(MathF.Ceiling(max.X), -1, Columns - 1);
        int z0 = (int)Math.Clamp(MathF.Floor(min.Z), 0, Rows);
        int z1 = (int)Math.Clamp(MathF.Ceiling(max.Z), -1, Rows - 1);
        if (_marked.Length != _area) _marked = new bool[_area];
        for (int z = z0; z <= z1; z++)
        for (int x = x0; x <= x1; x++)
        {
            int i = x + z * Columns;
            if (_marked[i]) continue;
            _marked[i] = true;
            _changed.Add(i);
        }
    }

    public void Bake()
    {
        if (!Enum.IsDefined(Mode) || Levels is < 1 or > 8 || Columns is < 2 or > 256 || Rows is < 2 or > 256 || !(CellSize >= 0.1f && Radius >= 0.05f &&
            Clearance >= 2 * Radius && MaxStep >= 0 && MaxSlope is >= 0 and <= 85 && RebuildSeconds >= 0 &&
            AutoJumpDistance is >= 0 and <= 12 && JumpRise is >= 0 and <= 10 && JumpDrop is >= 0 and <= 20 &&
            JumpSpacing is >= 0.1f and <= 32 && float.IsFinite(CellSize + Clearance + MaxStep + RebuildSeconds))) throw new InvalidDataException("Invalid navigation grid.");
        _area = Rows * Columns;
        int length = _area * Levels;
        _mesh = null;
        _baked = null;
        if (_heights.Length != length) _heights = new float[length];
        int searchSize = Mode == NavigationMode.Grid ? length : 0;
        if (_cost.Length != searchSize)
        {
            _cost = new float[searchSize];
            _parent = new int[searchSize];
            _open.Clear();
            _open.TrimExcess();
        }
        _elapsed = Walkable = 0;
        LastChanged = LastRebuiltTiles = 0;
        _first = Node.World.Translation - new Vector3(Columns - 1, 0, Rows - 1) * (CellSize / 2);
        Array.Fill(_heights, float.NaN);
        Array.Clear(_marked);
        Sample(true);
        if (Mode == NavigationMode.Polygons)
        {
            _mesh = new(this, _first);
            LastRebuiltTiles = _mesh.Rebuild(this, _heights, ulong.MaxValue);
        }
        Node.Scene.Physics.CaptureGeometry(GroundLayers | ObstacleLayers, _previous);
        BuildJumps();
        _baked = Parameters;
        Revision++;
    }

    private ulong Sample(bool full)
    {
        var shape = QueryShape.Capsule(Radius, Clearance);
        // A polygon path can turn right on a voxel corner. Reserve the full footprint around obstacle layers.
        int paddingLayers = Mode == NavigationMode.Polygons ? ObstacleLayers & ~GroundLayers : 0;
        var footprint = paddingLayers == 0 ? default : QueryShape.Box(new(Radius * 2 + CellSize, Clearance, Radius * 2 + CellSize));
        var physics = Node.Scene.Physics;
        float slope = MathF.Cos(float.DegreesToRadians(MaxSlope));
        Span<float> column = stackalloc float[8];
        ulong tiles = 0;
        LastSampled = full ? _area : _changed.Count;
        for (int n = 0; n < LastSampled; ++n)
        {
            int i = full ? n : _changed[n];
            if (!full) _marked[i] = false;
            column.Fill(float.NaN);
            var point = _first + new Vector3(i % Columns * CellSize, 100, i / Columns * CellSize);
            // Recast beneath each deck so a single imported collision mesh can carry multiple floors.
            for (int layer = 0; layer < Levels; layer++)
            {
                float distance = point.Y - _first.Y + 100;
                if (distance <= 0) break;
                var hits = physics.RaycastAll(point, -Vector3.UnitY, distance, GroundLayers, false);
                int index = 0;
                while (index < hits.Length && hits[index].Distance <= 1e-5f) index++;
                if (index == hits.Length) break;
                var hit = hits[index];
                point = hit.Point - Vector3.UnitY * (Clearance - 0.001f);
                if (hit.Normal.Y < slope) continue;
                var center = hit.Point + Vector3.UnitY * (Clearance / 2 + 0.01f);
                int mask = Levels > 1 ? GroundLayers | ObstacleLayers : ObstacleLayers;
                if (!physics.Overlap(shape, center, mask, false, hit.Collider).IsEmpty) continue;
                if (paddingLayers != 0 && !physics.Overlap(footprint, center, paddingLayers, false, hit.Collider).IsEmpty) continue;
                column[layer] = hit.Point.Y;
            }
            for (int layer = 0; layer < Levels; ++layer)
            {
                ref float height = ref _heights[i + layer * _area];
                if (column[layer].Equals(height)) continue;
                if (float.IsFinite(height)) Walkable--;
                height = column[layer];
                if (float.IsFinite(height)) Walkable++;
                LastChanged++;
                if (!full && _mesh != null) tiles |= _mesh.AffectedTiles(i % Columns, i / Columns);
            }
        }
        return tiles;
    }
}
