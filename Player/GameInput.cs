using System.Numerics;
using Silk.NET.Input;
using Silk.NET.Windowing;
using Toy3D.Scenes;

internal static class GameInput
{
    public static void Connect(InputActions map, IInputContext context, IWindow window, GameMenu? menu)
    {
        Vector2 Local(Vector2 p) => menu!.Local(p * new Vector2(
            (float)window.FramebufferSize.X / Math.Max(1, window.Size.X),
            (float)window.FramebufferSize.Y / Math.Max(1, window.Size.Y)));
        bool active = true;
        Vector2? previous = null;
        var menuKeys = new HashSet<(IKeyboard, Key)>();
        void Clear() { map.Reset(); previous = null; menuKeys.Clear(); }
        window.FocusChanged += value =>
        {
            active = value;
            Clear();
            if (!value && menu?.Visible == true) menu.CancelBinding();
        };
        var connected = new HashSet<IInputDevice>();
        var pads = new Dictionary<IGamepad, int>();
        foreach (var device in context.Keyboards.Cast<IInputDevice>().Concat(context.Mice).Concat(context.Gamepads)) Attach(device);
        context.ConnectionChanged += (device, online) =>
        {
            if (online) Attach(device);
            else if (device is IGamepad pad)
            {
                if (pads.Remove(pad, out int player)) map.DisconnectPad(player);
            }
            else Clear();
        };

        void Set(string control, float value)
        {
            if (!active) return;
            if (menu?.Visible == true)
            {
                if (MathF.Abs(value) >= 0.75f) menu.CaptureControl(control);
                return;
            }
            map.Set(control, value);
        }

        void Attach(IInputDevice device)
        {
            if (device is IGamepad controller && !pads.ContainsKey(controller))
            {
                int free = Enumerable.Range(1, InputActions.MaxPlayers).FirstOrDefault(i => !pads.ContainsValue(i));
                if (free == 0) return;
                pads.Add(controller, free);
            }
            if (!connected.Add(device)) return;
            switch (device)
            {
                case IKeyboard keyboard:
                    keyboard.KeyDown += (kb, key, _) =>
                    {
                        if (!active) return;
                        if (menu != null && !menuKeys.Add((kb, key))) return;
                        if (menu != null && key == Key.Escape) { previous = null; menu.Toggle(); return; }
                        if (menu?.Visible == true)
                        {
                            if (!menu.CaptureControl($"Key.{key}") && Enum.TryParse<Toy3D.UI.UiKey>(key.ToString(), out var command))
                                menu.Canvas.Key(command, kb.IsKeyPressed(Key.ShiftLeft) || kb.IsKeyPressed(Key.ShiftRight));
                            return;
                        }
                        Set($"Key.{key}", 1);
                    };
                    keyboard.KeyUp += (kb, key, _) =>
                    {
                        menuKeys.Remove((kb, key));
                        Set($"Key.{key}", 0);
                    };
                    break;
                case IMouse mouse:
                    mouse.MouseDown += (m, button) =>
                    {
                        if (!active) return;
                        if (menu?.Visible != true) Set($"Mouse.{button}", 1);
                        else if (!menu.CaptureControl($"Mouse.{button}") && button == MouseButton.Left)
                            menu.Canvas.Down(Local(m.Position));
                    };
                    mouse.MouseUp += (m, button) =>
                    {
                        if (!active) return;
                        if (menu?.Visible != true) Set($"Mouse.{button}", 0);
                        else if (button == MouseButton.Left) menu.Canvas.Up(Local(m.Position));
                    };
                    mouse.Scroll += (_, wheel) =>
                    {
                        if (active && menu?.Visible != true) map.Delta("Mouse.Wheel", wheel.Y);
                    };
                    mouse.MouseMove += (_, point) =>
                    {
                        if (!active) return;
                        if (menu?.Visible == true) { menu.Canvas.Move(Local(point)); previous = null; return; }
                        var delta = point - (previous ?? point);
                        map.Delta("Mouse.X", delta.X);
                        map.Delta("Mouse.Y", delta.Y);
                        map.Pointer = point;
                        previous = point;
                    };
                    break;
                case IGamepad pad:
                    void Axis(string name, float value)
                    {
                        if (pads.TryGetValue(pad, out int player)) Set(player == 1 ? $"Pad.{name}" : $"Pad{player}.{name}", value);
                    }
                    pad.ButtonDown += (_, button) =>
                    {
                        if (!active || !pads.TryGetValue(pad, out int player)) return;
                        if (menu?.GamepadButton(player, button.Name) == true) { previous = null; return; }
                        Axis(button.Name.ToString(), 1);
                    };
                    pad.ButtonUp += (_, button) => Axis(button.Name.ToString(), 0);
                    pad.TriggerMoved += (_, axis) => Axis(axis.Index == 0 ? "LeftTrigger" : "RightTrigger", axis.Position);
                    pad.ThumbstickMoved += (_, stick) =>
                    {
                        if (menu?.Visible == true && MathF.Abs(stick.Y) > MathF.Abs(stick.X))
                        {
                            Axis(stick.Index == 0 ? "LeftY" : "RightY", stick.Y);
                            return;
                        }
                        Axis(stick.Index == 0 ? "LeftX" : "RightX", stick.X);
                        Axis(stick.Index == 0 ? "LeftY" : "RightY", stick.Y);
                    };
                    break;
            }
        }
    }
}
