using System.Numerics;
using DotRecast.Core;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using DotRecast.Recast;

namespace Toy3D.Scenes;

/// <summary>World-space boundary or interior edge of the baked navigation mesh.</summary>
public readonly record struct NavigationEdge(Vector3 Start, Vector3 End, bool Boundary);

/// <summary>One Detour mesh per grid. A tile reads a border of neighboring samples to build its portals.</summary>
internal sealed class PolygonNavigation
{
    private const float HeightUnit = 0.005f;
    private const int TileSize = 32, Border = 2;
    private readonly Vector3 _lower;
    private readonly int _columns, _rows;
    private readonly DtNavMesh _mesh = new();
    private readonly DtNavMeshQuery _query;
    private readonly DtQueryDefaultFilter _filter = new();
    private readonly RcVec3f _extent;
    private long[] _corridor = [];
    private DtStraightPath[] _corners = [];
    private NavigationEdge[]? _edges;

    public int TileCount => _columns * _rows;
    public int Count { get; private set; }
    public ReadOnlySpan<NavigationEdge> Edges => _edges ??= BuildEdges();

    public PolygonNavigation(NavigationGrid grid, Vector3 first)
    {
        _columns = (grid.Columns + TileSize - 1) / TileSize;
        _rows = (grid.Rows + TileSize - 1) / TileSize;
        float size = grid.CellSize;
        _lower = first - new Vector3(size * 0.5f, 100 + HeightUnit, size * 0.5f);
        var upper = _lower + new Vector3(_columns * TileSize * size, 200 + HeightUnit * 2, _rows * TileSize * size);
        if (!float.IsFinite(_lower.LengthSquared() + upper.LengthSquared()) || grid.Clearance > 200 || grid.MaxStep > 200)
            throw new InvalidDataException("Navigation bounds exceed the sampled volume.");
        var settings = new DtNavMeshParams
        {
            orig = Recast(_lower), tileWidth = TileSize * size, tileHeight = TileSize * size,
            maxTiles = TileCount, maxPolys = 32768,
        };
        if (_mesh.Init(settings, DtDetour.DT_VERTS_PER_POLYGON).Failed())
            throw new InvalidDataException("Unable to initialize the Detour navigation mesh.");
        _query = new(_mesh);
        _extent = new(size * 0.51f, Math.Min(grid.Clearance * 0.5f, grid.MaxStep + HeightUnit * 3), size * 0.51f);
    }

    // At most 8 by 8 tiles on a 256 by 256 grid. Include every tile whose padded field reads this cell.
    public ulong AffectedTiles(int x, int z)
    {
        ulong mask = 0;
        for (int row = (z - Border) / TileSize; row <= Math.Min(_rows - 1, (z + Border) / TileSize); row++)
        for (int col = (x - Border) / TileSize; col <= Math.Min(_columns - 1, (x + Border) / TileSize); col++)
            mask |= 1UL << (row * _columns + col);
        return mask;
    }

    public int Rebuild(NavigationGrid grid, ReadOnlySpan<float> heights, ulong mask)
    {
        _edges = null;
        int rebuilt = 0;
        for (int i = 0; i < TileCount; i++)
        {
            if ((mask & (1UL << i)) == 0) continue;
            int x = i % _columns, z = i / _columns;
            var data = BakeTile(grid, heights, x, z);
            long previous = _mesh.GetTileRefAt(x, z, 0);
            if (previous != 0)
            {
                Count -= _mesh.GetTileByRef(previous).data.header.polyCount;
                _mesh.RemoveTile(previous);
            }
            if (data != null)
            {
                if (_mesh.AddTile(data, 0, 0, out _).Failed())
                    throw new InvalidDataException("Unable to connect a Detour navigation tile.");
                Count += data.header.polyCount;
            }
            rebuilt++;
        }
        if (_corridor.Length < Count)
        {
            _corridor = new long[Count];
            _corners = new DtStraightPath[Count + 2];
        }
        return rebuilt;
    }

