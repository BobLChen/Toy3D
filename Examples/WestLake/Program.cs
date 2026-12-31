using System.Numerics;
using System.Text.Json;
using RuntimeProfiling;
using Silk.NET.Input;
using Silk.NET.Windowing;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Rendering;
using Toy3D.Vulkan;
using VulkanMemory;
using WestLake;

string? shot = null;
int frames = 0, spot = 0;
bool snow = false, evening = false, map = false, noHud = false, walk = false;
for (int i = 0; i < args.Length; ++i)
{
    switch (args[i])
    {
        case "--capture" when i + 1 < args.Length: shot = RenderDocCapture.CheckDestination(args[++i]); break;
        case "--frames" when i + 1 < args.Length && int.TryParse(args[++i], out frames) && frames is >= 1 and <= 10000: break;
        case "--spot" when i + 1 < args.Length && int.TryParse(args[++i], out spot) && spot is >= 0 and < 4: break;
        case "--snow": snow = true; break;
        case "--evening": evening = true; break;
        case "--map": map = true; break;
        case "--no-ui": noHud = true; break;
        case "--walk": walk = true; break;
        default: throw new ArgumentException("Use --frames N, --capture new.rdc, --spot 0..3, --walk, --snow, --evening, --map or --no-ui.");
    }
}
if (shot != null)
{
    RenderDocCapture.Enable();
    if (frames == 0) frames = 12;
}
bool testing = frames > 0;
string save = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Toy3D", "WestLake", "lake.json");
var game = new Explorer(Lake.Read(Path.Combine(AppContext.BaseDirectory, "WestLake.vxl")));
bool readOnly = testing;
if (!testing && File.Exists(save))
{
    try { game.Restore(save); }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
    {
        readOnly = true;
        game.Notify("无法读取存档，已进入只读模式");
    }
}
if (testing || spot != 0) game.Travel(spot);
if (walk) game.LandOnBridge();
if (snow) game.Snow = true;
if (evening) game.Evening = true;
var volume = new Volume(game.World);
game.Changed += p => volume.Refresh(p.X, p.Y, p.Z);
using var assets = new AssetManager();
using var shader = assets.BuiltInShader("westLake");
using var frame = new SceneFrame(assets);
using var profile = new ProfileSession();
var options = WindowOptions.DefaultVulkan;
options.Title = "烟雨西湖  ·  断桥与白堤    /    Toy3D";
options.Size = new(1440, 810);
options.FramesPerSecond = 90;
options.UpdatesPerSecond = 90;
using var window = Window.Create(options);
window.Initialize();
using var renderer = SceneRenderer.CreateForWindow(window.VkSurface!, new FrameProfiler(profile.Profiler), BufferAlgorithms.Tlsf);
if (shot != null) RenderDocCapture.CheckLayer();
using var input = window.CreateInput();
using var ui = new Hud(game);
game.Changed += _ => ui.TerrainChanged();
var keys = new HashSet<Key>();
bool paused = false, active = true;
int held = -1;
float timeout = 0, time = 0, sinceSave = 0;
Vector2? previous = null;
bool Down(Key key) => keys.Contains(key);
void Save(bool manual = false)
{
    sinceSave = 0;
    if (readOnly) { if (manual) game.Notify("只读模式，未覆盖原存档"); return; }
    if (!game.Dirty && !manual) return;
    try { game.Store(save); if (manual) game.Notify("进度已保存"); }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        game.Notify("存档写入失败，请检查磁盘空间");
        Console.Error.WriteLine("Save failed.");
    }
}
void CaptureMouse()
{
    keys.Clear();
    previous = null;
    held = -1;
    if (!testing)
        foreach (var mouse in input.Mice)
            mouse.Cursor.CursorMode = paused || !active || map ? CursorMode.Normal : CursorMode.Disabled;
}
void Go(int index)
{
    game.Travel(index);
    paused = map = false;
    CaptureMouse();
}
void KeyPressed(Key key)
{
    if (key == Key.Escape)
    {
        if (map) map = false; else paused = !paused;
        if (paused) Save();
        CaptureMouse();
        return;
    }
    if (key == Key.F11)
    {
        window.WindowState = window.WindowState == WindowState.Fullscreen ? WindowState.Normal : WindowState.Fullscreen;
        return;
    }
    if (paused)
    {
        if (key == Key.Q) window.Close();
        if (key == Key.Enter) { paused = false; CaptureMouse(); }
        return;
    }
    if (key == Key.M) { map = !map; CaptureMouse(); return; }
    if (map)
    {
        if (key is >= Key.Number1 and <= Key.Number4) Go(key - Key.Number1);
        return;
    }
    if (key is >= Key.Number1 and <= Key.Number9) { game.Selected = key - Key.Number1; game.Dirty = true; }
    switch (key)
    {
        case Key.Tab: game.ToggleFlight(); break;
        case Key.Space: game.Jump(); break;
        case Key.N: game.Snow = !game.Snow; game.Dirty = true; game.Notify(game.Snow ? "断桥残雪" : "桃柳春晓"); break;
        case Key.T: game.Evening = !game.Evening; game.Dirty = true; break;
        case Key.H: noHud = !noHud; break;
        case Key.Home: Go(0); break;
        case Key.B: game.LandOnBridge(); break;
        case Key.Z when Down(Key.ControlLeft) || Down(Key.ControlRight): game.Undo(); break;
        case Key.F5: Save(true); break;
    }
}
foreach (var keyboard in input.Keyboards)
{
    keyboard.KeyDown += (_, key, _) => { if (active && !testing && keys.Add(key)) KeyPressed(key); };
    keyboard.KeyUp += (_, key, _) => keys.Remove(key);
}
foreach (var mouse in input.Mice)
{
    mouse.MouseMove += (_, point) =>
    {
        if (paused || map || !active || testing) return;
        if (previous is { } last)
        {
            float sensitivity = Down(Key.C) ? 0.00085f : 0.0021f;
            var delta = (point - last) * sensitivity;
            game.Turn(delta.X, -delta.Y);
        }
        previous = point;
    };
    mouse.Scroll += (_, scroll) =>
    {
        if (paused || map || !active || testing) return;
        game.Selected = (game.Selected + 9 - Math.Sign(scroll.Y)) % 9;
        game.Dirty = true;
    };
    mouse.MouseDown += (m, button) =>
    {
        if (!active || testing) return;
        if (map || paused)
        {
            if (button != MouseButton.Left) return;
            int item = ui.Click(m.Position, new(window.Size.X, window.Size.Y));
            if (map && item is >= 0 and <= 3) Go(item);
            else if (paused && item == 0) { paused = false; CaptureMouse(); }
            else if (paused && item == 1) window.Close();
            return;
        }
        int action = button switch { MouseButton.Left => 0, MouseButton.Right => 1, MouseButton.Middle => 2, _ => -1 };
        if (action < 0) return;
        game.Use(action);
        if (action != 2) { held = action; timeout = 0.32f; }
    };
    mouse.MouseUp += (_, button) =>
    {
        if (button == MouseButton.Left && held == 0 || button == MouseButton.Right && held == 1) held = -1;
    };
}
window.FocusChanged += focused =>
{
    if (testing) return;
    active = focused;
    if (!focused) { paused = true; map = false; Save(); }
    CaptureMouse();
};
CaptureMouse();
window.Closing += () => Save();
window.Render += delta =>
{
    int w = window.FramebufferSize.X, h = window.FramebufferSize.Y;
    if (w <= 0 || h <= 0) return;
    float dt = testing ? 1f / 60 : Math.Clamp((float)delta, 0, .085f);
    if (!paused && !map && active)
    {
        time += dt;
        int Axis(Key positive, Key negative) => (Down(positive) ? 1 : 0) - (Down(negative) ? 1 : 0);
        game.Step(new(Axis(Key.D, Key.A), Axis(Key.W, Key.S), Down(Key.Space), Down(Key.ControlLeft),
            Down(Key.ShiftLeft) || Down(Key.ShiftRight)), dt);
        if (held >= 0 && (timeout -= dt) <= 0) { game.Use(held); timeout = .16f; }
        if ((sinceSave += dt) > 12) Save();
    }
    var view = game.Camera((float)w / h, Down(Key.C));
    var focus = noHud || map || paused ? null : game.Pick();
    var data = new InstanceData(view.World, new(focus?.Block.Position ?? new Vector3(-1), time),
        new(game.Snow ? 1 : 0, game.Evening ? 1 : 0));
    frame.BuildProcedural(view, shader.Value, volume.Texture, data);
    if (!noHud || map || paused) ui.Draw(frame, w, h, map, paused, focus);
    if (shot != null && renderer.FramesPresented == frames - 1) renderer.CaptureFrame(frame, w, h, shot);
    else renderer.Render(frame, w, h);
    if (testing && renderer.FramesPresented >= frames) window.Close();
};
Console.WriteLine($"[WestLake] {renderer.DeviceName} · {volume.Bricks} bricks · {volume.Texture.Pixels.Length} bytes");
window.Run();
Console.WriteLine($"[WestLake] {renderer.FramesPresented} frames · GPU {renderer.Statistics.GpuMilliseconds:F2} ms · {renderer.Statistics.DrawCalls} draws");
if (shot != null && !File.Exists(shot)) throw new IOException("Frame capture did not complete.");
