using System.Numerics;
using Silk.NET.Input;
using Silk.NET.Windowing;
using Toy3D.UI;

internal static class PanelInput
{
    public static void Connect(RenderPanel panel, IInputContext input, IWindow window)
    {
        Vector2 Pixels(Vector2 point)
        {
            var size = window.Size;
            var framebuffer = window.FramebufferSize;
            return point * new Vector2((float)framebuffer.X / Math.Max(1, size.X), (float)framebuffer.Y / Math.Max(1, size.Y));
        }

        foreach (var mouse in input.Mice)
        {
            mouse.MouseMove += (_, position) => panel.Move(Pixels(position));
            mouse.MouseDown += (m, button) => { if (button == MouseButton.Left) panel.Down(Pixels(m.Position)); };
            mouse.MouseUp += (m, button) => { if (button == MouseButton.Left) panel.Up(Pixels(m.Position)); };
            mouse.Scroll += (m, wheel) => { panel.Move(Pixels(m.Position)); panel.Wheel(wheel.Y); };
        }
        foreach (var keyboard in input.Keyboards)
            keyboard.KeyChar += (_, c) => { if (panel.Visible) panel.Canvas.Input(c); };
        window.FocusChanged += focused => { if (!focused) panel.Canvas.Blur(false); };
        Console.WriteLine("Render controls · H hide/show · B pin/dock · Ctrl+F search · Esc back");
    }

    public static bool HandleKey(RenderPanel panel, IKeyboard device, Key key)
    {
        var ui = panel.Canvas;
        bool ctrl = device.IsKeyPressed(Key.ControlLeft) || device.IsKeyPressed(Key.ControlRight);
        bool shift = device.IsKeyPressed(Key.ShiftLeft) || device.IsKeyPressed(Key.ShiftRight);
        if (ctrl && key == Key.F) { panel.Search(); return true; }
        if (key == Key.Escape && panel.Visible) { panel.Escape(); return true; }
        if (!ui.Editing && key == Key.H) { panel.ToggleVisibility(); return true; }
        if (!ui.Editing && key == Key.B) { panel.Pin(); return true; }
        if (!panel.Visible) return false;
        UiKey? action = key switch
        {
            Key.Tab => UiKey.Tab, Key.Enter or Key.KeypadEnter => UiKey.Enter,
            Key.Left => UiKey.Left, Key.Right => UiKey.Right, Key.Up => UiKey.Up, Key.Down => UiKey.Down,
            Key.Space => UiKey.Space, Key.Home => UiKey.Home, Key.End => UiKey.End,
            Key.Backspace => UiKey.Backspace, Key.Delete => UiKey.Delete,
            Key.A when ctrl => UiKey.SelectAll, _ => null,
        };
        return action is { } k && ui.Key(k, shift) || ui.Editing || ui.MenuOpen;
    }
}
