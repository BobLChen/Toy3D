using System.Numerics;
using Silk.NET.Input;
using Silk.NET.Windowing;
using Toy3D.Scenes;

// Reuse the names shared by input events, local bindings and the controls menu.
// Only the finite set of Silk.NET controls can populate these tables.
internal static class ControlNames
{
    internal sealed class Pad(int player)
    {
        private readonly Dictionary<ButtonName, string> _buttons = Names<ButtonName>(InputActions.PadPrefix(player));
        public readonly int Player = player;
        public readonly string LeftX = InputActions.PadPrefix(player) + "LeftX";
        public readonly string LeftY = InputActions.PadPrefix(player) + "LeftY";
        public readonly string RightX = InputActions.PadPrefix(player) + "RightX";
        public readonly string RightY = InputActions.PadPrefix(player) + "RightY";
        public readonly string LeftTrigger = InputActions.PadPrefix(player) + "LeftTrigger";
        public readonly string RightTrigger = InputActions.PadPrefix(player) + "RightTrigger";
        public string Button(ButtonName name) => _buttons.GetValueOrDefault(name) ?? _buttons[ButtonName.Unknown];
    }

    private static readonly Dictionary<Key, string> Keys = Names<Key>("Key.");
    private static readonly Dictionary<MouseButton, string> Mouse = Names<MouseButton>("Mouse.");
    private static readonly Pad[] Pads = Enumerable.Range(1, InputActions.MaxPlayers).Select(i => new Pad(i)).ToArray();

    public static string Keyboard(Key key) => Keys.GetValueOrDefault(key) ?? Keys[Key.Unknown];
    public static string Pointer(MouseButton button) => Mouse.GetValueOrDefault(button) ?? Mouse[MouseButton.Unknown];
    public static Pad Gamepad(int player) => Pads[player - 1];

    private static Dictionary<T, string> Names<T>(string prefix) where T : struct, Enum
    {
        var names = new Dictionary<T, string>();
        foreach (var value in Enum.GetValues<T>()) names[value] = prefix + value;
        return names;
    }
}

internal sealed class GameInput : IDisposable
{
    private readonly InputActions _map;
    private readonly IInputContext _context;
    private readonly IWindow _window;
    private readonly GameMenu? _menu;
    private readonly HashSet<(IKeyboard, Key)> _menuKeys = [];
    private readonly HashSet<IInputDevice> _connected = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IGamepad, ControlNames.Pad> _pads = new(ReferenceEqualityComparer.Instance);
    private readonly List<IGamepad> _waiting = [];
    private Vector2? _previous;
    private bool _active = true, _disposed;

    public GameInput(InputActions map, IInputContext context, IWindow window, GameMenu? menu)
    {
        (_map, _context, _window, _menu) = (map, context, window, menu);
        try
        {
            window.FocusChanged += Focus;
            context.ConnectionChanged += Connection;
            foreach (var keyboard in context.Keyboards) Attach(keyboard);
            foreach (var mouse in context.Mice) Attach(mouse);
            foreach (var pad in context.Gamepads) Attach(pad);
        }
        catch { Dispose(); throw; }
    }

    private void Clear()
    {
        _map.Reset();
        _previous = null;
        _menuKeys.Clear();
    }

    private void Focus(bool active)
    {
        if (_disposed) return;
        _active = active;
        Clear();
        if (!active && _menu?.Visible == true) _menu.CancelBinding();
    }

    private void Connection(IInputDevice device, bool online)
    {
        if (_disposed) return;
        if (online) { Attach(device); return; }
        if (!_connected.Remove(device)) return;
        Detach(device);
        if (device is IKeyboard)
        {
            _menuKeys.Clear();
            _map.DisconnectKeyboard();
            return;
        }
        if (device is IMouse)
        {
            _previous = null;
            _map.DisconnectMouse();
            return;
        }
        if (device is not IGamepad pad) return;
        if (!_pads.Remove(pad, out var controls))
        {
            _waiting.RemoveAll(item => ReferenceEquals(pad, item));
            return;
        }
        _map.DisconnectPad(controls.Player);
        if (_waiting.Count == 0) return;
        _pads.Add(_waiting[0], controls);
        _waiting.RemoveAt(0);
    }

    private void Attach(IInputDevice device)
    {
        if (device is not (IKeyboard or IMouse or IGamepad) || !_connected.Add(device)) return;
        switch (device)
        {
            case IKeyboard keyboard:
                keyboard.KeyDown += KeyDown;
                keyboard.KeyUp += KeyUp;
                break;
            case IMouse mouse:
                mouse.MouseDown += MouseDown;
                mouse.MouseUp += MouseUp;
                mouse.Scroll += Scroll;
                mouse.MouseMove += Move;
                break;
            case IGamepad pad:
                int slot = 1;
                while (slot <= InputActions.MaxPlayers && _pads.ContainsValue(ControlNames.Gamepad(slot))) slot++;
                if (slot <= InputActions.MaxPlayers) _pads.Add(pad, ControlNames.Gamepad(slot));
                else _waiting.Add(pad);
                pad.ButtonDown += ButtonDown;
                pad.ButtonUp += ButtonUp;
                pad.TriggerMoved += TriggerMoved;
                pad.ThumbstickMoved += StickMoved;
                break;
        }
    }

