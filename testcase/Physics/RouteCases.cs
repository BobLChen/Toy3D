using System.Diagnostics;
using System.Numerics;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class RouteCases
{
    public static void Run()
    {
        const int count = 192, iterations = 64;
        using var scene = new SceneWorld();
        var floor = scene.Add<Collider>(scene.Create("Floor"));
        floor.Size = new(count * 4 + 4, 1, 6);
        floor.Node.Transform.Position = new((count - 1) * 2, -0.5f, 0);
        var grids = new NavigationGrid[count];
        var links = new NavigationLink[count - 1];
        var active = new List<ScriptComponent>();
        for (int i = 0; i < count; i++)
        {
            var grid = grids[i] = scene.Add<NavigationGrid>(scene.Create("Area"));
            grid.Node.Transform.Position = At(i);
            grid.Columns = grid.Rows = 5;
            active.Add(grid);
        }
        for (int i = 0; i < links.Length; i++)
        {
            links[i] = Add(i);
            Add(i).Cost = 2;
        }
        using var host = new EngineHost(1.0 / 60);
        host.Add(new SceneSimulation(scene));
        host.Start();
        var map = scene.Navigation;
        List<Vector3> points = [];
        List<NavigationCrossing> crossings = [];
        bool Find(bool reverse = false) => map.FindPath(At(reverse ? count - 1 : 0), At(reverse ? 0 : count - 1),
            points, crossings);
        Check(map.Surfaces == count && map.Connections == links.Length * 4 && Find());
        for (int i = 0; i < links.Length; i++)
        {
            Check(crossings[i].Link == links[i] && crossings[i].Destination == grids[i + 1]);
            Check(points[crossings[i].StartIndex] == crossings[i].Start && points[crossings[i].StartIndex + 1] == crossings[i].End);
        }
        MeasureRoutes("automatic");
        for (int i = 0; i < links.Length; i++)
        {
            links[i].FromSurface = grids[i].Node;
            links[i].ToSurface = grids[i + 1].Node;
        }
        map.Sync(active);
        MeasureRoutes("mixed");
        int target = count / 2;
        var direct = links[target];
        var alternate = (NavigationLink)active[active.IndexOf(direct) + 1];
        direct.Cost = 3;
        map.Sync(active);
        Check(Find() && crossings[target].Link == alternate);
        alternate.Bidirectional = false;
        map.Sync(active);
        Check(Find(true) && crossings[links.Length - target - 1].Link == direct);
        direct.ToSurface = grids[target - 1].Node;
        map.Sync(active);
        Check(!Find(true) && Find());
        direct.ToSurface = grids[target + 1].Node;
        map.Sync(active);
        Check(Find(true));
        var marker = direct.Landing!;
        marker.Transform.Position += Vector3.UnitY * 5;
        map.Sync(active);
        Check(!Find(true) && points.Count == 0 && crossings.Count == 0);
        marker.Transform.Position = At(target + 1);
        map.Sync(active);
        Check(Find(true));
        grids[target].Node.Transform.Position += Vector3.UnitZ;
        map.Sync(active);
        Check(!Find());
        grids[target].Node.Transform.Position = At(target);
        map.Sync(active);
        Check(Find());
        active.Remove(grids[target]);
        map.Sync(active);
        Check(!Find() && map.Surfaces == count - 1);
        active.Insert(target, grids[target]);
        map.Sync(active);
        Check(Find() && map.Surfaces == count);
        // Interrupt a refresh after changing the early links. A later successful
        // refresh must discard all stale edge numbers and cached path lengths.
        links[0].Bidirectional = false;
        direct.Cost = float.NaN;
        Reject<InvalidDataException>(() => map.Sync(active));
        Check(!Find() && points.Count == 0 && crossings.Count == 0);
        direct.Cost = 3;
        links[0].Bidirectional = true;
        map.Sync(active);
        Check(Find() && crossings[target].Link == alternate && Find(true));
        active.Remove(alternate);
        map.Sync(active);
        Check(Find() && crossings[target].Link == direct);
        active.Clear();
        map.Sync(active);
        Check(map.Connections == 0 && !Find() && points.Count == 0 && crossings.Count == 0);

        static Vector3 At(int i) => new(4 * i, 0, 0);

        NavigationLink Add(int i)
        {
            var link = scene.Add<NavigationLink>(scene.Create("Link"));
            link.Node.Transform.Position = At(i);
            link.Landing = scene.Create("End");
            link.Landing.Transform.Position = At(i + 1);
            active.Add(link);
            return link;
        }

        void MeasureRoutes(string mode)
        {
            map.Sync(active);
            Check(Find() && Find(true));
            int revision = map.Revision;
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < iterations; i++) map.Sync(active);
            long middle = Stopwatch.GetTimestamp();
            for (int i = 0; i < iterations; i++)
                if (!Find(i % 2 != 0) || crossings.Count != links.Length) throw new InvalidOperationException();
            long end = Stopwatch.GetTimestamp();
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Check(map.Revision == revision);
            Console.WriteLine($"[Routes] {mode}, {map.Surfaces} surfaces / {map.Connections} links x {iterations}, " +
                $"sync {Stopwatch.GetElapsedTime(start, middle).TotalMilliseconds:F2} ms, " +
                $"query {Stopwatch.GetElapsedTime(middle, end).TotalMilliseconds:F2} ms / {bytes} B");
        }
    }
}
