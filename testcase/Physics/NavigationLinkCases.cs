using System.Diagnostics;
using System.Numerics;
using Toy3D.Core;
using Toy3D.Scenes;
using static Tests;

internal static class NavigationLinkCases
{
    public static void Run()
    {
        foreach (var mode in Enum.GetValues<NavigationMode>())
        {
            Islands(mode);
            foreach (int rate in new[] { 30, 60, 120 }) Traverse(mode, rate);
        }
        Walk();
    }

    private static Collider Box(SceneWorld world, Vector3 at, Vector3 size)
    {
        var floor = world.Add<Collider>(world.Create("Platform"));
        floor.Node.Transform.Position = at;
        floor.Size = size;
        return floor;
    }

    private static NavigationGrid Surface(SceneWorld world, float x, NavigationMode mode, int columns = 17)
    {
        var grid = world.Add<NavigationGrid>(world.Create("Surface"));
        grid.Node.Transform.Position = new(x, 0, 0);
        grid.CellSize = 0.25f;
        grid.Columns = columns;
        grid.Rows = 23;
        grid.Mode = mode;
        return grid;
    }

    private static NavigationLink Link(SceneWorld world, Vector3 start, Vector3 end)
    {
        var link = world.Add<NavigationLink>(world.Create("Departure"));
        link.Node.Transform.Position = start;
        link.Landing = world.Create("Arrival");
        link.Landing.Transform.Position = end;
        return link;
    }

    private static CharacterMotor Motor(SceneWorld world, Vector3 start)
    {
        var body = world.Create("Agent");
        body.Transform.Position = start;
        var motor = world.Add<CharacterMotor>(body);
        motor.PlayerInput = false;
        return motor;
    }

    private static EngineHost Play(SceneWorld scene, double dt)
    {
        var engine = new EngineHost(dt);
        engine.Add(new SceneSimulation(scene));
        engine.Start();
        return engine;
    }

    private static void Islands(NavigationMode mode)
    {
        using var scene = new SceneWorld();
        Box(scene, new(-3, -0.5f, 0), new(4.5f, 1, 7));
        Box(scene, new(3, -0.5f, 0), new(4.5f, 1, 7));
        var grid = Surface(scene, 0, mode, 41);
        var low = Link(scene, new(-1.5f, 0, 0), new(1.5f, 0, 0));
        low.Bidirectional = false;
        var high = Link(scene, new(-1.5f, 0, 2), new(1.5f, 0, 2));
        high.Cost = 4;
        var roof = Box(scene, new(0, 2.4f, 0), new(1, 0.2f, 1));
        roof.Layer = 2;
        roof.Enabled = false;
        var a = new Vector3(-4, 0.9f, 0);
        var b = new Vector3(4, 0.9f, 0);
        var motor = Motor(scene, a);
        using var copy = SceneWorld.Deserialize(scene.Serialize());
        var saved = copy.Find<GameObject>(low.Node.Id)!.Get<NavigationLink>()!;
        Check(saved.Landing!.Id == low.Landing!.Id && !saved.Bidirectional && saved.Motion == LinkMotion.Jump);
        const double dt = 1.0 / 60;
        using var host = Play(scene, dt);
        var map = scene.Navigation;
        List<Vector3> path = [];
        List<NavigationCrossing> steps = [];
        bool Route() => map.FindPath(a, b, path, steps, motor);
        Check(!grid.FindPath(a, b, path));
        Check(map.Surfaces == 1 && map.Connections == 3);
        Check(Route() && steps.Count == 1 && steps[0].Link == low);
        Check(map.FindPath(b, a, path, steps, motor) && steps.Single().Link == high);
        high.Enabled = false;
        host.Tick(dt);
        Check(!map.FindPath(b, a, path, steps, motor) && steps.Count == 0 && path.Count == 0);
        Check(Route());
        int revision = map.Revision;
        low.Bidirectional = true;
        host.Tick(dt);
        Check(map.Revision > revision && map.FindPath(b, a, path, steps, motor) && steps[0].Start.X > 0);
        motor.JumpHeight = 0.1f;
        Check(!Route() && map.FindPath(a, b, path, steps));
        motor.JumpHeight = 1.2f;
        low.Motion = LinkMotion.Walk;
        host.Tick(dt);
        Check(!Route(), "A walk link cannot cross a hole");
        low.Motion = LinkMotion.Jump;
        roof.Enabled = true;
        host.Tick(dt);
        Check(!Route(), "An obstructed flight must be rejected");
        high.Enabled = true;
        host.Tick(dt);
        Check(Route() && steps[0].Link == high, "Use the unobstructed alternate");
        roof.Enabled = false;
        host.Tick(dt);
        Check(Route() && steps[0].Link == low);
        low.Cost = 12;
        host.Tick(dt);
        Check(Route() && steps[0].Link == high, "Longer cheaper route");
        low.Cost = 1;
        high.Enabled = false;
        low.Landing.Transform.Position = new(1.5f, 5, 0);
        host.Tick(dt);
        Check(!Route() && map.Connections == 0, "Invalid landing height");
        low.Landing.Transform.Position = new(1.5f, 0, 0);
        host.Tick(dt);
        Check(Route());
        revision = map.Revision;
        grid.Bake();
        host.Tick(dt);
        Check(map.Revision > revision && Route());
        scene.Delete(low.Landing);
        host.Tick(dt);
        Check(low.Landing == null && !Route() && map.Connections == 0);
        low.Cost = float.NaN;
        Reject<InvalidDataException>(() => scene.Validate());
        low.Cost = 1;
        host.Dispose();
        Check(!Route() && map.Connections == 0 && map.Surfaces == 0);
    }

