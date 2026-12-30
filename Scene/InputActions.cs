using System.Numerics;
using System.Text.Json;
using Toy3D.Assets;

namespace Toy3D.Scenes;

public sealed record InputBinding(string Action, string Control, float Scale = 1, float DeadZone = 0);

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
    private readonly Dictionary<string, State> _actions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, float> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _impulses = [];
    private int _phase = 1;
    public Vector2 Pointer { get; set; }
    public float Axis(string action) => _actions.GetValueOrDefault(action)?.Value ?? 0;
    public bool Held(string action) => Math.Abs(Axis(action)) >= 0.5f;
    public bool Pressed(string action) => (_actions.GetValueOrDefault(action)?.Down & _phase) is > 0;
    public bool Released(string action) => (_actions.GetValueOrDefault(action)?.Up & _phase) is > 0;
    public string KeyName(string action, float sign = 1)
    {
        if (_actions.TryGetValue(action, out var state))
            foreach (var b in state.Bindings)
                if (b.Control.StartsWith("Key.", StringComparison.OrdinalIgnoreCase) && b.Scale * sign > 0)
                    return b.Control[4..] switch { "ShiftLeft" or "ShiftRight" => "Shift", var key => key };
        return "–";
    }

    public Vector2 Movement
    {
        get
        {
            var v = new Vector2(Axis("Horizontal"), Axis("Vertical"));
            return v.LengthSquared() > 1 ? Vector2.Normalize(v) : v;
        }
    }

    public InputActions()
    {
        Configure([
            new("Horizontal", "Key.A", -1), new("Horizontal", "Key.D"), new("Horizontal", "Pad.LeftX", 1, 0.16f),
            new("Vertical", "Key.W"), new("Vertical", "Key.S", -1), new("Vertical", "Pad.LeftY", -1, 0.16f),
            new("Jump", "Key.Space"), new("Jump", "Pad.A"), new("Sprint", "Key.ShiftLeft"), new("Sprint", "Pad.LeftBumper"),
            new("Fire", "Mouse.Left"), new("Fire", "Pad.RightTrigger"), new("Use", "Key.E"), new("Use", "Pad.X"),
            new("LookX", "Mouse.X", 0.05f), new("LookY", "Mouse.Y", 0.05f),
            new("LookX", "Pad.RightX", 1, 0.16f), new("LookY", "Pad.RightY", 1, 0.16f), new("Zoom", "Mouse.Wheel"),
        ]);
    }

    public InputBinding[] Bindings => _actions.Values.SelectMany(s => s.Bindings).ToArray();

    public void Configure(InputBinding[] bindings)
    {
        if (bindings.Length is 0 or > 1024) throw new InvalidDataException("Invalid binding count.");
        foreach (var b in bindings)
            if (b == null || !Name(b.Action) || !Name(b.Control) || !(b.DeadZone is >= 0 and < 1) ||
                !float.IsFinite(b.Scale) || MathF.Abs(b.Scale) > 1000)
                throw new InvalidDataException("Invalid action binding.");
        Reset();
        _actions.Clear();
        _values.Clear();
        foreach (var b in bindings)
        {
            if (!_actions.TryGetValue(b.Action, out var state)) _actions[b.Action] = state = new();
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
        foreach (var state in _actions.Values)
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

    public void Reset()
    {
        foreach (var key in _values.Keys) _values[key] = 0;
        foreach (var state in _actions.Values) { state.Value = 0; state.Down = state.Up = 0; }
        _impulses.Clear();
        _phase = 1;
    }

    internal void BeginFixed() => _phase = 2;
    internal void Finish()
    {
        foreach (var state in _actions.Values)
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
