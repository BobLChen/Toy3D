using System.Text.Json;
using Toy3D.Assets;
using Toy3D.Scenes;
using static Tests;

internal static class ControlProfileCases
{
    public static void Run()
    {
        using var temp = new TestDirectory();
        var project = ProjectPaths.Create(Path.Combine(temp.Root, "Source"), "Controls");
        string profile = GameSession.ProfileDirectory(Guid.NewGuid(), temp.Root);
        string file = Path.Combine(profile, "Controls.json");
        var input = new InputActions();
        input.Rebind(0, new("Horizontal", "Key.J", -0.75f, 0.1f));
        input.Save(project);
        var before = File.ReadAllBytes(Path.Combine(project.Root, InputActions.FileName));
        var defaults = input.Bindings;
        var store = new ControlProfile(input, profile);
        Check(!Directory.Exists(profile) && store.Defaults.SequenceEqual(defaults));
        input.Set("Key.J", 1);
        Check(input.Pressed("Horizontal"));
        var edited = store.Defaults;
        int pad = Array.FindIndex(edited, b => b.Control == "Pad3.LeftX");
        int stick = Array.FindIndex(edited, b => b.Control == "Pad3.RightY");
        int jump = Array.FindIndex(edited, b => b.Control == "Key.Space");
        int fire = Array.FindIndex(edited, b => b.Control == "Mouse.Left");
        edited[0] = edited[0] with { Control = "Key.K" };
        edited[pad] = edited[pad] with { Control = "Pad3.RightY" };
        edited[stick] = edited[stick] with { Control = "Pad3.LeftX" };
        edited[jump] = edited[jump] with { Control = "Mouse.Left" };
        edited[fire] = edited[fire] with { Control = "Key.Space" };
        int revision = input.Revision;
        store.Apply(edited);
        Check(input.Revision != revision && !input.Pressed("Horizontal") && input.Axis("Horizontal") == 0);
        Check(input.KeyName("Jump") == "LMB" && input.KeyName("Fire") == "Space");
        Check(store.Defaults.SequenceEqual(defaults));
        input.Set("Key.J", 1);
        Check(input.Axis("Horizontal") == 0);
        input.Set("Key.K", 1);
        Check(input.Axis("Horizontal") == -0.75f);
        input.Set("Pad3.RightY", 0.1f);
        Check(input.Axis("Horizontal", 3) == 0);
        input.Set("Pad3.RightY", 1);
        Check(input.Axis("Horizontal", 3) == 1 && input.Axis("Horizontal", 2) == 0);

        InputActions Read(string folder, InputBinding[]? source = null)
        {
            var map = new InputActions();
            if (source == null) map.Load(project);
            else map.Configure(source);
            _ = new ControlProfile(map, folder);
            return map;
        }
        Check(Read(profile).Bindings.SequenceEqual(edited));
        Check(Read(GameSession.ProfileDirectory(Guid.NewGuid(), temp.Root)).Bindings.SequenceEqual(defaults));
        var shuffled = Read(profile, [new("Alt", "Key.P"), .. defaults]);
        Check(shuffled.Bindings.Skip(1).SequenceEqual(edited));
        var revised = Read(profile, [defaults[0] with { Scale = -1 }, .. defaults[1..]]);
        Check(revised.Bindings[0].Control == "Key.J" && revised.KeyName("Jump") == "LMB");
        byte[] saved = File.ReadAllBytes(file);
        using (var json = JsonDocument.Parse(saved)) Check(json.RootElement.GetArrayLength() == 5);
        foreach (var control in new[] { "Key.Escape", "Key.F1", "Key.F8", "Key.Unknown", "Key.5", "Key.D",
                     "key.d", "Mouse.X", "Mouse.Wheel", "Pad.A", "Pad3.RightX", "Key.B\n", "", null! })
        {
            var bad = store.Defaults;
            bad[0] = defaults[0] with { Control = control };
            Reject<InvalidDataException>(() => store.Apply(bad));
        }
        foreach (var changed in new[] { defaults[0] with { Action = "Other" }, defaults[0] with { Player = 2 },
                     defaults[0] with { DeadZone = 0 }, defaults[0] with { Scale = float.NaN }, null! })
            Reject<InvalidDataException>(() => store.Apply([changed, .. defaults[1..]]));
        foreach (var control in new[] { "Pad3.B", "Pad4.LeftX", "Pad3.Unknown", "Pad3.Start" })
        {
            var bad = store.Defaults;
            bad[pad] = bad[pad] with { Control = control };
            Reject<InvalidDataException>(() => store.Apply(bad));
        }
        Reject<InvalidDataException>(() => store.Apply([]));
        Check(saved.SequenceEqual(File.ReadAllBytes(file)) && input.Bindings.SequenceEqual(edited));

        var duplicate = new { Index = 0, Original = defaults[0], Control = "Key.U" };
        foreach (var data in new byte[][] { "{"u8.ToArray(), "null"u8.ToArray(), "[null]"u8.ToArray(),
                     new byte[2 * 1024 * 1024 + 1], JsonSerializer.SerializeToUtf8Bytes(new[] { duplicate, duplicate }),
                     JsonSerializer.SerializeToUtf8Bytes(new[] { duplicate with { Control = "Key.D" } }) })
        {
            File.WriteAllBytes(file, data);
            Check(Read(profile).Bindings.SequenceEqual(defaults));
            Check(File.ReadAllBytes(file).SequenceEqual(data));
        }
        File.Delete(file);
        Directory.CreateDirectory(file);
        try { store.Apply(defaults); throw new InvalidOperationException("Expected controls write failure."); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        Check(input.Bindings.SequenceEqual(edited) && !Directory.EnumerateFiles(profile).Any());
        Directory.Delete(file);
        store.Apply(defaults);
        Check(input.Bindings.SequenceEqual(defaults) && Read(profile).Bindings.SequenceEqual(defaults));
        Check(before.SequenceEqual(File.ReadAllBytes(Path.Combine(project.Root, InputActions.FileName))));

        // Intentional duplicate defaults can remain in place when an unrelated action is rebound.
        var shared = new InputActions();
        shared.Configure([new("Talk", "Key.E"), new("Open", "Key.E"), new("Jump", "Key.Z")]);
        var other = new ControlProfile(shared, profile);
        other.Apply([.. shared.Bindings[..2], new("Jump", "Key.B")]);
        shared.Set("Key.E", 1);
        Check(shared.Held("Talk") && shared.Held("Open") && shared.KeyName("Jump") == "B");
    }
}
