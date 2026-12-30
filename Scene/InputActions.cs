using System.Numerics;
using System.Text.Json;
using Toy3D.Assets;

namespace Toy3D.Scenes;

public sealed record InputBinding(string Action, string Control, float Scale = 1, float DeadZone = 0, int Player = 1);

/// <summary>Per-scene action map. Edges are observed once by Update and once by FixedUpdate, even on zero-step frames.</summary>
public sealed class InputActions
{
    private sealed class State
    {
        public readonly List<InputBinding> Bindings = [];
        public float Value;
        public int Down, Up;
    }

    public const string FileName = "Input.json";
    public const int MaxPlayers = 4;
    private readonly Dictionary<string, State>[] _players = Enumerable.Range(0, MaxPlayers)
        .Select(_ => new Dictionary<string, State>(StringComparer.OrdinalIgnoreCase)).ToArray();
    private readonly List<State> _states = [];
    private readonly Dictionary<string, float> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _impulses = [];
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
            foreach (var b in state.Bindings)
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
            foreach (var key in pad) bindings.Add(key with { Control = $"Pad{player}.{key.Control[4..]}", Player = player });
        Configure(bindings.ToArray());
    }

    public InputBinding[] Bindings => _states.SelectMany(s => s.Bindings).ToArray();

    public void Configure(InputBinding[] bindings)
    {
        if (bindings.Length is 0 or > 1024) throw new InvalidDataException("Invalid binding count.");
        foreach (var b in bindings)
            if (b == null || b.Player is < 1 or > MaxPlayers || !Name(b.Action) || !Name(b.Control) || !(b.DeadZone is >= 0 and < 1) ||
                !float.IsFinite(b.Scale) || MathF.Abs(b.Scale) > 1000)
                throw new InvalidDataException("Invalid action binding.");
        Reset();
        Revision++;
        _states.Clear();
        foreach (var actions in _players) actions.Clear();
        _values.Clear();
        foreach (var b in bindings)
        {
            var actions = Actions(b.Player);
            if (!actions.TryGetValue(b.Action, out var state))
            {
                actions[b.Action] = state = new();
                _states.Add(state);
            }
            state.Bindings.Add(b);
            _values.TryAdd(b.Control, 0);
        }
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
        if (!_values.TryGetValue(control, out float old) || old == value) return;
        _values[control] = Math.Clamp(value, -10000, 10000);
        foreach (var state in _states)
        {
            float total = 0;
            foreach (var binding in state.Bindings)
            {
                float raw = _values[binding.Control];
                total += MathF.CopySign(Math.Max(0, MathF.Abs(raw) - binding.DeadZone) / (1 - binding.DeadZone), raw) * binding.Scale;
            }
            bool held = Math.Abs(state.Value) >= 0.5f;
            state.Value = Math.Clamp(total, -1, 1);
            if (held == (Math.Abs(state.Value) >= 0.5f)) continue;
            if (held) state.Up = 3;
            else state.Down = 3;
        }
    }

    public void Delta(string control, float change)
    {
        if (!_values.TryGetValue(control, out float old)) return;
        Set(control, old + change);
        if (!_impulses.Contains(control, StringComparer.OrdinalIgnoreCase)) _impulses.Add(control);
    }

    public void DisconnectPad(int player)
    {
        if (player is < 1 or > MaxPlayers) throw new ArgumentOutOfRangeException(nameof(player));
        var prefix = player == 1 ? "Pad." : $"Pad{player}.";
        foreach (var key in _values.Keys)
            if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) Set(key, 0);
    }

    public void Reset()
    {
        foreach (var key in _values.Keys) _values[key] = 0;
        foreach (var state in _states) { state.Value = 0; state.Down = state.Up = 0; }
        _impulses.Clear();
        _phase = 1;
    }

    internal void BeginFixed() => _phase = 2;
    internal void Finish()
    {
        foreach (var state in _states)
        {
            state.Down &= ~_phase;
            state.Up &= ~_phase;
        }
        if (_phase == 1)
        {
            foreach (var control in _impulses) Set(control, 0);
            _impulses.Clear();
        }
        _phase = 1;
    }
}