    private DtMeshData? BakeTile(NavigationGrid grid, ReadOnlySpan<float> heights, int tx, int tz)
    {
        float size = grid.CellSize;
        int border = TileCount == 1 ? 0 : Border;
        int x0 = tx * TileSize - border, z0 = tz * TileSize - border;
        int w = Math.Min(grid.Columns, TileSize) + 2 * border, h = Math.Min(grid.Rows, TileSize) + 2 * border;
        var lower = _lower + new Vector3(x0 * size, 0, z0 * size);
        var upper = lower + new Vector3(w * size, 200 + HeightUnit * 2, h * size);
        var context = new RcContext();
        var field = new RcHeightfield(w, h, Recast(lower), Recast(upper), size, HeightUnit, border);
        bool filled = false;
        for (int z = Math.Max(0, z0); z < Math.Min(grid.Rows, z0 + h); z++)
        for (int x = Math.Max(0, x0); x < Math.Min(grid.Columns, x0 + w); x++)
        for (int i = x + z * grid.Columns; i < heights.Length; i += grid.Columns * grid.Rows)
        {
            if (!float.IsFinite(heights[i])) continue;
            int y = Math.Max(1, (int)MathF.Round((heights[i] - lower.Y) / HeightUnit));
            if (!RcRasterizations.AddSpan(field, x - x0, z - z0, y - 1, y, RcRecast.RC_WALKABLE_AREA, 0))
                throw new InvalidDataException("Failed to store a walkable navigation sample.");
            filled = true;
        }
        if (!filled) return null;
        int clearance = Math.Max(1, (int)MathF.Ceiling(grid.Clearance / HeightUnit) - 1);
        int step = (int)MathF.Floor(grid.MaxStep / HeightUnit + 0.0001f);
        var compact = RcCompacts.BuildCompactHeightfield(context, clearance, step, field);
        RcRegions.BuildRegionsMonotone(context, compact, 0, 20);
        var contours = RcContours.BuildContours(context, compact, 0.1f, 8, RcBuildContoursFlags.RC_CONTOUR_TESS_WALL_EDGES);
        if (contours.conts.Count == 0) return null;
        if (contours.conts.Sum(c => c.nverts) >= 65535)
            throw new InvalidDataException("Navigation contours exceed the tile vertex limit.");
        var mesh = RcMeshs.BuildPolyMesh(context, contours, DtDetour.DT_VERTS_PER_POLYGON);
        if (mesh.npolys == 0) return null;
        if (mesh.npolys >= 32768) throw new InvalidDataException("Too many navigation polygons for one tile.");
        Array.Fill(mesh.flags, 1);
        return DtNavMeshBuilder.CreateNavMeshData(new DtNavMeshCreateParams
        {
            tileX = tx, tileZ = tz,
            verts = mesh.verts, vertCount = mesh.nverts, polys = mesh.polys, polyCount = mesh.npolys,
            polyFlags = mesh.flags, polyAreas = mesh.areas, nvp = mesh.nvp,
            bmin = mesh.bmin, bmax = mesh.bmax, cs = mesh.cs, ch = mesh.ch,
            walkableHeight = grid.Clearance, walkableClimb = grid.MaxStep, walkableRadius = grid.Radius, buildBvTree = true,
        }) ?? throw new InvalidDataException("Unable to construct Detour polygon data.");
    }

    public bool Route(Vector3 start, Vector3 goal, List<Vector3> result)
    {
        if (Count == 0 || !Project(start, Math.Min(0.1f, _extent.X * 0.5f), out long first, out var origin) ||
            !Project(goal, 0.001f, out long last, out var end)) return false;
        var path = _query.FindPath(first, last, origin, end, _filter, _corridor, out int count, _corridor.Length);
        if (!Complete(path) || count == 0 || _corridor[count - 1] != last) return false;

        var route = _query.FindStraightPath(origin, end, _corridor, count, _corners, out int points, _corners.Length, 0);
        if (!Complete(route) || points == 0 || (_corners[points - 1].flags & DtStraightPathFlags.DT_STRAIGHTPATH_END) == 0)
            return false;
        for (int i = 0; i < points; ++i) result.Add(World(_corners[i].pos));
        return true;

        static bool Complete(DtStatus status) => status.Succeeded() && !status.IsPartial() && !status.Has(DtStatus.DT_BUFFER_TOO_SMALL);
    }

    private bool Project(Vector3 point, float margin, out long polygon, out RcVec3f location)
    {
        var status = _query.FindNearestPoly(Recast(point), _extent, _filter, out polygon, out location, out _);
        float x = location.X - point.X, z = location.Z - point.Z;
        return status.Succeeded() && polygon != 0 && x * x + z * z <= margin * margin &&
            Math.Abs(location.Y - point.Y) <= _extent.Y;
    }

    private NavigationEdge[] BuildEdges()
    {
        var edges = new List<NavigationEdge>();
        for (int slot = 0; slot < TileCount; ++slot)
        {
            var tile = _mesh.GetTile(slot);
            if (tile?.data is not { } data) continue;
            for (int i = 0; i < data.header.polyCount; ++i)
            {
                var poly = data.polys[i];
                for (int j = 0; j < poly.vertCount; ++j)
                {
                    int neighbor = poly.neis[j];
                    bool boundary = neighbor == 0;
                    if ((neighbor & DtDetour.DT_EXT_LINK) != 0)
                    {
                        boundary = true;
                        for (int k = poly.firstLink; k != DtDetour.DT_NULL_LINK; k = tile.links[k].next)
                            if (tile.links[k].edge == j) { boundary = false; break; }
                    }
                    else if (neighbor != 0 && neighbor <= i + 1) continue;
                    edges.Add(new(Vertex(poly.verts[j]), Vertex(poly.verts[(j + 1) % poly.vertCount]), boundary));
                }
            }
            Vector3 Vertex(int i) => new(data.verts[i * 3], data.verts[i * 3 + 1], data.verts[i * 3 + 2]);
        }
        return edges.ToArray();
    }

    private static RcVec3f Recast(Vector3 v) => new(v.X, v.Y, v.Z);
    private static Vector3 World(RcVec3f v) => new(v.X, v.Y, v.Z);
}
