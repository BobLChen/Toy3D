using System.Numerics;
using Silk.NET.Input;
using Silk.NET.Windowing;
using Toy3D.Scenes;

internal static class GameInput
{
    public static void Menu(GameMenu menu, IInputContext context, IWindow window)
    {
        Vector2 Local(Vector2 p) => menu.Local(p * new Vector2(
            (float)window.FramebufferSize.X / Math.Max(1, window.Size.X),
            (float)window.FramebufferSize.Y / Math.Max(1, window.Size.Y)));
        foreach (var mouse in context.Mice)
        {
            mouse.MouseMove += (_, point) => { if (menu.Visible) menu.Canvas.Move(Local(point)); };
            mouse.MouseDown += (m, button) => { if (menu.Visible && button == MouseButton.Left) menu.Canvas.Down(Local(m.Position)); };
            mouse.MouseUp += (m, button) => { if (menu.Visible && button == MouseButton.Left) menu.Canvas.Up(Local(m.Position)); };
        }
        foreach (var keyboard in context.Keyboards)
            keyboard.KeyDown += (device, key, _) =>
            {
                if (key == Key.Escape) menu.Toggle();
                else if (menu.Visible && Enum.TryParse<Toy3D.UI.UiKey>(key.ToString(), out var command))
                    menu.Canvas.Key(command, device.IsKeyPressed(Key.ShiftLeft) || device.IsKeyPressed(Key.ShiftRight));
            };
        window.FocusChanged += focused => { if (!focused) menu.Canvas.Blur(false); };
    }

    public static void Connect(InputActions map, IInputContext context, IWindow window)
    {
        bool active = true;
        Vector2? previous = null;
        void Clear() { map.Reset(); previous = null; }
        window.FocusChanged += value => { active = value; Clear(); };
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
            if (active) map.Set(control, value);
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
                    keyboard.KeyDown += (_, key, _) => Set($"Key.{key}", 1);
                    keyboard.KeyUp += (_, key, _) => Set($"Key.{key}", 0);
                    break;
                case IMouse mouse:
                    mouse.MouseDown += (_, button) => Set($"Mouse.{button}", 1);
                    mouse.MouseUp += (_, button) => Set($"Mouse.{button}", 0);
                    mouse.Scroll += (_, wheel) => { if (active) map.Delta("Mouse.Wheel", wheel.Y); };
                    mouse.MouseMove += (_, point) =>
                    {
                        if (!active) return;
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
                    pad.ButtonDown += (_, button) => Axis(button.Name.ToString(), 1);
                    pad.ButtonUp += (_, button) => Axis(button.Name.ToString(), 0);
                    pad.TriggerMoved += (_, axis) => Axis(axis.Index == 0 ? "LeftTrigger" : "RightTrigger", axis.Position);
                    pad.ThumbstickMoved += (_, stick) =>
                    {
                        Axis(stick.Index == 0 ? "LeftX" : "RightX", stick.X);
                        Axis(stick.Index == 0 ? "LeftY" : "RightY", stick.Y);
                    };
                    break;
            }
        }
    }
}
