using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Silk.NET.Input;
using Silk.NET.Windowing;
using Toy3D.Scenes;
using static Tests;

internal static class PlayerInputCases
{
    // Subscribe through the same Silk.NET event surface as the Player. Invoke the typed
    // delegates directly so the measurement excludes proxy dispatch and argument boxing.
    public class Source : DispatchProxy
    {
        public readonly Dictionary<string, Delegate> Events = [];
        public readonly Dictionary<string, object> Lists = [];
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            string name = method!.Name;
            if (name.StartsWith("get_", StringComparison.Ordinal)) return Lists[name[4..]];
            bool add = name.StartsWith("add_", StringComparison.Ordinal);
            if (!add && !name.StartsWith("remove_", StringComparison.Ordinal)) throw new NotSupportedException(name);
            string key = name[(add ? 4 : 7)..];
            var previous = Events.GetValueOrDefault(key);
            var handler = (Delegate)args![0]!;
            var current = add ? Delegate.Combine(previous, handler) : Delegate.Remove(previous, handler);
            if (current == null) Events.Remove(key);
            else Events[key] = current;
            return null;
        }
    }

    private static Source Events(object device) => (Source)device;

    public static void Run()
    {
        var input = DispatchProxy.Create<IInputContext, Source>();
        var window = DispatchProxy.Create<IWindow, Source>();
        var keyboard = DispatchProxy.Create<IKeyboard, Source>();
        var mouse = DispatchProxy.Create<IMouse, Source>();
        var pad = DispatchProxy.Create<IGamepad, Source>();
        var other = DispatchProxy.Create<IGamepad, Source>();
        Events(input).Lists["Keyboards"] = new[] { keyboard };
        Events(input).Lists["Mice"] = new[] { mouse };
        Events(input).Lists["Gamepads"] = new[] { pad, other };
        var map = new InputActions();
        map.Configure([new("A", "Key.A"), new("Fire", "Mouse.Left"), new("Move", "Mouse.X"),
            new("X", "Pad.LeftX"), new("Y", "Pad.LeftY"), new("Trigger", "Pad.LeftTrigger"),
            new("Button", "Pad.A"), new("X", "Pad2.LeftX", Player: 2)]);
        using var devices = new GameInput(map, input, window, null);
        var keyDown = (Action<IKeyboard, Key, int>)Events(keyboard).Events["KeyDown"];
        var keyUp = (Action<IKeyboard, Key, int>)Events(keyboard).Events["KeyUp"];
        var mouseDown = (Action<IMouse, MouseButton>)Events(mouse).Events["MouseDown"];
        var mouseUp = (Action<IMouse, MouseButton>)Events(mouse).Events["MouseUp"];
        var move = (Action<IMouse, Vector2>)Events(mouse).Events["MouseMove"];
        var stick = (Action<IGamepad, Thumbstick>)Events(pad).Events["ThumbstickMoved"];
        var trigger = (Action<IGamepad, Trigger>)Events(pad).Events["TriggerMoved"];
        var press = (Action<IGamepad, Button>)Events(pad).Events["ButtonDown"];
        var release = (Action<IGamepad, Button>)Events(pad).Events["ButtonUp"];
        var connection = (Action<IInputDevice, bool>)Events(input).Events["ConnectionChanged"];
        var focus = (Action<bool>)Events(window).Events["FocusChanged"];
        RunEvents(2048);
        const int frames = 16384;
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        RunEvents(frames);
        double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[Device input] {frames} frames, {elapsed:F2} ms, {bytes} B");
        Check(bytes == 0);
        Check(map.Axis("X") == .75f && map.Axis("Y") == -.5f && map.Axis("Trigger") == .75f);
        Check(!map.Held("Button") && !map.Held("A") && !map.Held("Fire"));
        focus(false);
        move(mouse, new(10, 0));
        keyDown(keyboard, Key.A, 0);
        Check(!map.Held("A") && !map.Held("X") && !map.Held("Move"));
        focus(true);
        move(mouse, new(20, 0));
        Check(map.Axis("Move") == 0);
        move(mouse, new(21, 0));
        Check(map.Axis("Move") == 1);
        stick(pad, new(0, .9f, 0));
        ((Action<IGamepad, Thumbstick>)Events(other).Events["ThumbstickMoved"])(other, new(0, .7f, 0));
        connection(pad, false);
        connection(pad, false);
        Check(Events(pad).Events.Count == 0 && !map.Held("X") && map.Held("X", 2));
        stick(pad, new(0, 1, 0));
        Check(!map.Held("X"));
        for (int i = 0; i < 128; i++)
        {
            connection(pad, true);
            connection(pad, true);
            var handlers = Events(pad).Events;
            Check(handlers.Count == 4 && handlers.Values.All(handler => handler.GetInvocationList().Length == 1));
            stick(pad, new(0, -.6f, 0));
            Check(map.Axis("X") == -.6f && map.Axis("X", 2) == .7f);
            connection(pad, false);
            Check(handlers.Count == 0 && map.Axis("X") == 0 && map.Axis("X", 2) == .7f);
        }
        connection(pad, true);
        var third = DispatchProxy.Create<IGamepad, Source>();
        var fourth = DispatchProxy.Create<IGamepad, Source>();
        var fifth = DispatchProxy.Create<IGamepad, Source>();
        var sixth = DispatchProxy.Create<IGamepad, Source>();
        connection(third, true);
        connection(fourth, true);
        connection(fifth, true);
        connection(sixth, true);
        connection(fifth, false);
        var next = (Action<IGamepad, Thumbstick>)Events(sixth).Events["ThumbstickMoved"];
        next(sixth, new(0, .9f, 0));
        Check(!map.Held("X") && map.Axis("X", 2) == .7f && Events(fifth).Events.Count == 0);
        connection(pad, false);
        next(sixth, new(0, .9f, 0));
        Check(map.Axis("X") == .9f && map.Axis("X", 2) == .7f);

        keyDown(keyboard, Key.A, 0);
        mouseDown(mouse, MouseButton.Left);
        connection(keyboard, false);
        Check(!map.Held("A") && map.Held("Fire") && map.Held("Move") && map.Held("X", 2));
        connection(mouse, false);
        Check(!map.Held("Fire") && !map.Held("Move") && map.Axis("X") == .9f && map.Axis("X", 2) == .7f);
        keyDown(keyboard, Key.A, 0);
        mouseDown(mouse, MouseButton.Left);
        Check(Events(keyboard).Events.Count == 0 && Events(mouse).Events.Count == 0 && !map.Held("A") && !map.Held("Fire"));
        connection(keyboard, true);
        connection(mouse, true);
        keyDown(keyboard, Key.A, 0);
        mouseDown(mouse, MouseButton.Left);
        Check(map.Held("A") && map.Held("Fire"));
        devices.Dispose();
        connection(pad, true);
        next(sixth, new(0, 1, 0));
        Check(!map.Held("A") && !map.Held("Fire") && !map.Held("X"));
        foreach (var source in new object[] { input, window, keyboard, mouse, pad, other, third, fourth, fifth, sixth })
            Check(Events(source).Events.Count == 0);

        [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
        void RunEvents(int iterations)
        {
            for (int i = 0; i < iterations; i++)
            {
                float axis = (i & 1) == 0 ? .25f : .75f;
                stick(pad, new(0, axis, -.5f));
                trigger(pad, new(0, axis));
                press(pad, new(ButtonName.A, 0, true));
                release(pad, new(ButtonName.A, 0, false));
                keyDown(keyboard, Key.A, 0);
                keyUp(keyboard, Key.A, 0);
                mouseDown(mouse, MouseButton.Left);
                mouseUp(mouse, MouseButton.Left);
                map.Finish();
                map.BeginFixed();
                map.Finish();
            }
        }
    }
}
