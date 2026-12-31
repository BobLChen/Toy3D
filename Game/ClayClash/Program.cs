using System.Numerics;
using ClayClash;
using RuntimeProfiling;
using Silk.NET.Input;
using Silk.NET.Windowing;
using Toy3D;
using Toy3D.Assets;
using Toy3D.Rendering;
using Toy3D.Vulkan;
using VulkanMemory;

int frames = 0, skip = 0;
string? capture = null;
Mode mode = Mode.Menu;
for (int i = 0; i < args.Length; ++i)
{
    switch (args[i])
    {
        case "--frames" when i + 1 < args.Length && int.TryParse(args[++i], out frames) && frames is >= 1 and <= 10000: break;
        case "--skip" when i + 1 < args.Length && int.TryParse(args[++i], out skip) && skip is >= 0 and <= 24000: break;
        case "--capture" when i + 1 < args.Length: capture = RenderDocCapture.CheckDestination(args[++i]); break;
        case "--solo": mode = Mode.Solo; break;
        case "--duo": mode = Mode.Duo; break;
        case "--demo": mode = Mode.Demo; break;
        default: throw new ArgumentException("Invalid argument. See Game/ClayClash/README.md.");
    }
}
if (capture != null)
{
    RenderDocCapture.Enable();
    if (frames == 0) frames = 12;
}
bool testing = frames > 0, active = true;
var arena = new Arena();
arena.Start(mode);
for (int i = 0; i < skip; i++) arena.Advance(1f / 60);
using var assets = new AssetManager();
using var frame = new SceneFrame(assets);
using var stage = new StageView(assets);
using var hud = new Hud(arena);
using var audio = testing ? null : new ArenaAudio(true);
if (audio != null) arena.Sound += audio.Play;
var options = WindowOptions.DefaultVulkan;
options.Title = "软团擂台  /  CLAY CLASH    ·    Toy3D";
options.Size = new(1440, 810);
options.FramesPerSecond = options.UpdatesPerSecond = 60;
using var window = Window.Create(options);
window.Initialize();
using var renderer = SceneRenderer.CreateForWindow(window.VkSurface!, new FrameProfiler(default), BufferAlgorithms.Tlsf);
if (capture != null) RenderDocCapture.CheckLayer();
using var input = window.CreateInput();
var keys = new HashSet<Key>();
var taps = new HashSet<Key>();
bool Has(Key key) => keys.Contains(key) || taps.Contains(key);

foreach (var keyboard in input.Keyboards)
{
    keyboard.KeyDown += (_, key, _) =>
    {
        if (testing || !active || !keys.Add(key)) return;
        if (key == Key.F11)
            window.WindowState = window.WindowState == WindowState.Fullscreen ? WindowState.Normal : WindowState.Fullscreen;
        else if (!hud.Press(key)) taps.Add(key);
    };
    keyboard.KeyUp += (_, key, _) => keys.Remove(key);
}
Vector2 Pointer(Vector2 p) => p / new Vector2(Math.Max(1, window.Size.X), Math.Max(1, window.Size.Y)) * hud.Size;
foreach (var mouse in input.Mice)
{
    mouse.MouseMove += (_, p) => { if (!testing && active) hud.Mouse = Pointer(p); };
    mouse.MouseDown += (m, button) =>
    {
        if (!testing && active && button == MouseButton.Left) hud.Click(Pointer(m.Position));
    };
}
void PadDown(IGamepad joystick, Silk.NET.Input.Button button)
{
    if (testing || !active) return;
    if (button.Name == ButtonName.Start) hud.Press(arena.Mode == Mode.Menu ? Key.Enter : Key.Escape);
    else if (arena.Mode == Mode.Menu || arena.Paused || arena.Phase == Phase.Result || hud.Help)
        hud.Press(button.Name switch { ButtonName.A => Key.Enter, ButtonName.B => Key.Escape,
            ButtonName.X => Key.Number2, ButtonName.Y => Key.Tab, _ => Key.Unknown });
}
foreach (var pad in input.Gamepads) pad.ButtonDown += PadDown;
input.ConnectionChanged += (d, plugged) =>
{
    if (d is not IGamepad controller) return;
    controller.ButtonDown -= PadDown;
    if (plugged) controller.ButtonDown += PadDown;
    else arena.Pause(true);
};
Pad Controls(int index)
{
    int Axis(Key positive, Key negative) => (Has(positive) ? 1 : 0) - (Has(negative) ? 1 : 0);
    var state = index == 0
        ? new Pad(new(Axis(Key.D, Key.A), Axis(Key.S, Key.W)), Has(Key.J), Has(Key.K), Has(Key.L), Has(Key.I))
        : new Pad(new(Axis(Key.Right, Key.Left), Axis(Key.Down, Key.Up)),
            Has(Key.Number1) || Has(Key.Keypad1), Has(Key.Number2) || Has(Key.Keypad2),
            Has(Key.Number3) || Has(Key.Keypad3), Has(Key.Number5) || Has(Key.Keypad5));
    int slot = arena.Mode == Mode.Duo && input.Gamepads.Count == 1 ? index - 1 : index;
    if (slot < 0 || slot >= input.Gamepads.Count) return state;
    var pad = input.Gamepads[slot];
    bool Held(ButtonName b)
    {
        foreach (var button in pad.Buttons) if (button.Name == b) return button.Pressed;
        return false;
    }
    var v = Vector2.Zero;
    if (pad.Thumbsticks.Count > 0)
    {
        var stick = pad.Thumbsticks[0];
        v = new(stick.X, stick.Y);
        if (v.LengthSquared() < .05f) v = default;
    }
    return new(state.Move + v, state.Punch || Held(ButtonName.X), state.Grab || Held(ButtonName.Y),
        state.Block || Held(ButtonName.B), state.Dash || Held(ButtonName.A));
}
window.FocusChanged += focus =>
{
    active = focus;
    if (!focus && !testing)
    {
        keys.Clear();
        taps.Clear();
        arena.Pause(true);
    }
};
window.Render += seconds =>
{
    int w = window.FramebufferSize.X, h = window.FramebufferSize.Y;
    if (w <= 0 || h <= 0) return;
    if (testing) arena.Advance(1f / 60);
    else if (active)
    {
        arena.Advance((float)seconds, Controls(0), Controls(1));
        taps.Clear();
    }
    hud.Advance((float)seconds);
    audio?.Update(seconds, active, hud.Music, hud.Muted, arena.Paused || arena.Mode == Mode.Menu);
    var camera = stage.Draw(frame, arena, (float)w / h);
    hud.Draw(frame, camera, w, h);
    if (capture != null && renderer.FramesPresented == frames - 1) renderer.CaptureFrame(frame, w, h, capture);
    else renderer.Render(frame, w, h);
    if (testing && renderer.FramesPresented >= frames) window.Close();
};
window.Run();
if (capture != null && !File.Exists(capture)) throw new IOException("RenderDoc capture failed.");
Console.WriteLine($"[ClayClash] {renderer.DeviceName} | {renderer.FramesPresented} frames | {renderer.Statistics.GpuMilliseconds:F2} ms | {renderer.Statistics.DrawCalls} draws");
Console.WriteLine($"[ClayClash] {arena.Mode} {arena.Phase} round {arena.Round} | {arena.A.Health} vs {arena.B.Health}");
