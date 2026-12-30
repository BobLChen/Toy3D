using System.Numerics;
using Silk.NET.Input;
using Silk.NET.Windowing;
using Toy3D.Scenes;

internal static class GameInput
{
    public static void Connect(InputActions map, IInputContext context, IWindow window)
    {
        bool active = true;
        Vector2? previous = null;
        void Clear() { map.Reset(); previous = null; }
        window.FocusChanged += value => { active = value; Clear(); };
        var connected = new HashSet<IInputDevice>();
        foreach (var device in context.Keyboards.Cast<IInputDevice>().Concat(context.Mice).Concat(context.Gamepads)) Attach(device);
        context.ConnectionChanged += (device, online) =>
        {
            if (online) Attach(device);
            else Clear();
        };

        void Set(string control, float value)
        {
            if (active) map.Set(control, value);
        }

        void Attach(IInputDevice device)
        {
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
                    pad.ButtonDown += (_, button) => Set($"Pad.{button.Name}", 1);
                    pad.ButtonUp += (_, button) => Set($"Pad.{button.Name}", 0);
                    pad.TriggerMoved += (_, axis) => Set(axis.Index == 0 ? "Pad.LeftTrigger" : "Pad.RightTrigger", axis.Position);
                    pad.ThumbstickMoved += (_, stick) =>
                    {
                        Set(stick.Index == 0 ? "Pad.LeftX" : "Pad.RightX", stick.X);
                        Set(stick.Index == 0 ? "Pad.LeftY" : "Pad.RightY", stick.Y);
                    };
                    break;
            }
        }
    }
}
