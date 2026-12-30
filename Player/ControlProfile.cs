using System.Text.Json;
using Silk.NET.Input;
using Toy3D.Assets;
using Toy3D.Scenes;

/// <summary>Local changes to a project's input map. Keeps the original action, scale, dead zone and player.</summary>
internal sealed class ControlProfile
{
    private sealed record Change(int Index, InputBinding Original, string Control);
    private const int Limit = 2 * 1024 * 1024;
    private readonly string _folder;
    private readonly InputActions _map;
    private readonly InputBinding[] _defaults;
    internal enum Kind { None, KeyboardMouse, Button, Stick }
    internal readonly record struct DeviceGroup(Kind Kind, int Pad = 0);
    private static readonly Dictionary<string, DeviceGroup> Groups = CreateGroups();
    public InputBinding[] Defaults => [.. _defaults];

    // Keyboard and mouse buttons share one set. Each controller owns separate button and stick groups.
    private static Dictionary<string, DeviceGroup> CreateGroups()
    {
        var groups = new Dictionary<string, DeviceGroup>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in Enum.GetValues<Key>())
            if (key is not (Key.Unknown or Key.Escape or Key.F1 or Key.F2 or Key.F3 or Key.F4 or Key.F8))
                groups[$"Key.{key}"] = new(Kind.KeyboardMouse);
        foreach (var button in Enum.GetValues<MouseButton>())
            if (button != MouseButton.Unknown) groups[$"Mouse.{button}"] = new(Kind.KeyboardMouse);
        for (int i = 1; i <= InputActions.MaxPlayers; i++)
        {
            string prefix = i == 1 ? "Pad." : $"Pad{i}.";
            foreach (var button in Enum.GetValues<ButtonName>())
                if (button is not (ButtonName.Unknown or ButtonName.Start)) groups[prefix + button] = new(Kind.Button, i);
            groups[prefix + "LeftTrigger"] = groups[prefix + "RightTrigger"] = new(Kind.Button, i);
            foreach (string axis in new[] { "LeftX", "LeftY", "RightX", "RightY" })
                groups[prefix + axis] = new(Kind.Stick, i);
        }
        return groups;
    }

    public static DeviceGroup Group(string control) => Groups.GetValueOrDefault(control);

    public ControlProfile(InputActions map, string folder)
    {
        _map = map;
        _folder = folder;
        _defaults = map.Bindings;
        try
        {
            string path = ProjectPaths.Resolve(folder, "Controls.json");
            if (!File.Exists(path)) return;
            var changes = JsonSerializer.Deserialize<Change[]>(ProjectPaths.ReadBytes(path, Limit), ProjectPaths.Json);
            if (changes == null || changes.Length > 1024) throw new InvalidDataException("Invalid controls.");
            var bindings = Defaults;
            var used = new HashSet<int>();
            foreach (var change in changes)
            {
                if (change?.Original == null || change.Control == null) throw new InvalidDataException("Missing control.");
                int index = change.Index;
                // An update can reorder or retire actions. Never apply an override by ordinal alone.
                if ((uint)index >= _defaults.Length || _defaults[index] != change.Original)
                {
                    index = Array.IndexOf(_defaults, change.Original);
                    if (index < 0 || index != Array.LastIndexOf(_defaults, change.Original)) continue;
                }
                if (!used.Add(index)) throw new InvalidDataException("Duplicate override.");
                bindings[index] = _defaults[index] with { Control = change.Control };
            }
            Validate(bindings);
            if (used.Count != 0) map.Configure(bindings);
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Console.Error.WriteLine("[Input] Cannot load local bindings. Using project defaults.");
        }
    }

    private List<Change> Validate(InputBinding[] bindings)
    {
        if (bindings.Length != _defaults.Length) throw new InvalidDataException("Input map changed.");
        var changes = new List<Change>();
        var occupied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < bindings.Length; ++i)
            if (_defaults[i] == bindings[i]) occupied.Add(_defaults[i].Control);
        for (int i = 0; i < bindings.Length; ++i)
        {
            var original = _defaults[i];
            var next = bindings[i];
            if (original == next) continue;
            if (next?.Control == null || next != (original with { Control = next.Control }) ||
                Group(next.Control).Kind == Kind.None || Group(next.Control) != Group(original.Control) || !occupied.Add(next.Control))
                throw new InvalidDataException("Invalid or conflicting binding.");
            changes.Add(new(i, original, next.Control));
        }
        return changes;
    }

    public void Apply(InputBinding[] bindings)
    {
        var changes = Validate(bindings);
        var data = JsonSerializer.SerializeToUtf8Bytes(changes, ProjectPaths.Json);
        if (data.Length > Limit) throw new InvalidDataException("Controls exceed size limit.");
        Directory.CreateDirectory(_folder);
        ProjectPaths.WriteAtomic(ProjectPaths.Resolve(_folder, "Controls.json"), data);
        _map.Configure(bindings);
    }
}
