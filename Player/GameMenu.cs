using System.Numerics;
using Toy3D.Core;
using Toy3D.Rendering;
using Toy3D.Scenes;
using Toy3D.UI;

internal sealed partial class GameMenu : IDisposable
{
    private readonly GameSession _game;
    private readonly EngineHost _host;
    private readonly Action<DesktopSettings> _apply;
    private readonly Action _exit;
    private readonly Action<UiCanvas> _draw;
    private DesktopSettings _draft;
    private string _status = "";
    private string[] _outputs = [""];
    private float _scale;
    private int _slot = 1;
    private bool _confirm;
    private Task? _save;
    private int _saveSlot;
    public UiCanvas Canvas { get; } = new();
    public bool Visible { get; private set; }
    private static readonly (int W, int H)[] Sizes = [(1280, 720), (1600, 900), (1920, 1080), (2560, 1440), (3840, 2160)];
    private static readonly string[] Labels = Sizes.Select(s => $"{s.W} × {s.H}").ToArray();
    private static readonly SpeakerLayout[] Layouts = Enum.GetValues<SpeakerLayout>();
    private static readonly int[] Caps = [30, 60, 90, 120, 144, 165, 240];
    private static readonly string[] Rates = Caps.Select(i => $"{i} FPS").ToArray();

    public GameMenu(GameSession game, ControlProfile profile, EngineHost host, Action<DesktopSettings> apply, Action exit)
    {
        _game = game;
        _profile = profile;
        _draft = game.Settings;
        _host = host;
        _apply = apply;
        _exit = exit;
        _draw = Draw;
        _game.Changed += Resume;
        _game.LoadFailed += Error;
    }

    private string Text(string en, string zh) => _draft.Language == "zh" ? zh : en;

    public void Toggle()
    {
        if (Visible && Canvas.MenuOpen) { Canvas.Key(UiKey.Escape); return; }
        if (_bindings != null)
        {
            if (_listening >= 0) CancelBinding();
            else CloseControls();
            return;
        }
        if (Visible) { Resume(); return; }
        _status = "";
        _confirm = false;
        _draft = _game.Settings;
        _outputs = ["", .. AudioMixer.Outputs()];
        Visible = true;
        _host.Paused = true;
        _game.World.Audio.SetPaused(true);
        _game.World.Input.Reset();
        Canvas.Invalidate();
    }

    private void Resume()
    {
        CloseControls();
        _host.Paused = false;
        _game.World.Audio.SetPaused(false);
        _game.World.Input.Reset();
        Visible = false;
    }

    private void Error(Exception error)
    {
        Console.Error.WriteLine($"[Game] {error.Message}");
        _status = Text("Action failed. See the player log.", "操作失败，请查看运行日志。");
        Canvas.Invalidate();
    }

