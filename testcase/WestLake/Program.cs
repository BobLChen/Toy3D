using System.Numerics;
using System.Text.Json.Nodes;
using Toy3D.Assets;
using Toy3D.Rendering;
using Toy3D.Scenes;
using Toy3D.Testing;
using WestLake;
using static Tests;

using var temp = new TestDirectory();
var path = Path.Combine(AppContext.BaseDirectory, "WestLake.vxl");
var lake = Lake.Read(path);
if (args.Length > 0 && args[0] == "--quality")
{
    Measure("West Lake image quality", () => QualityCases.Run(lake, args.Skip(1).FirstOrDefault(a => a != "--4k"), args.Contains("--4k")));
    return;
}
var game = new Explorer(lake);
var volume = new Volume(lake);
game.Changed += cell => volume.Refresh(cell.X, cell.Y, cell.Z);
const float dt = 1f / 60;

Measure("Lake, arch, avenue, pavilion and seven roof levels", () =>
{
    Check(lake.Get(416, 14, 283) == Tile.Water);
    Check(lake.Get(416, 15, 283) == Tile.Air && lake.Get(416, 18, 283) == Tile.Air);
    Check(lake.Get(416, 19, 283) == Tile.Ivory && lake.Surface(416, 283) == 20);
    Check(lake.Surface(394, 310) == 16 && lake.Surface(346, 377) == 16);
    Check(lake.Get(435, 17, 214) == Tile.Air && lake.Get(435, 23, 214) == Tile.Roof);
    for (int i = 0; i < 7; i++) Check(lake.Get(65, 79 + 6 * i, 12) == Tile.Roof);
    Check(lake.Get(65, 122, 12) == Tile.Gold);
    Check(lake.Get(443, 19, 287) == Tile.Slate);
    Check(lake.Get(-1, 5, 5) == Tile.Air && lake.Get(Lake.Width, 5, 5) == Tile.Air);
    Check(Explorer.Names.Length == Enum.GetValues<Tile>().Length);
    var bytes = File.ReadAllBytes(path);
    bytes[31] ^= 1;
    string bad = Path.Combine(temp.Root, "bad.vxl");
    File.WriteAllBytes(bad, bytes);
    Reject<InvalidDataException>(() => Lake.Read(bad));
});

Measure("Sparse GPU texture, every voxel and homogeneous brick recycling", () =>
{
    Check(volume.Texture.Width == 2048 && !volume.Texture.Srgb);
    Check(volume.Texture.Pixels.Length < lake.Blocks.Length / 3);
    for (int y = 0; y < Lake.Height; y++)
    for (int z = 0; z < Lake.Depth; z++)
    for (int x = 0; x < Lake.Width; x++)
        if (volume.Sample(x, y, z) != lake.Get(x, y, z))
            throw new InvalidDataException($"GPU data differs at {x} {y} {z}.");
    int start = volume.Bricks;
    for (int x = 0; x < Lake.Width; x += 8)
    {
        int index = Lake.Index(x, 140, 0);
        lake.Blocks[index] = (byte)Tile.Gold;
        volume.Refresh(x, 140, 0);
        Check(volume.Bricks == start + 1 && volume.Sample(x, 140, 0) == Tile.Gold);
        lake.Blocks[index] = 0;
        volume.Refresh(x, 140, 0);
        Check(volume.Bricks == start);
    }
    Console.WriteLine($"{lake.Blocks.Length:N0} voxels · {start} mixed bricks · {volume.Texture.Pixels.Length / 1048576.0:F2} MB");
});

Measure("Viewpoints, walk over bridge, jump, fly and swim", () =>
{
    for (int i = 0; i < Explorer.Spots.Length; ++i)
    {
        game.Travel(i);
        Check(!game.Collides(game.Eye) && game.Flying);
        Check(Vector3.Dot(Vector3.Normalize(Explorer.Spots[i].Aim - game.Eye), game.Forward) > .999f);
        for (int k = 0; k < 360 && (game.Visits & 1 << i) == 0; ++k)
            game.Step(new(0, 1, false, false, false), dt);
        Check((game.Visits & 1 << i) != 0, $"Reach landmark {i} from lookout");
    }
    Check(game.Collected == 4);
    game.LandOnBridge();
    var start = game.Eye;
    Check(!game.Flying && !game.Collides(start) && !game.Swimming);
    game.Jump();
    for (int i = 0; i < 20; ++i) game.Step(default, dt);
    Check(game.Eye.Y > start.Y + 1);
    for (int i = 0; i < 60; ++i) game.Step(default, dt);
    Check(MathF.Abs(start.Y - game.Eye.Y) < .01f);
    float highest = start.Y;
    for (int i = 0; i < 850; ++i)
    {
        game.Step(new(0, 1, false, false, false), dt);
        highest = Math.Max(highest, game.Eye.Y);
        Check(!game.Collides(game.Eye));
    }
    Check(highest > 22 && game.Eye.Z < 258 && !game.Swimming);
    game.Travel(0);
    game.ToggleFlight();
    for (int i = 0; i < 180; ++i) game.Step(default, dt);
    Check(game.Swimming && !game.Collides(game.Eye));
    game.ToggleFlight();
    for (int i = 0; i < 450; ++i) game.Step(new(0, 0, true, false, true), dt);
    Check(game.Eye.Y < Lake.Height && game.Eye.Y > Lake.Height - 1);
});

