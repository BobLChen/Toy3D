using System.Numerics;
using System.Text.Json;
using Toy3D.Assets;

namespace Toy3D.Scenes;

public sealed record InputBinding(string Action, string Control, float Scale = 1, float DeadZone = 0, int Player = 1);

/// <summary>Per-scene action map. Edges are observed once by Update and once by FixedUpdate, even on zero-step frames.</summary>
public sealed class InputActions
{
    private sealed class Control
    {
        public readonly List<State> Targets = [];
        public float Value;
        public bool Impulse;
    }

    private sealed class State
    {
        public readonly List<(InputBinding Binding, Control Source)> Bindings = [];
        public float Value;
        public int Down, Up;
        public bool PendingReset;
    }

    public const string FileName = "Input.json";
    public const int MaxPlayers = 4;
    private static readonly string[] PadPrefixes = Enumerable.Range(1, MaxPlayers)
        .Select(index => index == 1 ? "Pad." : $"Pad{index}.").ToArray();
    public static string PadPrefix(int player) => player is >= 1 and <= MaxPlayers
        ? PadPrefixes[player - 1] : throw new ArgumentOutOfRangeException(nameof(player));
    private readonly Dictionary<string, State>[] _players = Enumerable.Range(0, MaxPlayers)
        .Select(_ => new Dictionary<string, State>(StringComparer.OrdinalIgnoreCase)).ToArray();
    private readonly List<State> _states = [];
    private readonly Dictionary<string, Control> _controls = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Control> _impulses = [];
    private readonly List<State> _edges = [], _resets = [];
    private int _phase = 1;
    public int Revision { get; private set; }
    public Vector2 Pointer { get; set; }
    private Dictionary<string, State> Actions(int player) => player is >= 1 and <= MaxPlayers
        ? _players[player - 1] : throw new ArgumentOutOfRangeException(nameof(player));

    public float Axis(string action, int player = 1) => Actions(player).GetValueOrDefault(action)?.Value ?? 0;
    public bool Held(string action, int player = 1) => Math.Abs(Axis(action, player)) >= 0.5f;
    public bool Pressed(string action, int player = 1) => (Actions(player).GetValueOrDefault(action)?.Down & _phase) is > 0;
    public bool Released(string action, int player = 1) => (Actions(player).GetValueOrDefault(action)?.Up & _phase) is > 0;
    public string KeyName(string action, float sign = 1, int player = 1)
    {
        if (Actions(player).TryGetValue(action, out var state))
            foreach (var (b, _) in state.Bindings)
                if (b.Scale * sign > 0)
                {
                    if (b.Control.StartsWith("Key.", StringComparison.OrdinalIgnoreCase))
                        return b.Control[4..] switch
                        {
                            "ShiftLeft" => "L Shift", "ShiftRight" => "R Shift",
                            "ControlLeft" => "L Ctrl", "ControlRight" => "R Ctrl",
                            "Left" => "←", "Right" => "→", "Up" => "↑", "Down" => "↓",
                            var key when key.StartsWith("Number", StringComparison.Ordinal) => key[6..],
                            var key => key,
                        };
                    if (b.Control.StartsWith("Mouse.", StringComparison.OrdinalIgnoreCase))
                        return b.Control[6..] switch { "Left" => "LMB", "Right" => "RMB", "Middle" => "MMB", var key => key };
                }
        return "–";
    }

    public Vector2 Movement => MovementFor(1);

    public Vector2 MovementFor(int player)
    {
        var v = new Vector2(Axis("Horizontal", player), Axis("Vertical", player));
        return v.LengthSquared() > 1 ? Vector2.Normalize(v) : v;
    }

