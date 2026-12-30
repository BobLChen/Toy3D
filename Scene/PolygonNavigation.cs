using System.Numerics;
using DotRecast.Core;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using DotRecast.Recast;

namespace Toy3D.Scenes;

/// <summary>World-space boundary or interior edge of the baked navigation mesh.</summary>
public readonly record struct NavigationEdge(Vector3 Start, Vector3 End, bool Boundary);

/// <summary>One Recast field from PhysX walkable samples. Detour query and path buffers belong to the simulation thread.</summary>
internal sealed class PolygonNavigation
{
    private const float HeightUnit = 0.005f;
    private readonly DtMeshData _data;
    private readonly DtNavMeshQuery _query;
    private readonly DtQueryDefaultFilter _filter = new();
    private readonly RcVec3f _extent;
    private readonly long[] _corridor;
    private readonly DtStraightPath[] _corners;
    private NavigationEdge[]? _edges;

    public int Count => _data.header.polyCount;
    public ReadOnlySpan<NavigationEdge> Edges => _edges ??= BuildEdges();

    private PolygonNavigation(DtMeshData data, NavigationGrid grid)
    {
        _data = data;
        var mesh = new DtNavMesh();
        if (mesh.Init(data, DtDetour.DT_VERTS_PER_POLYGON, 0).Failed())
            throw new InvalidDataException("Unable to initialize the Detour navigation mesh.");
        _query = new(mesh);
        _extent = new(grid.CellSize * 0.51f, Math.Min(grid.Clearance * 0.5f, grid.MaxStep + HeightUnit * 3), grid.CellSize * 0.51f);
        _corridor = new long[Count];
        _corners = new DtStraightPath[Count + 2];
    }

    public static PolygonNavigation? Bake(NavigationGrid grid, Vector3 first, ReadOnlySpan<float> heights)
    {
        int w = grid.Columns, h = grid.Rows;
        float size = grid.CellSize;
        var lower = first - new Vector3(size * 0.5f, 100 + HeightUnit, size * 0.5f);
        var upper = lower + new Vector3(w * size, 200 + HeightUnit * 2, h * size);
        if (!float.IsFinite(lower.LengthSquared() + upper.LengthSquared()) || grid.Clearance > 200 || grid.MaxStep > 200)
            throw new InvalidDataException("Navigation bounds exceed the sampled volume.");
        var context = new RcContext();
        var field = new RcHeightfield(w, h, Recast(lower), Recast(upper), size, HeightUnit, 0);
        for (int i = 0; i < heights.Length; ++i)
        {
            if (!float.IsFinite(heights[i])) continue;
            int y = Math.Max(1, (int)MathF.Round((heights[i] - lower.Y) / HeightUnit));
            if (!RcRasterizations.AddSpan(field, i % w, i / w % h, y - 1, y, RcRecast.RC_WALKABLE_AREA, 0))
                throw new InvalidDataException("Failed to store a walkable navigation sample.");
        }
        int clearance = Math.Max(1, (int)MathF.Ceiling(grid.Clearance / HeightUnit) - 1);
        int step = (int)MathF.Floor(grid.MaxStep / HeightUnit + 0.0001f);
        var compact = RcCompacts.BuildCompactHeightfield(context, clearance, step, field);
        RcRegions.BuildRegionsMonotone(context, compact, 0, 20);
        var contours = RcContours.BuildContours(context, compact, 0.1f, 8, RcBuildContoursFlags.RC_CONTOUR_TESS_WALL_EDGES);
        if (contours.conts.Count == 0) return null;
        if (contours.conts.Sum(c => c.nverts) >= 65535)
            throw new InvalidDataException("Navigation contours exceed the single tile limit. Reduce the sampled area.");
        var mesh = RcMeshs.BuildPolyMesh(context, contours, DtDetour.DT_VERTS_PER_POLYGON);
        if (mesh.npolys == 0) return null;
        if (mesh.npolys >= 32768) throw new InvalidDataException("Too many navigation polygons for one tile.");
        Array.Fill(mesh.flags, 1);
        var data = DtNavMeshBuilder.CreateNavMeshData(new DtNavMeshCreateParams
        {
            verts = mesh.verts, vertCount = mesh.nverts, polys = mesh.polys, polyCount = mesh.npolys,
            polyFlags = mesh.flags, polyAreas = mesh.areas, nvp = mesh.nvp,
            bmin = mesh.bmin, bmax = mesh.bmax, cs = mesh.cs, ch = mesh.ch,
            walkableHeight = grid.Clearance, walkableClimb = grid.MaxStep, walkableRadius = grid.Radius, buildBvTree = true,
        }) ?? throw new InvalidDataException("Unable to construct Detour polygon data.");
        return new(data, grid);
    }

    public bool Route(Vector3 start, Vector3 goal, List<Vector3> result)
    {
        if (!Project(start, Math.Min(0.1f, _extent.X * 0.5f), out long first, out var origin) ||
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
        for (int i = 0; i < Count; ++i)
        {
            var poly = _data.polys[i];
            for (int j = 0; j < poly.vertCount; ++j)
            {
                int neighbor = poly.neis[j];
                if (neighbor != 0 && neighbor <= i + 1) continue;
                edges.Add(new(Vertex(poly.verts[j]), Vertex(poly.verts[(j + 1) % poly.vertCount]), neighbor == 0));
            }
        }
        return edges.ToArray();

        Vector3 Vertex(int i) => new(_data.verts[i * 3], _data.verts[i * 3 + 1], _data.verts[i * 3 + 2]);
    }

    private static RcVec3f Recast(Vector3 v) => new(v.X, v.Y, v.Z);
    private static Vector3 World(RcVec3f v) => new(v.X, v.Y, v.Z);
}