Measure("Greedy mesh seams, materials and conservative PVS", () => RenderingCases.Geometry(lake, temp.Root));
if (args.Contains("--gpu"))
{
#if DEBUG
    int before = RenderTestTarget.ValidationErrors;
#endif
    Measure("West Lake Vulkan deferred, lights, RT, TAA, SSR, GPU draws and visibility", () => RenderingCases.Gpu(lake));
#if DEBUG
    Check(RenderTestTarget.ValidationErrors == before);
#endif
}

Measure("Time and weather roundtrip and previous save format", () =>
{
    string file = Path.Combine(temp.Root, "weather.json");
    var fresh = new Explorer(lake);
    var copy = new Explorer(lake);
    foreach (var period in Enum.GetValues<LakeTime>())
    foreach (var weather in Enum.GetValues<Weather>())
    {
        fresh.Period = period;
        fresh.Conditions = weather;
        fresh.Store(file);
        copy.Restore(file);
        Check(copy.Period == period && copy.Conditions == weather);
    }
    var json = JsonNode.Parse(File.ReadAllBytes(file))!.AsObject();
    json.Remove("Period");
    json.Remove("Rain");
    json["Evening"] = true;
    File.WriteAllText(file, json.ToJsonString());
    copy.Restore(file);
    Check(copy.Snow && copy.Period == LakeTime.Sunset);
    json["Period"] = 99;
    File.WriteAllText(file, json.ToJsonString());
    Reject<InvalidDataException>(() => copy.Restore(file));
    json["Period"] = 1;
    json["Rain"] = true;
    File.WriteAllText(file, json.ToJsonString());
    Reject<InvalidDataException>(() => copy.Restore(file));
});

Measure("Ray picking, placement, removal, undo and local saves", () =>
{
    game.LandOnBridge();
    Check(Explorer.Trace(lake, game.Eye, Vector3.Zero, 3) == null);
    Check(Explorer.Trace(lake, game.Eye, -Vector3.UnitY, 1) == null);
    Check(Explorer.Trace(lake, game.Eye, -Vector3.UnitY, 8)?.Block == new Cell(394, 16, 310));
    game.Aim(game.Eye - Vector3.UnitY);
    Check(!game.Use(1) && game.Edits.Count == 0);
    game.Aim(game.Eye + new Vector3(0, -2, -3));
    var hit = game.Pick()!.Value;
    Check(game.Use(2) && game.Slots[0] == Tile.Road);
    game.Selected = 8;
    Check(game.Use(1) && game.Edits.Count == 1);
    var a = hit.Adjacent;
    Check(volume.Sample(a.X, a.Y, a.Z) == Tile.Lantern);
    Check(game.Use(0) && game.Edits.Count == 0);
    game.Undo();
    Check(game.Edits.Count == 1 && game.Dirty);
    game.Snow = game.Evening = true;
    string file = Path.Combine(temp.Root, "lake.json");
    game.Store(file);
    Check(!game.Dirty);
    game.Undo();
    Check(game.Edits.Count == 0 && volume.Sample(a.X, a.Y, a.Z) == Tile.Air);
    var copy = new Explorer(lake);
    var json = JsonNode.Parse(File.ReadAllBytes(file))!.AsObject();
    string bad = Path.Combine(temp.Root, "bad.json");
    json["X"] = -1;
    File.WriteAllText(bad, json.ToJsonString());
    Reject<InvalidDataException>(() => copy.Restore(bad));
    Check(lake.Get(a.X, a.Y, a.Z) == Tile.Air);
    json["X"] = game.Eye.X;
    json["Changes"]!["-1"] = 2;
    File.WriteAllText(bad, json.ToJsonString());
    Reject<InvalidDataException>(() => copy.Restore(bad));
    copy.Restore(file);
    Check(copy.Eye == game.Eye && copy.Snow && copy.Evening && !copy.Flying && copy.Collected == 4);
    Check(copy.Edits.Count == 1 && copy.Slots.SequenceEqual(game.Slots) && copy.Selected == 8);
    Check(lake.Get(a.X, a.Y, a.Z) == Tile.Lantern);
});

if (OperatingSystem.IsWindows())
    Measure("Clickable map and pause controls at two scales", () =>
    {
        using var assets = new AssetManager();
        using var shader = assets.BuiltInShader("westLake");
        using var frame = new SceneFrame(assets);
        using var hud = new Hud(game);
        foreach (int scale in new[] { 1, 2 })
        {
            var size = new Vector2(1180, 676);
            frame.BuildProcedural(game.Camera(size.X / size.Y, false), shader.Value, volume.Texture, default);
            hud.Draw(frame, 1180 * scale, 676 * scale, true, false, null);
            for (int i = 0; i < 4; ++i) Check(hud.Click(new(860, 215 + 81 * i), size) == i);
            Check(hud.Click(Vector2.Zero, size) == -1);
            hud.Draw(frame, 1180 * scale, 676 * scale, false, true, null);
            Check(hud.Click(new(450, 515), size) == 0 && hud.Click(new(710, 515), size) == 1);
        }
    });