    public InputActions()
    {
        List<InputBinding> bindings = [
            new("Horizontal", "Key.A", -1), new("Horizontal", "Key.D"), new("Horizontal", "Pad.LeftX", 1, 0.16f),
            new("Vertical", "Key.W"), new("Vertical", "Key.S", -1), new("Vertical", "Pad.LeftY", -1, 0.16f),
            new("Jump", "Key.Space"), new("Jump", "Pad.A"), new("Sprint", "Key.ShiftLeft"), new("Sprint", "Pad.LeftBumper"),
            new("Fire", "Mouse.Left"), new("Fire", "Pad.RightTrigger"), new("Use", "Key.E"), new("Use", "Pad.X"),
            new("LookX", "Mouse.X", 0.05f), new("LookY", "Mouse.Y", 0.05f),
            new("LookX", "Pad.RightX", 1, 0.16f), new("LookY", "Pad.RightY", 1, 0.16f), new("Zoom", "Mouse.Wheel"),
            new("Horizontal", "Key.Left", -1, Player: 2), new("Horizontal", "Key.Right", Player: 2),
            new("Vertical", "Key.Up", Player: 2), new("Vertical", "Key.Down", -1, Player: 2),
            new("Jump", "Key.ControlRight", Player: 2), new("Sprint", "Key.ShiftRight", Player: 2),
        ];
        var pad = bindings.Where(b => b.Control.StartsWith("Pad.", StringComparison.Ordinal)).ToArray();
        for (int player = 2; player <= MaxPlayers; player++)
            foreach (var key in pad) bindings.Add(key with { Control = string.Concat(PadPrefix(player), key.Control.AsSpan(4)), Player = player });
        Configure(bindings.ToArray());
    }

    public InputBinding[] Bindings => _states.SelectMany(s => s.Bindings).Select(b => b.Binding).ToArray();

    public void Configure(InputBinding[] bindings)
    {
        if (bindings == null || bindings.Length is 0 or > 1024) throw new InvalidDataException("Invalid binding count.");
        foreach (var b in bindings)
            if (b == null || b.Player is < 1 or > MaxPlayers || !Name(b.Action) || !Name(b.Control) || !(b.DeadZone is >= 0 and < 1) ||
                !float.IsFinite(b.Scale) || MathF.Abs(b.Scale) > 1000)
                throw new InvalidDataException("Invalid action binding.");
        Reset();
        Revision++;
        _states.Clear();
        foreach (var actions in _players) actions.Clear();
        _controls.Clear();
        foreach (var b in bindings)
        {
            var actions = Actions(b.Player);
            if (!actions.TryGetValue(b.Action, out var state))
            {
                actions[b.Action] = state = new();
                _states.Add(state);
            }
            if (!_controls.TryGetValue(b.Control, out var source)) _controls.Add(b.Control, source = new());
            state.Bindings.Add((b, source));
            if (!source.Targets.Contains(state)) source.Targets.Add(state);
        }
        _edges.EnsureCapacity(_states.Count);
        _resets.EnsureCapacity(_states.Count);
        _impulses.EnsureCapacity(_controls.Count);
        static bool Name(string? name) => name is { Length: > 0 and <= 96 } && !name.Any(char.IsControl);
    }

    public void Rebind(int index, InputBinding binding)
    {
        var bindings = Bindings;
        bindings[index] = binding;
        Configure(bindings);
    }

    public void Load(ProjectPaths project)
    {
        string path = ProjectPaths.Resolve(project.Root, FileName);
        if (File.Exists(path)) Configure(ProjectPaths.ReadJson<InputBinding[]>(path));
    }

    public void Save(ProjectPaths project) => ProjectPaths.WriteAtomic(ProjectPaths.Resolve(project.Root, FileName),
        JsonSerializer.SerializeToUtf8Bytes(Bindings, ProjectPaths.Json));

    public void Set(string control, float value)
    {
        if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        if (_controls.TryGetValue(control, out var source)) Apply(source, value);
    }

    private void Apply(Control source, float value)
    {
        value = Math.Clamp(value, -10000, 10000);
        if (source.Value == value) return;
        source.Value = value;
        foreach (var state in source.Targets) Refresh(state);
    }

