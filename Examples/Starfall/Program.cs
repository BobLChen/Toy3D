using System.Numerics;
using System.Text.Json;
using RuntimeProfiling;
using Silk.NET.Input;
using Silk.NET.Windowing;
using Starfall;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Rendering;
using Toy3D.Scenes;
using Toy3D.Vulkan;
using VulkanMemory;
using Button = Starfall.Button;

int frames = 0;
bool compact = false, help = false, endlessDemo = false, lanPanel = false;
string? capture = null, sequence = null;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--frames" when i + 1 < args.Length && int.TryParse(args[++i], out frames) && frames is > 0 and <= 10000: break;
        case "--capture" when i + 1 < args.Length: capture = RenderDocCapture.CheckDestination(args[++i]); break;
        case "--moves" when i + 1 < args.Length:
            sequence = args[++i].ToUpperInvariant();
            if (sequence.Length > 4096 || sequence.Any(c => !"UDLR".Contains(c)))
                throw new ArgumentException("Use U, D, L and R for --moves.");
            break;
        case "--compact": compact = true; break;
        case "--endless-demo": endlessDemo = true; break;
        case "--lan-panel": lanPanel = true; break;
        case "--help-panel": help = true; break;
        default: throw new ArgumentException("Invalid argument. See Examples/Starfall/README.md.");
    }
}
if (capture != null)
{
    RenderDocCapture.Enable();
    if (frames == 0) frames = 32;
}
bool testing = frames > 0;
bool isolated = testing || sequence != null || endlessDemo;
var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "Toy3D", "Starfall", "game.json");
bool writable = !isolated;
Game game;
try
{
    if (endlessDemo)
    {
        // A playable high-value fixture. Its scores and moves never enter the player's save.
        game = new Game(new Turn([
            1048576, 1048576, 524288, 262144,
              16384,   32768,  65536, 131072,
               8192,    4096,   2048,      0,
               1024,    1024,      0,      0
        ], 2048, 0, 0, 0, 0x8a3762a9u, true));
    }
    else game = !isolated && File.Exists(file) ? Game.Load(file) : new Game(isolated ? 0x8a3762a9u : Session.NewSeed());
}
catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
{
    writable = false;
    game = new Game(Session.NewSeed());
}
using var session = new Session(game);
if (sequence != null)
{
    foreach (char input in sequence)
    {
        session.Tick(1);
        session.Move(input switch { 'U' => Direction.Up, 'D' => Direction.Down, 'L' => Direction.Left, _ => Direction.Right });
    }
}
if (!writable && !isolated) session.Tell("存档无法读取，本局不会覆盖原文件", 6);
if (help) session.Activate(Button.Help);
else if (lanPanel) session.Activate(Button.Lan);
using var audio = testing ? null : new Soundtrack(output: true);
if (audio != null) session.Sound += audio.Play;
void Save()
{
    if (!writable || !game.Dirty) return;
    try { game.Store(file); }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        writable = false;
        session.Tell("存档写入失败，本局进度仅在内存中保留", 6);
    }
}

using var world = new SceneWorld();
world.Settings.Background = Vector4.UnitW;
using var assets = new AssetManager();
using var frame = new SceneFrame(assets);
using var view = new GameView(session);
var options = WindowOptions.DefaultVulkan;
options.Title = "星屿    /    STARFALL    ·    Toy3D";
options.Size = compact ? new(600, 880) : new(1280, 800);
options.FramesPerSecond = 60;
options.UpdatesPerSecond = 60;
using var window = Window.Create(options);
window.Initialize();
using var renderer = SceneRenderer.CreateForWindow(window.VkSurface!, new FrameProfiler(default), BufferAlgorithms.Tlsf);
if (capture != null) RenderDocCapture.CheckLayer();
using var devices = window.CreateInput();
bool active = true;
var held = new HashSet<Key>();
Vector2 Local(Vector2 p) => p / new Vector2(Math.Max(1, window.Size.X), Math.Max(1, window.Size.Y)) * session.Layout.Size;
foreach (var keyboard in devices.Keyboards)
{
    keyboard.KeyDown += (_, key, _) =>
    {
        if (testing || !active || !held.Add(key)) return;
        if (key == Key.F11)
            window.WindowState = window.WindowState == WindowState.Fullscreen ? WindowState.Normal : WindowState.Fullscreen;
        else session.KeyDown(key);
    };
    keyboard.KeyChar += (_, c) => { if (!testing && active) session.Type(c); };
    keyboard.KeyUp += (_, key, _) => held.Remove(key);
}
foreach (var mouse in devices.Mice)
{
    mouse.MouseMove += (_, pos) => { if (active && !testing) session.Hover(Local(pos)); };
    mouse.MouseDown += (m, button) =>
    {
        if (!active || testing) return;
        if (button == MouseButton.Left) session.Down(Local(m.Position));
        if (button == MouseButton.Right && session.Selecting) session.KeyDown(Key.Escape);
    };
    mouse.MouseUp += (m, button) =>
    {
        if (active && !testing && button == MouseButton.Left) session.Release(Local(m.Position));
    };
}
window.FocusChanged += focused =>
{
    active = focused;
    audio?.Update(0, game.Muted, game.MusicMuted, active);
    if (!active) { session.CancelInput(); held.Clear(); Save(); }
};
window.Closing += Save;
window.Update += dt =>
{
    session.PumpDuel();
    audio?.Update(dt, game.Muted, game.MusicMuted, active);
};
window.Render += delta =>
{
    int w = window.FramebufferSize.X, h = window.FramebufferSize.Y;
    if (w < 1 || h < 1) return;
    if (testing || active || session.Match != null) session.Tick(testing ? 1f / 60 : Math.Min(.085f, (float)delta));
    Save();
    frame.Build(world, (float)w / h);
    view.Draw(frame, w, h);
    if (capture != null && renderer.FramesPresented == frames - 1) renderer.CaptureFrame(frame, w, h, capture);
    else renderer.Render(frame, w, h);
    if (testing && renderer.FramesPresented >= frames) window.Close();
};
window.Run();
if (capture != null && !File.Exists(capture)) throw new IOException("RenderDoc capture failed.");
Console.WriteLine($"[Starfall] {renderer.DeviceName} | {renderer.FramesPresented} frames | {renderer.Statistics.GpuMilliseconds:F2} ms | {renderer.Statistics.DrawCalls} draws");
Console.WriteLine($"[Starfall] Score {game.Current.Score} | moves {game.Current.Moves} | energy {game.Current.Energy} | peak {game.Peak}");
