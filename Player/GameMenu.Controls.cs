using Silk.NET.Input;
using Toy3D.Scenes;
using Toy3D.UI;
using Kind = ControlProfile.Kind;

internal sealed partial class GameMenu
{
    private const int PageSize = 9;
    private readonly ControlProfile _profile;
    private InputBinding[]? _bindings;
    private int _player = 1, _page, _listening = -1, _conflict = -1;
    private bool _gamepad;

    private void OpenControls()
    {
        _bindings = _game.World.Input.Bindings;
        _confirm = false;
        SelectDevice(1, false);
    }

    private void SelectDevice(int player, bool gamepad)
    {
        _player = player;
        _gamepad = gamepad;
        _page = 0;
        CancelBinding();
    }

    private void CloseControls()
    {
        _bindings = null;
        CancelBinding();
    }

    public void CancelBinding()
    {
        _listening = _conflict = -1;
        _status = "";
        Canvas.Blur(false);
    }

    private string ActionName(InputBinding b)
    {
        bool axis = ControlProfile.Group(b.Control).Kind == Kind.Stick;
        return b.Action switch
        {
            "Horizontal" => axis ? Text("Move horizontally", "水平移动") :
                b.Scale > 0 ? Text("Move right", "向右") : Text("Move left", "向左"),
            "Vertical" => axis ? Text("Move vertically", "前后移动") :
                b.Scale > 0 ? Text("Move forward", "前进") : Text("Move back", "后退"),
            "Jump" => Text("Jump", "跳跃"), "Sprint" => Text("Sprint", "加速"),
            "Use" => Text("Interact", "交互"), "Fire" => Text("Fire", "开火"),
            "LookX" => Text("Look horizontally", "水平视角"), "LookY" => Text("Look vertically", "垂直视角"),
            _ => b.Action,
        };
    }

    private string ButtonLabel(string control)
    {
        string name = control[(control.IndexOf('.') + 1)..];
        if (control.StartsWith("Mouse.", StringComparison.OrdinalIgnoreCase))
            return name switch
            {
                "Left" => Text("Left mouse", "鼠标左键"), "Middle" => Text("Middle mouse", "鼠标中键"),
                "Right" => Text("Right mouse", "鼠标右键"), _ => Text("Mouse ", "鼠标 ") + name,
            };
        return name switch
        {
            "ShiftLeft" => Text("Left Shift", "左 Shift"), "ShiftRight" => Text("Right Shift", "右 Shift"),
            "ControlLeft" => Text("Left Ctrl", "左 Ctrl"), "ControlRight" => Text("Right Ctrl", "右 Ctrl"),
            "Space" => Text("Space", "空格"), "LeftX" => Text("Left stick X", "左摇杆 X"),
            "LeftY" => Text("Left stick Y", "左摇杆 Y"), "RightX" => Text("Right stick X", "右摇杆 X"),
            "RightY" => Text("Right stick Y", "右摇杆 Y"), "LeftTrigger" => "LT", "RightTrigger" => "RT",
            "LeftBumper" => "LB", "RightBumper" => "RB",
            _ when name.StartsWith("Number", StringComparison.Ordinal) => name[6..],
            _ => name,
        };
    }

    public bool GamepadButton(int player, ButtonName button)
    {
        if (button == ButtonName.Start) { Toggle(); return true; }
        if (!Visible) return false;
        if (_listening >= 0 && _conflict < 0)
            return CaptureControl(player == 1 ? $"Pad.{button}" : $"Pad{player}.{button}");
        switch (button)
        {
            case ButtonName.B: Toggle(); break;
            case ButtonName.A: Canvas.Key(UiKey.Enter); break;
            case ButtonName.DPadUp: Canvas.Key(Canvas.MenuOpen ? UiKey.Up : UiKey.Tab, true); break;
            case ButtonName.DPadDown: Canvas.Key(Canvas.MenuOpen ? UiKey.Down : UiKey.Tab); break;
            case ButtonName.DPadLeft: Canvas.Key(UiKey.Left); break;
            case ButtonName.DPadRight: Canvas.Key(UiKey.Right); break;
        }
        return true;
    }