    private void Attempt(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            InvalidOperationException or ArgumentException or System.Text.Json.JsonException) { Error(error); }
    }

    public Vector2 Local(Vector2 pixel) => pixel / Math.Max(0.001f, _scale);

    private void FinishSave(Task save)
    {
        _save = null;
        try
        {
            save.GetAwaiter().GetResult();
            _status = Text($"Slot {_saveSlot:00} saved", $"进度已保存至 {_saveSlot:00}");
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"[Game] Save slot {_saveSlot:00} failed. {error.Message}");
            _status = Text($"Slot {_saveSlot:00} not saved. Try again.", $"存档 {_saveSlot:00} 写入失败，请重试。");
        }
        Canvas.Invalidate();
    }

    public void AddTo(SceneFrame frame, int width, int height)
    {
        if (_save is { IsCompleted: true } completed) FinishSave(completed);
        if (!Visible) return;
        _scale = Math.Min(2, Math.Min(width / 620f, height / 640f));
        var size = new Vector2(width / _scale, height / _scale);
        var placement = CanvasPlacement.Screen(new(width, height), size, Vector2.Zero, _scale);
        frame.Overlays.Add(placement.Layer(Canvas.Render(size, _scale, _draw)));
    }

    private void Draw(UiCanvas c)
    {
        var t = c.Theme;
        var bounds = c.Bounds;
        c.Panel(bounds, new(4, 10, 21, 166));
        float x = MathF.Round(bounds.Center.X - 220), y = MathF.Round(bounds.Center.Y - 302);
        var panel = new Box(x, y, 440, 604);
        c.Shadow(panel, new(0, 0, 0, 110), 17, 23, new(0, 12));
        c.Panel(panel, t.Panel, 17);
        x += 25;
        if (_bindings != null) { DrawControls(c, x, y, _bindings); return; }
        Box Row(float top, float h = 32) => new(x, y + top, 390, h);
        c.Label(Row(18, 36), _game.World.Settings.Name, 23, t.Text, Face.Strong);
        c.Label(Row(20).End(114), Text("PAUSED", "已暂停"), 13, t.Accent, Face.Mono, TextAlign.Right);
        c.Line(x, y + 67, x + 390, y + 67, t.Edge);
        c.Label(Row(81), Text("Save slot", "存档位置"), 13, t.Muted);
        c.Tabs("slot", Row(81).End(238), ["01", "02", "03"], _slot - 1, i =>
        {
            _slot = i + 1; _confirm = false; _status = "";
        });
        bool saving = _save != null;
        string saveText = saving ? Text("Saving…", "保存中…") :
            _confirm ? Text("Overwrite?", "确认覆盖？") : Text("Save", "保存");
        c.Button("save", Row(124).Left(120), saveText, () => Attempt(() =>
        {
            if (_save != null) return;
            if (!_confirm && _game.HasSave(_slot)) { _confirm = true; _status = ""; return; }
            _saveSlot = _slot;
            _save = _game.SaveAsync(_slot, overwrite: _confirm);
            _confirm = false;
            _status = "";
        }), _confirm, enabled: !saving);
        c.Button("load", new(x + 132, y + 124, 120, 32), Text("Load", "读取"), () => Attempt(() => _game.Load(_slot)),
            enabled: !saving && _game.HasSave(_slot));
        c.Button("restart", Row(124).End(126), Text("Restart", "重新开始"), () => Attempt(_game.Restart));
        c.Line(x, y + 174, x + 390, y + 174, t.Edge);
        c.Label(Row(191), Text("Window size", "窗口尺寸"), 13, t.Muted);
        int resolution = Math.Max(0, Array.IndexOf(Sizes, (_draft.Width, _draft.Height)));
        c.DropDown("size", Row(191).End(238), Labels, resolution,
            i => _draft = _draft with { Width = Sizes[i].W, Height = Sizes[i].H });
        c.Label(Row(232), Text("Frame limit", "帧率上限"), 13, t.Muted);
        c.DropDown("fps", Row(232).End(238), Rates, Math.Max(0, Array.IndexOf(Caps, _draft.FrameLimit)),
            i => _draft = _draft with { FrameLimit = Caps[i] });
        c.Switch("fullscreen", Row(273), _draft.Fullscreen, flag => _draft = _draft with { Fullscreen = flag },
            Text("Fullscreen", "全屏"));
        c.Label(Row(314), Text("Master volume", "主音量"), 13, t.Muted);
        c.Slider("volume", new(x + 152, y + 314, 184, 32), _draft.Volume, 0, 1, 0.01, value =>
            _draft = _draft with { Volume = (float)value });
        c.Label(Row(314).End(54), $"{_draft.Volume:P0}", 12, t.Text, Face.Mono, TextAlign.Right);
        c.Label(Row(355), Text("Audio output", "音频输出"), 13, t.Muted);
        _outputs[0] = Text("System default", "系统默认");
        int output = _draft.AudioOutput.Length == 0 ? 0 : Math.Max(0, Array.IndexOf(_outputs, _draft.AudioOutput, 1));
        c.DropDown("output", Row(355).End(238), _outputs, output, i =>
            _draft = _draft with { AudioOutput = i == 0 ? "" : _outputs[i] });
        c.Label(Row(396), Text("Playback", "播放模式"), 13, t.Muted);
        c.Tabs("layout", Row(396).End(286), [Text("Stereo", "立体声"), "5.1", "7.1", "7.1.4", Text("HRTF", "耳机")],
            _draft.Headphones ? Layouts.Length : Array.IndexOf(Layouts, _draft.Speakers),
            i => _draft = _draft with { Speakers = i == Layouts.Length ? SpeakerLayout.Stereo : Layouts[i], Headphones = i == Layouts.Length });
        c.Label(Row(437), Text("Language", "语言"), 13, t.Muted);
        c.Tabs("language", Row(437).End(238), ["English", "中文"], _draft.Language == "zh" ? 1 : 0,
            i => { _draft = _draft with { Language = i == 1 ? "zh" : "en" }; _status = ""; });
        c.Label(Row(480).Left(250), _status, 12, t.Accent);
        c.Button("apply", Row(480).End(126), Text("Apply settings", "应用设置"), () => Attempt(() =>
        {
            _game.Configure(_draft);
            _apply(_draft);
            _status = Text("Settings saved", "设置已保存");
        }));
        c.Line(x, y + 529, x + 390, y + 529, t.Edge);
        c.Button("exit", Row(546, 34).Left(78), Text("Exit", "退出"), _exit, flat: true);
        c.Button("controls", new(x + 88, y + 546, 126, 34), Text("Controls", "操作设置"), OpenControls);
        c.Button("resume", Row(546, 34).End(166), Text("Resume     Esc", "继续游戏     Esc"), Resume, true);
    }

    public void Dispose()
    {
        if (_save != null) FinishSave(_save);
        _game.Changed -= Resume;
        _game.LoadFailed -= Error;
        Canvas.Dispose();
    }
}
