using System.Diagnostics;
using System.Numerics;
using Toy3D.Assets;
using Toy3D.Core.Geometry;
using Toy3D.Rendering;
using Toy3D.Scenes;
using static Tests;

internal static class ExtractionCases
{
    internal static void Run()
    {
        using var assets = new AssetManager();
        using var frame = new SceneFrame(assets);
        using var world = new SceneWorld();
        const int empty = 32768, count = 64, repeats = 64;
        for (int i = 0; i < empty; ++i) world.Create("Joint");
        var material = world.CreateMaterial("Shared");
        for (int i = 0; i < count; ++i)
            world.CreateMesh(Primitive.Cube, material).Transform.Position = new(0, 0, -10);
        world.Add<Camera>(world.Create("Camera"));
        world.Add<Coast>(world.Create("World"));
        world.Add<LocalLight>(world.Create("Key")).Range = 20;
        for (int i = 0; i < 6; ++i) frame.Build(world, 1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < repeats; ++i) frame.Build(world, 1);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds / repeats;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Extraction] {empty} empty nodes, {count} meshes, {ms:F4} ms/frame, {bytes} B for {repeats}");
        Check(frame.OpaqueCount == count && frame.LocalLightCount == 1 && bytes == 0);
        Edits(frame);
        FollowPlayers(frame);
        EntityRenderingCases.Extraction();
        FrameLifecycleCases.Run();
    }

    private static void FollowPlayers(SceneFrame frame)
    {
        using var world = new SceneWorld();
        world.Settings.MainCamera = world.Add<Camera>(world.Create("Camera"));
        frame.SplitOverride = SplitLayout.SideBySide;
        var car = world.Create("Vehicle");
        car.Transform.Position = new(3, 0, 0);
        var person = world.Create("Character");
        person.Transform.Position = new(5, 0, 0);
        world.Add<CharacterMotor>(person);
        world.Add<Vehicle>(car);
        var second = world.Add<CharacterMotor>(world.Create("Player two"));
        second.InputPlayer = 2;
        second.Node.Transform.Position = new(7, 0, 0);
        frame.Build(world, 1);
        Check(frame.ViewCount == 2 && frame.View(0).Camera.World.Translation.X == 3 &&
            frame.View(1).Camera.World.Translation.X == 7);
        var driver = world.Add<CharacterMotor>(car);
        driver.InputPlayer = 2;
        frame.Build(world, 1);
        Check(frame.ViewCount == 2 && frame.View(0).Camera.World.Translation.X == 5 &&
            frame.View(1).Camera.World.Translation.X == 3);
        driver.PlayerInput = false;
        frame.Build(world, 1);
        Check(frame.ViewCount == 2 && frame.View(0).Camera.World.Translation.X == 3);
        world.Delete(car);
        frame.Build(world, 1);
        Check(frame.ViewCount == 2 && frame.View(0).Camera.World.Translation.X == 5);
        frame.SplitOverride = null;
    }

    private static void Edits(SceneFrame frame)
    {
        using var world = new SceneWorld();
        var parent = world.Create("Parent");
        var early = world.Create("Early", parent);
        var late = world.Create("Late");
        early.Transform.Position = new(0, 0, 2);
        late.Transform.Position = new(0, 0, 4);
        var main = world.Add<Camera>(late);
        var coast = world.Add<Coast>(late);
        var sun = world.Add<DirectionalLight>(late);
        var lamp = world.Add<LocalLight>(late);
        var mesh = world.CreateMesh(Primitive.Cube);
        mesh.Transform.Position = new(0, 0, -6);
        frame.Build(world, 1);
        Check(frame.Camera.World == late.World && frame.Coast?.World == coast && frame.OpaqueCount == 1);
        var first = world.Add<Camera>(early);
        var other = world.Add<Coast>(early);
        var sky = world.Add<SunAndSky>(early);
        var ocean = world.Add<Ocean>(early);
        var key = world.Add<DirectionalLight>(early);
        key.Color = Vector3.UnitX;
        var light = world.Add<LocalLight>(early);
        frame.Build(world, 1);
        Check(frame.Camera.World == early.World && frame.Coast?.World == other && frame.Coast.Sky == sky &&
            frame.Coast.Ocean == ocean && frame.Scene.LightColor.Y == 0 && frame.Lights[0].Source == light);
        parent.Active = false;
        frame.Build(world, 1);
        Check(frame.Camera.World == late.World && frame.Coast?.World == coast && frame.Coast.Ocean == null &&
            frame.Scene.LightColor.Y == sun.Intensity && frame.Lights is [{ Source: var only }] && only == lamp);
        parent.Active = true;
        other.Enabled = false;
        key.Enabled = false;
        first.Enabled = false;
        light.Intensity = 0;
        mesh.Get<MeshFilter>()!.Enabled = false;
        frame.Build(world, 1);
        Check(frame.Camera.World == late.World && frame.Coast?.World == coast && frame.Coast.Ocean == ocean &&
            frame.OpaqueCount == 0 && frame.LocalLightCount == 1 && frame.Scene.LightColor.Y == 1);
        world.Settings.MainCamera = main;
        first.Enabled = true;
        light.Intensity = 1;
        early.Transform.Position = late.Transform.Position;
        mesh.Get<MeshFilter>()!.Enabled = true;
        var copy = world.Duplicate(mesh);
        frame.Build(world, 1);
        Check(frame.Coast?.Lens == main && frame.OpaqueCount == 2 && frame.Lights[0].Source == light);
        world.Remove(light);
        world.Remove(ocean);
        world.Remove(mesh.Get<MeshFilter>()!);
        world.Remove(copy.Get<MeshRenderer>()!);
        frame.Build(world, 1);
        Check(frame.Coast?.Ocean == null && frame.LocalLightCount == 1 && frame.OpaqueCount == 0);
        world.Add<MeshFilter>(mesh).Shape = Primitive.Cube;
        world.Add<MeshRenderer>(copy).Material = mesh.Get<MeshRenderer>()!.Material;
        world.DeleteMany([parent, copy]);
        frame.Build(world, 1);
        Check(frame.Coast?.Sky != sky && frame.OpaqueCount == 1 && frame.LocalLightCount == 1);
        using var restored = SceneWorld.Deserialize(world.Serialize());
        frame.Build(restored, 1);
        Check(frame.Coast?.World.Node.Scene == restored && frame.Lights[0].Source.Node.Scene == restored && frame.OpaqueCount == 1);
        restored.Delete(restored.ActiveCamera!.Node);
        frame.Build(restored, 1);
        Check(frame.Coast == null && frame.LocalLightCount == 0);
    }
}