    private void Refresh(State state)
    {
        // Preserve binding order and sum before clamping, including duplicate
        // controls and opposite contributions to the same action.
        float total = 0;
        foreach (var (binding, source) in state.Bindings)
        {
            float raw = source.Value;
            total += MathF.CopySign(Math.Max(0, MathF.Abs(raw) - binding.DeadZone) / (1 - binding.DeadZone), raw) * binding.Scale;
        }
        bool held = Math.Abs(state.Value) >= 0.5f;
        state.Value = Math.Clamp(total, -1, 1);
        if (held == (Math.Abs(state.Value) >= 0.5f)) return;
        if ((state.Down | state.Up) == 0) _edges.Add(state);
        if (held) state.Up = 3;
        else state.Down = 3;
    }

    public void Delta(string control, float change)
    {
        if (!_controls.TryGetValue(control, out var source)) return;
        if (!float.IsFinite(change)) throw new ArgumentOutOfRangeException(nameof(change));
        Apply(source, source.Value + change);
        if (source.Impulse) return;
        source.Impulse = true;
        _impulses.Add(source);
    }

    public void DisconnectPad(int player) => Disconnect(PadPrefix(player));
    public void DisconnectKeyboard() => Disconnect("Key.");
    public void DisconnectMouse() => Disconnect("Mouse.");

    private void Disconnect(string prefix)
    {
        bool compact = false;
        foreach (var (name, source) in _controls)
        {
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (source.Impulse)
            {
                source.Impulse = false;
                compact = true;
            }
            Release(source);
        }
        // Preserve other devices' impulses and avoid a search and shift for every released control.
        if (compact) _impulses.RemoveAll(static source => !source.Impulse);
        FlushResets();
    }

    // A disconnect or an end-of-frame delta reset is one event. Releasing
    // opposite controls one at a time would invent an intermediate press.
    private void Release(Control source)
    {
        if (source.Value == 0) return;
        source.Value = 0;
        foreach (var state in source.Targets)
        {
            if (state.PendingReset) continue;
            state.PendingReset = true;
            _resets.Add(state);
        }
    }

    private void FlushResets()
    {
        foreach (var state in _resets)
        {
            state.PendingReset = false;
            Refresh(state);
        }
        _resets.Clear();
    }

    // A candidate scene shares this map with the window and the running scene. Preserve
    // unconsumed edges for both clocks, including impulses that still need their release.
    internal Action CaptureRollback()
    {
        int revision = Revision, phase = _phase;
        var pointer = Pointer;
        var bindings = Bindings;
        var controls = _controls.Where(c => c.Value.Value != 0 || c.Value.Impulse)
            .Select(c => (c.Key, c.Value.Value, c.Value.Impulse)).ToArray();
        var states = _states.Select(s => (s.Value, s.Down, s.Up)).ToArray();
        return () =>
        {
            if (Revision != revision)
            {
                // Bindings enumerates actions in _states order, preserving the index of each edge.
                Configure(bindings);
                Revision = revision;
            }
            else Reset();
            _phase = phase;
            Pointer = pointer;
            foreach (var (key, value, impulse) in controls)
            {
                var control = _controls[key];
                control.Value = value;
                control.Impulse = impulse;
                if (impulse) _impulses.Add(control);
            }
            for (int i = 0; i < states.Length; ++i)
            {
                var state = _states[i];
                (state.Value, state.Down, state.Up) = states[i];
                if ((state.Down | state.Up) != 0) _edges.Add(state);
            }
        };
    }

    public void Reset()
    {
        foreach (var source in _controls.Values) { source.Value = 0; source.Impulse = false; }
        foreach (var state in _states) { state.Value = 0; state.Down = state.Up = 0; }
        _impulses.Clear();
        _edges.Clear();
        _phase = 1;
    }

    internal void BeginFixed() => _phase = 2;
    internal void Finish()
    {
        int retained = 0;
        for (int i = 0; i < _edges.Count; i++)
        {
            var state = _edges[i];
            state.Down &= ~_phase;
            state.Up &= ~_phase;
            if ((state.Down | state.Up) != 0) _edges[retained++] = state;
        }
        _edges.RemoveRange(retained, _edges.Count - retained);
        if (_phase == 1 && _impulses.Count > 0)
        {
            foreach (var source in _impulses)
            {
                source.Impulse = false;
                Release(source);
            }
            _impulses.Clear();
            FlushResets();
        }
        _phase = 1;
    }
}