    private static void Traverse(NavigationMode mode, int rate)
    {
        using var scene = new SceneWorld();
        var other = mode == NavigationMode.Grid ? NavigationMode.Polygons : NavigationMode.Grid;
        Box(scene, new(-6, -0.5f, 0), new(4.5f, 1, 7));
        Box(scene, new(0, -0.2f, 0), new(4.5f, 1, 7));
        Box(scene, new(6, -0.5f, 0), new(4.5f, 1, 7));
        var first = Surface(scene, -6, mode);
        var middle = Surface(scene, 0, other);
        var last = Surface(scene, 6, mode);
        var enter = Link(scene, new(-4.5f, 0, 0), new(-1.5f, 0.3f, 0));
        var leave = Link(scene, new(1.5f, 0.3f, 0), new(4.5f, 0, 0));
        enter.FromSurface = first.Node;
        enter.ToSurface = middle.Node;
        leave.FromSurface = middle.Node;
        leave.ToSurface = last.Node;
        var a = new Vector3(-7, 0.9f, 0.75f);
        var b = new Vector3(7, 0.9f, -0.75f);
        var motor = Motor(scene, a);
        var agent = scene.Add<NavigationAgent>(motor.Node);
        agent.Destination = b;
        agent.StopDistance = 0.16f;
        agent.RepathSeconds = 0.1f;
        double dt = 1.0 / rate;
        using var engine = Play(scene, dt);
        var map = scene.Navigation;
        List<Vector3> path = [];
        List<NavigationCrossing> links = [];
        bool Plan() => map.FindPath(a, b, path, links, motor, (float)dt);
        Check(map.Surfaces == 3 && map.Connections == 4 && Plan());
        Check(links.Count == 2 && links[0].Link == enter && links[1].Link == leave);
        foreach (var link in links)
        {
            Check(link.StartIndex >= 0 && path[link.StartIndex] == link.Start && path[link.StartIndex + 1] == link.End);
            Check(link.Start.X < link.End.X);
        }
        if (rate == 60)
        {
            for (int i = 0; i < 8; i++) Check(Plan());
            long stamp = Stopwatch.GetTimestamp(), before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 512; i++) Check(Plan());
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"[Link path] {mode} → {other} → {mode}, {Stopwatch.GetElapsedTime(stamp).TotalMicroseconds / 512:F2} us/query, {bytes} B for 512 routes");
            Check(bytes == 0);
        }
        leave.Enabled = false;
        engine.Tick(dt);
        Check(agent.State == AgentState.Blocked && !Plan());
        leave.Enabled = true;
        bool airborne = false;
        float previousX = a.X, top = 0;
        for (int i = 0; i < 8 * rate; i++)
        {
            engine.Tick(dt);
            var position = motor.Node.World.Translation;
            top = Math.Max(top, position.Y);
            Check(Math.Abs(position.X - previousX) <= motor.Speed * dt + 0.001f, "Motor teleported");
            Check(position.Y >= 0.89f, "Fell through a gap");
            previousX = position.X;
            if (agent.Traversing && !motor.Grounded) airborne = true;
            if (agent.State == AgentState.Arrived) break;
        }
        Check(airborne && top > 2 && agent.CompletedLinks == 2 && agent.State == AgentState.Arrived && motor.Grounded,
            $"{mode} {rate} Hz, {agent.State} at {motor.Node.World.Translation}, top {top}, links {agent.CompletedLinks}");
        agent.Destination = a;
        for (int i = 0; i < 8 * rate && agent.CompletedLinks < 4; i++) engine.Tick(dt);
        Check(agent.CompletedLinks == 4, "Reverse traversal");
    }

    private static void Walk()
    {
        using var world = new SceneWorld();
        Box(world, new(0, -0.5f, 0), new(12, 1, 8));
        Surface(world, -3, NavigationMode.Grid);
        Surface(world, 3, NavigationMode.Polygons);
        var walk = Link(world, new(-1.5f, 0, 0), new(1.5f, 0, 0));
        walk.Motion = LinkMotion.Walk;
        var motor = Motor(world, new(-3, 0.9f, 0));
        var agent = world.Add<NavigationAgent>(motor.Node);
        agent.Destination = new(4, 0.9f, 0);
        using var host = Play(world, 1.0 / 60);
        for (int i = 0; i < 160; i++)
        {
            host.Tick(1.0 / 60);
            Check(motor.Grounded && motor.Node.World.Translation.Y < 0.92f);
        }
        Check(agent.State == AgentState.Arrived && agent.CompletedLinks == 1);
    }
}