    public bool CaptureControl(string control)
    {
        if (_listening < 0 || _conflict >= 0 || _bindings == null) return false;
        var current = _bindings[_listening];
        var group = ControlProfile.Group(current.Control);
        Canvas.Blur(false);
        if (group != ControlProfile.Group(control))
        {
            _status = group.Kind == Kind.KeyboardMouse ? Text("Press a non-reserved key or mouse button.", "请按非保留键或鼠标按键。") :
                group.Kind == Kind.Button ? Text("Use a button or trigger on this gamepad.", "请按对应手柄的按键或扳机。") :
                Text("Move a stick on this gamepad.", "请推动对应手柄的摇杆。");
            return true;
        }
        if (current.Control.Equals(control, StringComparison.OrdinalIgnoreCase)) { CancelBinding(); return true; }
        int index = Array.FindIndex(_bindings, b => b.Control.Equals(control, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            if (_bindings.Count(b => b.Control.Equals(control, StringComparison.OrdinalIgnoreCase)) != 1 ||
                _bindings.Count(b => b.Control.Equals(current.Control, StringComparison.OrdinalIgnoreCase)) != 1)
            {
                _status = Text("Shared binding. Choose a different control.", "共享按键无法互换，请选择其他按键。");
                return true;
            }
            _conflict = index;
            var other = _bindings[index];
            _status = $"{ButtonLabel(control)}    ·    P{other.Player}   {ActionName(other)}";
        }
        else
        {
            _bindings[_listening] = current with { Control = control };
            CancelBinding();
        }
        return true;
    }

    private void DrawControls(UiCanvas c, float x, float y, InputBinding[] bindings)
    {
        var t = c.Theme;
        Box Row(float top, float h = 32) => new(x, y + top, 390, h);
        var filtered = Enumerable.Range(0, bindings.Length).Where(i =>
        {
            var kind = ControlProfile.Group(bindings[i].Control).Kind;
            return bindings[i].Player == _player && (_gamepad ? kind is Kind.Button or Kind.Stick : kind == Kind.KeyboardMouse);
        }).ToArray();
        int pages = Math.Max(1, (filtered.Length + PageSize - 1) / PageSize);
        _page = Math.Min(_page, pages - 1);
        bool listening = _listening >= 0;
        c.Label(Row(18, 36), Text("Controls", "操作设置"), 23, t.Text, Face.Strong);
        if (pages > 1 && !listening)
        {
            c.Button("prev", new(x + 230, y + 20, 41, 32), "<", () => _page--, enabled: _page > 0);
            c.Label(new(x + 271, y + 20, 78, 32), $"{_page + 1} / {pages}", 12, t.Muted, Face.Mono, TextAlign.Center);
            c.Button("next", Row(20).End(41), ">", () => _page++, enabled: _page + 1 < pages);
        }
        else c.Label(Row(20).End(140), Text("PAUSED", "已暂停"), 13, t.Accent, Face.Mono, TextAlign.Right);
        c.Line(x, y + 66, x + 390, y + 66, t.Edge);
        if (!listening)
        {
            c.Tabs("player", Row(82, 36).Left(159), ["P1", "P2", "P3", "P4"], _player - 1,
                i => SelectDevice(i + 1, _gamepad));
            c.Tabs("device", Row(82, 36).End(220), [Text("Keys + mouse", "键鼠"), Text("Gamepad", "手柄")],
                _gamepad ? 1 : 0, i => SelectDevice(_player, i == 1));
        }
        else
        {
            string title = _conflict >= 0 ? Text("Binding conflict", "按键冲突") : Text("Listening", "等待输入");
            c.Label(Row(82, 36), $"P{_player}    ·    {title}", 14, t.Accent, Face.Strong);
            c.Label(Row(82, 36).End(160), Text("Esc   Cancel", "Esc   取消"), 12, t.Muted, Face.Mono, TextAlign.Right);
        }
        if (filtered.Length == 0)
            c.Label(Row(261), Text("No bindings for this device", "当前设备未配置操作"), 13, t.Muted, align: TextAlign.Center);
        for (int i = 0; i < PageSize && _page * PageSize + i < filtered.Length; ++i)
        {
            int index = filtered[_page * PageSize + i];
            var b = bindings[index];
            var row = Row(138 + i * 38, 31);
            bool selected = index == _listening;
            var color = selected ? t.Accent : listening ? t.Muted : t.Text;
            c.Label(row.Left(192), ActionName(b), 13, color);
            string label = selected && _conflict < 0 ? Text("Waiting…", "等待输入…") : ButtonLabel(b.Control);
            c.Button("bind/" + index, row.End(184), label, () =>
            {
                CancelBinding();
                _listening = index;
            }, selected, enabled: !listening);
        }
        c.Label(Row(484), _status.Length > 0 ? _status : listening ?
            _gamepad ? Text("Use the corresponding gamepad.", "请使用对应的手柄。") :
            Text("Press a key or mouse button.", "请按下新按键或鼠标按键。") :
            Text("Select a binding to change it.", "选择要修改的按键。"), 12.5f, t.Accent);
        c.Line(x, y + 529, x + 390, y + 529, t.Edge);
        if (_conflict >= 0)
        {
            c.Button("cancelSwap", Row(546, 34).Left(122), Text("Cancel", "取消"), CancelBinding);
            c.Button("swap", Row(546, 34).End(256), Text("Swap bindings", "互换按键"), () =>
            {
                if (_conflict < 0 || _listening < 0) return;
                var a = bindings[_listening];
                var b = bindings[_conflict];
                bindings[_listening] = a with { Control = b.Control };
                bindings[_conflict] = b with { Control = a.Control };
                CancelBinding();
            }, true);
        }
        else if (!listening)
        {
            c.Button("back", Row(546, 34).Left(90), Text("Back", "返回"), CloseControls, flat: true);
            c.Button("defaults", new(x + 102, y + 546, 130, 34), Text("Reset all", "全部还原"), () =>
            {
                _bindings = _profile.Defaults;
                _status = Text("Defaults restored. Apply to save.", "已还原默认设置，应用后保存。");
            });
            c.Button("applyControls", Row(546, 34).End(146), Text("Apply controls", "应用操作"), () => Attempt(() =>
            {
                _profile.Apply(bindings);
                CloseControls();
                _status = Text("Controls saved", "操作设置已保存");
            }), true);
        }
        else c.Label(Row(546, 34), _gamepad ? Text("Start    Cancel", "Start    取消") :
            Text("Keyboard + mouse", "键盘和鼠标"), 13, t.Muted, Face.Mono, TextAlign.Center);
    }
}
