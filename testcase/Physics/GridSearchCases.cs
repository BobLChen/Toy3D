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
        Reference(false, 0);
        Reference(true, 0);
        Reference(true, 0.3f);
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
        Check(first == 0);
        for (int i = 0; i < 64; i++) Short(i);
        const int count = 8192;
        before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++) Short(i);
        long end = Stopwatch.GetTimestamp();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Grid] 256x256x8, startup {baked} B, first search {first} B, " +
            $"{count} local routes {Stopwatch.GetElapsedTime(start, end).TotalMilliseconds:F2} ms / {bytes} B");
        Check(bytes == 0);
        Check(grid.FindPath(new(-127.5f, 0, -127.5f), new(127.5f, 0, 127.5f), path) && path.Count == 256);
        const int routes = 64;
        for (int i = 0; i < routes; i++) Across(i);
        before = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        for (int i = 0; i < routes; i++) Across(i);
        end = Stopwatch.GetTimestamp();
        bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Grid] {routes} long open routes in eight octants " +
            $"{Stopwatch.GetElapsedTime(start, end).TotalMilliseconds:F2} ms / {bytes} B");
        Check(bytes == 0);
        grid.Columns = 64;
        grid.Levels = 1;
        grid.Bake();
        Check(grid.FindPath(point, point - Vector3.UnitZ, path) && path.Count == 2);
        host.Dispose();
        Check(!grid.FindPath(point, point, path) && path.Count == 0);

        void Across(int index)
        {
            int x = (index & 1) == 0 ? -1 : 1;
            int z = (index & 2) == 0 ? -1 : 1;
            int minor = 16 + 27 * (index / 8);
            int dx = x * ((index & 4) == 0 ? 255 : minor);
            int dz = z * ((index & 4) == 0 ? minor : 255);
            var a = new Vector3(x * -127.5f, 0, z * -127.5f);
            var b = a + new Vector3(dx, 0, dz);
            if (!grid.FindPath(a, b, path) || path.Count != 256 || path[0] != a || path[^1] != b)
                throw new InvalidOperationException("Unexpected long route.");
            int diagonals = 0;
            for (int i = 1; i < path.Count; i++)
            {
                var step = path[i] - path[i - 1];
                if (step.X * x is not (0 or 1) || step.Z * z is not (0 or 1) || step == default || step.Y != 0)
                    throw new InvalidOperationException("Unexpected movement.");
                if (step.X != 0 && step.Z != 0) diagonals++;
            }
            if (diagonals != minor) throw new InvalidOperationException("The open route was not optimal.");
        }

        void Short(int index)
        {
            var from = new Vector3(index * 71 % 248 - 123.5f, 0, index * 53 % 250 - 124.5f);
            if (!grid.FindPath(from, from + Vector3.UnitX * 2, path) || path.Count != 3 || path[1].X != from.X + 1)
                throw new InvalidOperationException("Unexpected short route.");
        }
    }

    private static void Reference(bool steps, float offset)
    {
        using var world = new SceneWorld();
        const int width = 32;
        var grid = Floor(world, width);
        grid.Node.Transform.Position = new(offset, 0, 0);
        var random = new Random(9921);
        if (steps)
        {
            for (int i = 0; i < width * width; i++)
            {
                if (random.Next(3) != 0) continue;
                var step = world.Add<Collider>(world.Create("Step"));
                float height = random.Next(1, 4) * 0.25f;
                step.Size = new(0.8f, height, 0.8f);
                step.Node.Transform.Position = Point(i) + Vector3.UnitY * (height / 2);
            }
        }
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
        var floor = new Vector3[open.Length];
        var cost = new double[open.Length];
        var queue = new PriorityQueue<int, double>();
        var path = new List<Vector3>();
        for (int i = 0; i < open.Length; i++) open[i] = grid.TryFloor(Point(i) + Vector3.UnitY, out floor[i]);
        Check(!steps || floor.Any(p => p.Y > 0.5f));
        Check(grid.Walkable > 0 && grid.Walkable < open.Length);
        int climbs = 0;
        for (int i = 0; i < 512; i++)
        {
            int from = random.Next(open.Length);
            int to = i % 3 == 0 ? (from + 1) % open.Length : random.Next(open.Length);
            double expected = Distance(from, to);
            bool found = grid.FindPath(Point(from), Point(to), path);
            Check(found == double.IsFinite(expected));
            if (!found) { Check(path.Count == 0); continue; }
            double length = 0;
            Check(Vector3.Distance(path[0], floor[from]) < 0.001f && Vector3.Distance(path[^1], floor[to]) < 0.001f);
            for (int n = 1; n < path.Count; n++)
            {
                var step = Vector3.Distance(path[n], path[n - 1]);
                int a = Index(path[n - 1]), b = Index(path[n]);
                Check(step is >= 0.999f and <= 1.45f && Allowed(a, b));
                if (path[n].Y - path[n - 1].Y > 0.1f) climbs++;
                length += step;
            }
            Check(Math.Abs(expected - length) < 0.0001);
        }

        Check(!steps || climbs > 0);

        Vector3 Point(int index) => new(offset - 15.5f + index % width, 0, index / width - 15.5f);
        int Index(Vector3 p) => (int)MathF.Round(p.X - offset + 15.5f) + width * (int)MathF.Round(p.Z + 15.5f);
        bool Near(int a, int b) => open[b] && Math.Abs(floor[a].Y - floor[b].Y) <= grid.MaxStep;
        bool Allowed(int a, int b)
        {
            int c = a / width * width + b % width, d = b / width * width + a % width;
            return Near(a, b) && Near(a, c) && Near(b, c) && Near(a, d) && Near(b, d);
        }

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
                    if (!Allowed(cell, next)) continue;
                    double candidate = value + Vector3.Distance(floor[cell], floor[next]);
                    if (cost[next] <= candidate) continue;
                    cost[next] = candidate;
                    queue.Enqueue(next, candidate);
                }
            }
            return double.PositiveInfinity;
        }
    }
}