    private void Detach(IInputDevice device)
    {
        switch (device)
        {
            case IKeyboard keyboard:
                keyboard.KeyDown -= KeyDown;
                keyboard.KeyUp -= KeyUp;
                break;
            case IMouse mouse:
                mouse.MouseDown -= MouseDown;
                mouse.MouseUp -= MouseUp;
                mouse.Scroll -= Scroll;
                mouse.MouseMove -= Move;
                break;
            case IGamepad pad:
                pad.ButtonDown -= ButtonDown;
                pad.ButtonUp -= ButtonUp;
                pad.TriggerMoved -= TriggerMoved;
                pad.ThumbstickMoved -= StickMoved;
                break;
        }
    }

    private void Set(string control, float value)
    {
        if (!_active) return;
        if (_menu?.Visible == true)
        {
            if (MathF.Abs(value) >= .75f) _menu.CaptureControl(control);
            return;
        }
        _map.Set(control, value);
    }

    private void KeyDown(IKeyboard keyboard, Key key, int scan)
    {
        if (!_active || !_connected.Contains(keyboard)) return;
        if (_menu != null && !_menuKeys.Add((keyboard, key))) return;
        if (_menu != null && key == Key.Escape) { _previous = null; _menu.Toggle(); return; }
        string control = ControlNames.Keyboard(key);
        if (_menu?.Visible == true)
        {
            if (!_menu.CaptureControl(control) && Enum.TryParse<Toy3D.UI.UiKey>(control.AsSpan(4), out var command))
                _menu.Canvas.Key(command, keyboard.IsKeyPressed(Key.ShiftLeft) || keyboard.IsKeyPressed(Key.ShiftRight));
            return;
        }
        Set(control, 1);
    }

    private void KeyUp(IKeyboard keyboard, Key key, int scan)
    {
        if (!_connected.Contains(keyboard)) return;
        _menuKeys.Remove((keyboard, key));
        Set(ControlNames.Keyboard(key), 0);
    }

    private Vector2 Local(Vector2 point) => _menu!.Local(point * new Vector2(
        (float)_window.FramebufferSize.X / Math.Max(1, _window.Size.X),
        (float)_window.FramebufferSize.Y / Math.Max(1, _window.Size.Y)));

    private void MouseDown(IMouse mouse, MouseButton button)
    {
        if (!_active || !_connected.Contains(mouse)) return;
        string control = ControlNames.Pointer(button);
        if (_menu?.Visible != true) Set(control, 1);
        else if (!_menu.CaptureControl(control) && button == MouseButton.Left) _menu.Canvas.Down(Local(mouse.Position));
    }

    private void MouseUp(IMouse mouse, MouseButton button)
    {
        if (!_active || !_connected.Contains(mouse)) return;
        if (_menu?.Visible != true) Set(ControlNames.Pointer(button), 0);
        else if (button == MouseButton.Left) _menu.Canvas.Up(Local(mouse.Position));
    }

    private void Scroll(IMouse mouse, ScrollWheel wheel)
    {
        if (_active && _menu?.Visible != true && _connected.Contains(mouse)) _map.Delta("Mouse.Wheel", wheel.Y);
    }

    private void Move(IMouse mouse, Vector2 point)
    {
        if (!_active || !_connected.Contains(mouse)) return;
        if (_menu?.Visible == true) { _menu.Canvas.Move(Local(point)); _previous = null; return; }
        var delta = point - (_previous ?? point);
        _map.Delta("Mouse.X", delta.X);
        _map.Delta("Mouse.Y", delta.Y);
        _map.Pointer = point;
        _previous = point;
    }

    private void ButtonDown(IGamepad pad, Button button)
    {
        if (!_active || !_pads.TryGetValue(pad, out var controls)) return;
        if (_menu?.GamepadButton(controls.Player, button.Name) == true) { _previous = null; return; }
        Set(controls.Button(button.Name), 1);
    }

    private void ButtonUp(IGamepad pad, Button button)
    {
        if (_pads.TryGetValue(pad, out var controls)) Set(controls.Button(button.Name), 0);
    }

    private void TriggerMoved(IGamepad pad, Trigger trigger)
    {
        if (_pads.TryGetValue(pad, out var controls))
            Set(trigger.Index == 0 ? controls.LeftTrigger : controls.RightTrigger, trigger.Position);
    }

    private void StickMoved(IGamepad pad, Thumbstick stick)
    {
        if (!_active || !_pads.TryGetValue(pad, out var controls)) return;
        if (_menu?.Visible != true || MathF.Abs(stick.Y) <= MathF.Abs(stick.X))
            Set(stick.Index == 0 ? controls.LeftX : controls.RightX, stick.X);
        Set(stick.Index == 0 ? controls.LeftY : controls.RightY, stick.Y);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _active = false;
        _context.ConnectionChanged -= Connection;
        _window.FocusChanged -= Focus;
        foreach (var device in _connected) Detach(device);
        _connected.Clear();
        _pads.Clear();
        _waiting.Clear();
        Clear();
    }
}
