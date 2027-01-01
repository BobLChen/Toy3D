using System.Diagnostics;
using System.Numerics;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class GridSearchCases
{
    public static void Run()
    {
        Large();
        Reference();
    }

    private static NavigationGrid Floor(SceneWorld world, int width)
    {
        var floor = world.Add<Collider>(world.Create("Floor"));
        floor.Node.Transform.Position = new(0, -0.5f, 0);
        floor.Size = new(width + 2, 1, width + 2);
        var grid = world.Add<NavigationGrid>(world.Create("Grid"));
        grid.Columns = grid.Rows = width;
        grid.CellSize = 1;
        return grid;
    }

    private static void Large()
    {
        using var world = new SceneWorld();
        var grid = Floor(world, 256);
        grid.Levels = 8;
        using var host = new EngineHost();
        host.Add(new SceneSimulation(world));
        long before = GC.GetAllocatedBytesForCurrentThread();
        host.Start();
        long baked = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(grid.Walkable == 65536);
        var path = new List<Vector3>(512);
        var point = new Vector3(0.5f, 0.9f, 0.5f);
        Check(grid.FindPath(point, point, path) && path.Count == 1);
        before = GC.GetAllocatedBytesForCurrentThread();
        Check(grid.FindPath(point, point + Vector3.UnitX * 2, path) && path.Count == 3);
        long first = GC.GetAllocatedBytesForCurrentThread() - before;
        for (int i = 0; i < 64; i++) Short(i);
        const int count = 8192;
        before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++) Short(i);
        long end = Stopwatch.GetTimestamp();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Grid] 256x256x8, startup {baked} B, first search {first} B, " +
            $"{count} local routes {Stopwatch.GetElapsedTime(start, end).TotalMilliseconds:F2} ms / {bytes} B");
        Check(grid.FindPath(new(-127.5f, 0, -127.5f), new(127.5f, 0, 127.5f), path) && path.Count == 256);
        grid.Columns = 64;
        grid.Levels = 1;
        grid.Bake();
        Check(grid.FindPath(point, point - Vector3.UnitZ, path) && path.Count == 2);
        host.Dispose();
        Check(!grid.FindPath(point, point, path) && path.Count == 0);

        void Short(int index)
        {
            var from = new Vector3(index * 71 % 248 - 123.5f, 0, index * 53 % 250 - 124.5f);
            if (!grid.FindPath(from, from + Vector3.UnitX * 2, path) || path.Count != 3 || path[1].X != from.X + 1)
                throw new InvalidOperationException("Unexpected short route.");
        }
    }

    private static void Reference()
    {
        using var world = new SceneWorld();
        const int width = 32;
        var grid = Floor(world, width);
        var random = new Random(9921);
        for (int i = 0; i < 176; i++)
        {
            var obstacle = world.Add<Collider>(world.Create("Block"));
            obstacle.Layer = 1;
            obstacle.Size = new(0.5f, 2, 0.5f);
            obstacle.Node.Transform.Position = Point(random.Next(width * width)) + Vector3.UnitY;
        }
        using var host = new EngineHost();
        host.Add(new SceneSimulation(world));
        host.Start();
        var open = new bool[width * width];
        var cost = new double[open.Length];
        var queue = new PriorityQueue<int, double>();
        var path = new List<Vector3>();
        for (int i = 0; i < open.Length; i++) open[i] = grid.TryFloor(Point(i), out _);
        Check(grid.Walkable > 0 && grid.Walkable < open.Length);
        for (int i = 0; i < 512; i++)
        {
            int from = random.Next(open.Length);
            int to = i % 3 == 0 ? (from + 1) % open.Length : random.Next(open.Length);
            double expected = Distance(from, to);
            bool found = grid.FindPath(Point(from), Point(to), path);
            Check(found == double.IsFinite(expected));
            if (!found) { Check(path.Count == 0); continue; }
            double length = 0;
            Check(Vector3.Distance(path[0], Point(from)) < 0.001f && Vector3.Distance(path[^1], Point(to)) < 0.001f);
            for (int n = 1; n < path.Count; n++)
            {
                var step = Vector3.Distance(path[n], path[n - 1]);
                Check(step is >= 1 and <= 1.415f);
                length += step;
            }
            Check(Math.Abs(expected - length) < 0.0001);
        }

        static Vector3 Point(int index) => new(index % width - 15.5f, 0, index / width - 15.5f);

        double Distance(int from, int to)
        {
            if (!open[from] || !open[to]) return double.PositiveInfinity;
            Array.Fill(cost, double.PositiveInfinity);
            queue.Clear();
            cost[from] = 0;
            queue.Enqueue(from, 0);
            while (queue.TryDequeue(out int cell, out double value))
            {
                if (cell == to) return value;
                if (value > cost[cell]) continue;
                int x = cell % width, y = cell / width;
                for (int u = Math.Max(0, x - 1); u <= Math.Min(width - 1, x + 1); u++)
                for (int v = Math.Max(0, y - 1); v <= Math.Min(width - 1, y + 1); v++)
                {
                    int next = v * width + u;
                    if (!open[next] || !open[y * width + u] || !open[v * width + x]) continue;
                    double candidate = value + (u != x && v != y ? Math.Sqrt(2) : 1);
                    if (cost[next] <= candidate) continue;
                    cost[next] = candidate;
                    queue.Enqueue(next, candidate);
                }
            }
            return double.PositiveInfinity;
        }
    }
}
