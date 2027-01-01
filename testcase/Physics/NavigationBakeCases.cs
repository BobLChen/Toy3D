using System.Diagnostics;
using System.Numerics;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class NavigationBakeCases
{
    private const double Step = 1.0 / 60;

    public static void Run()
    {
        foreach (var mode in Enum.GetValues<NavigationMode>())
        {
            Doors(mode);
            Compare(mode);
        }
        OuterTile();
        NavigationHeightfieldCases.Run();
    }

    private static Collider Box(SceneWorld world, Vector3 point, Vector3 size, int layer = 0)
    {
        var shape = world.Add<Collider>(world.Create("Box"));
        shape.Node.Transform.Position = point;
        shape.Layer = layer;
        shape.Size = size;
        return shape;
    }

    private static NavigationGrid Grid(SceneWorld world, int size, NavigationMode mode)
    {
        var grid = world.Add<NavigationGrid>(world.Create("Surface"));
        grid.Columns = grid.Rows = size;
        grid.CellSize = 0.25f;
        grid.Mode = mode;
        return grid;
    }

    private static EngineHost Play(SceneWorld scene)
    {
        var host = new EngineHost();
        host.Add(new SceneSimulation(scene));
        host.Start();
        return host;
    }

    private static void Doors(NavigationMode mode)
    {
        using var scene = new SceneWorld();
        Box(scene, new(0, -0.5f, 0), new(64, 1, 64));
        // The doorway falls exactly on four tile borders. The agent starts before the surface.
        var actor = scene.Create("Walker");
        actor.Transform.Position = new(-6, 0.9f, 0);
        scene.Add<CharacterMotor>(actor).PlayerInput = false;
        var agent = scene.Add<NavigationAgent>(actor);
        agent.Destination = new(6, 0.9f, 0);
        agent.RepathSeconds = 60;
        var grid = Grid(scene, 128, mode);
        grid.RebuildSeconds = 0.01f;
        Box(scene, new(0, 1, 9), new(0.4f, 2, 16), 1);
        Box(scene, new(0, 1, -9), new(0.4f, 2, 16), 1);
        var door = Box(scene, new(0, 1, 0), new(0.4f, 2, 2), 1);
        var irrelevant = Box(scene, new(1, 1, 1), Vector3.One, 4);
        using var host = Play(scene);
        Check(grid.LastSampled == 128 * 128 && grid.TileCount == (mode == NavigationMode.Grid ? 0 : 16));
        host.Tick(Step);
        Check(agent.State == AgentState.Blocked && grid.LastSampled == 0);
        int revision = scene.Navigation.Revision;
        irrelevant.Node.Transform.Position += Vector3.UnitX;
        door.Enabled = false;
        // Disabled colliders drop out of queries before the next PhysX simulation step.
        host.Tick(Step);
        Check(agent.State == AgentState.Patrol && scene.Navigation.Revision > revision);
        Check(grid.LastSampled is > 0 and < 160 && grid.LastChanged > 0, $"{mode} {grid.LastSampled} columns, {grid.LastChanged} changed");
        Check(grid.LastRebuiltTiles == (mode == NavigationMode.Grid ? 0 : 4));
        host.Tick(Step);
        Check(grid.LastSampled == 0);
        var path = new List<Vector3>();
        Check(grid.FindPath(actor.World.Translation, agent.Destination, path));
        revision = grid.Revision;
        door.Enabled = true;
        door.IsTrigger = true;
        host.Tick(Step);
        host.Tick(Step);
        Check(grid.LastSampled == 0 && grid.Revision == revision);
        door.IsTrigger = false;
        host.Tick(Step);
        host.Tick(Step);
        Check(agent.State == AgentState.Blocked && grid.Revision == revision + 1);
        Check(!grid.FindPath(actor.World.Translation, agent.Destination, path) && path.Count == 0);
        scene.Delete(door.Node);
        host.Tick(Step);
        host.Tick(Step);
        Check(agent.State == AgentState.Patrol && grid.FindPath(actor.World.Translation, agent.Destination, path));
        grid.Radius += 0.03f;
        Check(!grid.FindPath(actor.World.Translation, agent.Destination, path));
        grid.BakeChanges();
        Check(grid.LastSampled == grid.Columns * grid.Rows && grid.LastRebuiltTiles == grid.TileCount);
        grid.Node.Transform.Position += new Vector3(0.1f, 0, 0);
        grid.BakeChanges();
        Check(grid.LastSampled == grid.Columns * grid.Rows);
        grid.GroundLayers = 0;
        grid.BakeChanges();
        Check(grid.Walkable == 0 && grid.PolygonCount == 0 && grid.Edges.IsEmpty);
        grid.Columns = 0;
        Reject<InvalidDataException>(grid.BakeChanges);
    }

    private static void Compare(NavigationMode mode)
    {
        using var scene = new SceneWorld();
        Box(scene, new(0, -0.5f, 0), new(80, 1, 80));
        var incremental = Grid(scene, 97, mode);
        var reference = Grid(scene, 97, mode);
        incremental.Levels = reference.Levels = 2;
        var deck = Box(scene, new(0, 3, 1), new(8, 0.2f, 3));
        var wall = Box(scene, new(1, 1, 1), new(1, 2, 3), 1);
        wall.Center = new(0.35f, 0, 0.15f);
        scene.Add<RigidBody>(wall.Node).IsKinematic = true;
        var random = new Random(9381);
        using var engine = Play(scene);
        List<Vector3> route = [], control = [];
        long fullTicks = 0, deltaTicks = 0, fullBytes = 0, deltaBytes = 0;
        int columns = 0, tiles = 0;
        const int moves = 48;
        for (int k = 0; k < moves; ++k)
        {
            float Next() => random.NextSingle() * 20 - 10;
            if (k % 6 == 0) deck.Node.Transform.Position += new Vector3(0.25f, 0, -0.25f);
            wall.Shape = (ColliderShape)(k / 8 % 3);
            wall.Node.Transform.Position = new(Next(), 1, Next());
            wall.Node.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(Next(), Next(), 0);
            wall.Node.Transform.Scale = new(1, 1 + k % 3 * 0.25f, 0.75f);
            wall.Layer = k % 7 == 0 ? 3 : 1;
            engine.Tick(Step);
            long start = Stopwatch.GetTimestamp(), bytes = GC.GetAllocatedBytesForCurrentThread();
            incremental.BakeChanges();
            deltaTicks += Stopwatch.GetTimestamp() - start;
            deltaBytes += GC.GetAllocatedBytesForCurrentThread() - bytes;
            start = Stopwatch.GetTimestamp();
            bytes = GC.GetAllocatedBytesForCurrentThread();
            reference.Bake();
            fullTicks += Stopwatch.GetTimestamp() - start;
            fullBytes += GC.GetAllocatedBytesForCurrentThread() - bytes;
            columns += incremental.LastSampled;
            tiles += incremental.LastRebuiltTiles;
            Check(incremental.LastSampled < 2000);
            Check(incremental.Walkable == reference.Walkable, $"Move {k} count mismatch");
            Check(incremental.PolygonCount == reference.PolygonCount);
            Check(incremental.Edges.Length == reference.Edges.Length);
            for (int q = 0; q < 10; q++)
            {
                var a = new Vector3(Next(), 0.9f, Next());
                var b = new Vector3(Next(), 0.9f, Next());
                bool reached = incremental.FindPath(a, b, route);
                Check(reached == reference.FindPath(a, b, control), $"Move {k} route from {a} to {b}");
                if (reached)
                {
                    Check(route[0] == control[0] && route[^1] == control[^1]);
                    if (mode == NavigationMode.Grid) Check(route.SequenceEqual(control));
                }
            }
        }
        static double Ms(long ticks) => ticks * 1000d / Stopwatch.Frequency / moves;
        Console.WriteLine($"[Bake] {mode} · {moves} moves · columns {columns / (float)moves:F1}/9409 · " +
            $"tiles {tiles / (float)moves:F1}/{incremental.TileCount} · partial {Ms(deltaTicks):F3} ms, {deltaBytes / moves} B · " +
            $"full {Ms(fullTicks):F3} ms, {fullBytes / moves} B");
        int rev = incremental.Revision;
        incremental.BakeChanges();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int n = 0; n < 1024; ++n) incremental.BakeChanges();
        long idle = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(incremental.Revision == rev && incremental.LastRebuiltTiles == 0 && incremental.LastSampled == 0);
        Console.WriteLine($"[Bake] {mode} · {idle} B for 1,024 unchanged updates");
        Check(idle == 0);
    }

    private static void OuterTile()
    {
        using var scene = new SceneWorld();
        Box(scene, new(0, -0.5f, 0), new(80, 1, 80));
        var grid = Grid(scene, 256, NavigationMode.Polygons);
        var wall = Box(scene, new(27, 1, 27), new(1, 2, 1), 1);
        wall.Enabled = false;
        using var host = Play(scene);
        List<Vector3> path = [];
        var start = new Vector3(-27, 0.9f, -27);
        var end = new Vector3(27, 0.9f, 27);
        Check(grid.TileCount == 64 && grid.FindPath(start, end, path));
        for (int i = 0; i < 24; i++)
        {
            wall.Enabled = !wall.Enabled;
            host.Tick(Step);
            grid.BakeChanges();
            Check(grid.LastRebuiltTiles == 1 && grid.LastSampled is > 0 and < 128);
            Check(grid.FindPath(start, end, path) != wall.Enabled);
        }
        var cover = Box(scene, new(0, 1, 0), new(68, 2, 68), 1);
        host.Tick(Step);
        grid.BakeChanges();
        Check(grid.Walkable == 0 && grid.PolygonCount == 0 && grid.LastRebuiltTiles == 64);
        Check(!grid.FindPath(start, end, path));
        scene.Delete(cover.Node);
        host.Tick(Step);
        grid.BakeChanges();
        Check(grid.LastRebuiltTiles == 64 && grid.FindPath(start, end, path));
    }
}
