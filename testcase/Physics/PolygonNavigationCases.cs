using System.Diagnostics;
using System.Numerics;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class PolygonNavigationCases
{
    public static void Run()
    {
        using var scene = new SceneWorld();
        var floor = scene.Add<Collider>(scene.Create("Floor"));
        floor.Node.Transform.Position = new(0, -0.5f, 0);
        floor.Size = new(32, 1, 32);
        var grid = scene.Add<NavigationGrid>(scene.Create("Nav"));
        grid.Columns = grid.Rows = 81;
        grid.CellSize = 0.25f;
        grid.Mode = NavigationMode.Polygons;
        var pillars = new List<Collider>();
        for (int i = -3; i <= 3; ++i)
        {
            var wall = scene.Add<Collider>(scene.Create("Wall"));
            wall.Layer = 1;
            wall.Size = new(0.5f, 2, 7);
            wall.Node.Transform.Position = new(i * 2, 1, i % 2 == 0 ? -2 : 2);
            pillars.Add(wall);
        }
        using var engine = new EngineHost();
        engine.Add(new SceneSimulation(scene));
        engine.Start();
        var path = new List<Vector3>();
        var start = new Vector3(-8, 0.9f, 0);
        var end = new Vector3(8, 0.9f, 0);
        Check(grid.PolygonCount > 0 && grid.PolygonCount < grid.Walkable / 4);
        Check(grid.Edges.ToArray().Any(e => e.Boundary) && grid.Edges.ToArray().Any(e => !e.Boundary));
        Check(grid.FindPath(start, end, path) && path.Count >= 4);
        Check(Vector3.Distance(path[0], start with { Y = 0 }) < 0.01f);
        Check(Vector3.Distance(path[^1], end with { Y = 0 }) < 0.01f);
        Check(!grid.FindPath(new(float.NaN), end, path) && path.Count == 0);
        Check(!grid.FindPath(start, default, path) && path.Count == 0);
        Check(!grid.FindPath(start, new(500, 0, 0), path));
        Check(grid.FindPath(start, start, path) && path.Count == 1);

        var random = new Random(3019);
        var capsule = QueryShape.Capsule(grid.Radius, grid.Clearance);
        for (int i = 0; i < 512; ++i)
        {
            var a = start with { Z = 18 * random.NextSingle() - 9 };
            var b = end with { Z = 18 * random.NextSingle() - 9 };
            if (i % 2 == 0) (a, b) = (b, a);
            Check(grid.FindPath(a, b, path) && path.Count >= 2, $"No path between {a} and {b}");
            for (int n = 1; n < path.Count; ++n)
            {
                var origin = path[n - 1] + Vector3.UnitY * 0.91f;
                var delta = path[n] - path[n - 1];
                Check(delta.LengthSquared() > 0 && scene.Physics.Sweep(capsule, origin, delta, 2, false).IsEmpty,
                    $"Path intersects a wall at {origin} + {delta}.");
            }
        }

        foreach (var mode in new[] { NavigationMode.Polygons, NavigationMode.Grid })
        {
            if (grid.Mode != mode)
            {
                grid.Mode = mode;
                Check(!grid.FindPath(start, end, path));
                grid.Bake();
                Check(grid.PolygonCount == 0 && grid.Edges.IsEmpty);
            }
            for (int i = 0; i < 16; ++i) Check(grid.FindPath(start, end, path));
            const int requests = 1024;
            long before = GC.GetAllocatedBytesForCurrentThread(), t = Stopwatch.GetTimestamp();
            int points = 0;
            for (int i = 0; i < requests; ++i)
            {
                Check(grid.FindPath(start, end, path));
                points += path.Count;
            }
            var elapsed = Stopwatch.GetElapsedTime(t);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"[Path] {mode} cells={grid.Walkable}, polygons={grid.PolygonCount}, points={points / requests}, " +
                $"{elapsed.TotalMicroseconds / requests:F2} us/route, {bytes} B for {requests} queries");
        }

        grid.Mode = NavigationMode.Polygons;
        foreach (var wall in pillars) wall.Enabled = false;
        engine.Tick(1.0 / 60);
        grid.Bake();
        Check(grid.FindPath(start, end, path) && path.Count == 2);
        grid.GroundLayers = 0;
        grid.Bake();
        Check(grid.PolygonCount == 0 && grid.Walkable == 0 && grid.Edges.IsEmpty);
        Check(!grid.FindPath(start, end, path) && path.Count == 0);
        grid.Mode = (NavigationMode)999;
        Reject<InvalidDataException>(grid.Bake);
        engine.Dispose();
        Check(grid.PolygonCount == 0 && grid.Walkable == 0);
    }
}
