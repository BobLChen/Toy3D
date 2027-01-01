using System.Numerics;
using DotRecast.Core;
using DotRecast.Core.Numerics;
using DotRecast.Recast;
using Toy3D.Scenes;
using static Tests;

internal static class NavigationHeightfieldCases
{
    private const float Unit = .005f;

    public static void Run()
    {
        using var scene = new SceneWorld();
        var grid = scene.Add<NavigationGrid>(scene.Create("Field"));
        var random = new Random(238);
        int tiles = 0, samples = 0;
        long direct = 0, reference = 0;
        foreach (int layers in new[] { 1, 2, 4, 8 })
        foreach (var (columns, rows) in new[] { (2, 3), (31, 23), (32, 32), (33, 17), (65, 37) })
        {
            grid.Columns = columns;
            grid.Rows = rows;
            grid.Levels = layers;
            grid.CellSize = columns == 33 ? .1f : .625f;
            grid.MaxStep = layers switch { 1 => 0, 2 => .28f, 4 => 10, _ => 200 };
            grid.Clearance = layers == 4 ? .7f : 1.8f;
            var origin = new Vector3(-3.3f, -99.25f, .75f);
            int border = columns <= 32 && rows <= 32 ? 0 : 2;
            var heights = new float[columns * rows * layers];
            long setup = GC.GetAllocatedBytesForCurrentThread();
            using var buffer = new PolygonNavigation.TileBuffer(grid, border);
            direct += GC.GetAllocatedBytesForCurrentThread() - setup;
            // Reuse the same arrays with different densities, including after empty tiles.
            for (int pass = 0; pass < 5; pass++)
            {
                Array.Fill(heights, float.NaN);
                for (int column = 0; column < columns * rows; column++)
                {
                    int y = pass == 0 ? 39999 : 20000 + random.Next(-100, 100);
                    for (int layer = 0; layer < layers; ++layer)
                    {
                        if (pass != 2 && (pass == 0 || random.Next(4) != 0))
                            heights[column + layer * columns * rows] = origin.Y + y * Unit;
                        y -= pass == 3 ? random.Next(3) : random.Next(100, 500);
                    }
                }
                for (int z = 0; z * 32 < rows; ++z)
                for (int x = 0; x * 32 < columns; ++x)
                {
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    var expected = Reference(grid, heights, origin, border, x, z);
                    reference += GC.GetAllocatedBytesForCurrentThread() - before;
                    before = GC.GetAllocatedBytesForCurrentThread();
                    var actual = buffer.Build(heights, origin, x, z);
                    direct += GC.GetAllocatedBytesForCurrentThread() - before;
                    ++tiles;
                    Check((expected == null) == (actual == null));
                    if (expected == null || actual == null) continue;
                    Check(actual.width == expected.width && actual.height == expected.height &&
                        actual.spanCount == expected.spanCount && actual.borderSize == expected.borderSize);
                    Check(actual.bmin.Equals(expected.bmin) && actual.bmax.Equals(expected.bmax));
                    Check(actual.walkableHeight == expected.walkableHeight && actual.walkableClimb == expected.walkableClimb &&
                        actual.cs == expected.cs && actual.ch == expected.ch);
                    for (int i = 0; i < expected.cells.Length; ++i)
                        Check(expected.cells[i].index == actual.cells[i].index && expected.cells[i].count == actual.cells[i].count);
                    for (int i = 0; i < expected.spanCount; ++i)
                    {
                        var a = actual.spans[i];
                        var b = expected.spans[i];
                        Check(a.y == b.y && a.h == b.h && a.reg == b.reg && a.con == b.con &&
                            actual.areas[i] == expected.areas[i]);
                    }
                    samples += expected.spanCount;
                }
            }
            Reject<ArgumentException>(() => buffer.Build(heights.AsSpan(1), origin, 0, 0));
            buffer.Dispose();
            Reject<ObjectDisposedException>(() => buffer.Build(heights, origin, 0, 0));
        }
        Console.WriteLine($"[Heightfield] {tiles} tiles, {samples} intervals, {direct} B with reused buffer vs {reference} B via rasterizer");
        Check(direct < reference / 16);
    }

    // Keep the previous Recast rasterization pipeline as an independent reference.
    private static RcCompactHeightfield? Reference(NavigationGrid grid, float[] heights, Vector3 origin, int border, int tx, int tz)
    {
        float size = grid.CellSize;
        int x0 = tx * 32 - border, z0 = tz * 32 - border;
        int w = Math.Min(grid.Columns, 32) + 2 * border, h = Math.Min(grid.Rows, 32) + 2 * border;
        var lower = origin + new Vector3(x0 * size, 0, z0 * size);
        var upper = lower + new Vector3(w * size, 200 + Unit * 2, h * size);
        var field = new RcHeightfield(w, h, Recast(lower), Recast(upper), size, Unit, border);
        bool filled = false;
        for (int z = Math.Max(0, z0); z < Math.Min(grid.Rows, z0 + h); z++)
        for (int x = Math.Max(0, x0); x < Math.Min(grid.Columns, x0 + w); x++)
        for (int i = x + z * grid.Columns; i < heights.Length; i += grid.Columns * grid.Rows)
        {
            if (!float.IsFinite(heights[i])) continue;
            int y = Math.Max(1, (int)MathF.Round((heights[i] - lower.Y) / Unit));
            if (!RcRasterizations.AddSpan(field, x - x0, z - z0, y - 1, y, RcRecast.RC_WALKABLE_AREA, 0))
                throw new InvalidDataException("Could not rasterize reference column.");
            filled = true;
        }
        if (!filled) return null;
        int clearance = Math.Max(1, (int)MathF.Ceiling(grid.Clearance / Unit) - 1);
        int step = (int)MathF.Floor(grid.MaxStep / Unit + .0001f);
        return RcCompacts.BuildCompactHeightfield(new RcContext(), clearance, step, field);

        static RcVec3f Recast(Vector3 v) => new(v.X, v.Y, v.Z);
    }
}
