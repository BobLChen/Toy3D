using System.IO.Compression;
using System.Text.Json.Nodes;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using static Tests;

internal static class ReleaseCases
{
    public static void Run()
    {
        using var temp = new TestDirectory();
        string Folder(string name) => Path.Combine(temp.Root, name);
        string Package(string name, bool changed)
        {
            var root = Folder(name);
            Directory.CreateDirectory(Path.Combine(root, "Content"));
            File.WriteAllText(Path.Combine(root, "Content", ProjectPaths.SettingsFile), "{}");
            File.WriteAllText(Path.Combine(root, "Toy3D.exe"), "test data");
            File.WriteAllText(Path.Combine(root, "Content", changed ? "new" : "old"), "reusable");
            if (!changed) File.WriteAllText(Path.Combine(root, "Removed"), "obsolete");
            else File.WriteAllText(Path.Combine(root, "Duplicate"), "v2");
            File.WriteAllText(Path.Combine(root, "Edited"), changed ? "v2" : "v1");
            return root;
        }

        string a = Package("A", false), b = Package("B", true), patch = Folder("Patch"), installed = Folder("Installed");
        var first = GameRelease.Create(a);
        var second = GameRelease.Create(b);
        Check(first != second && GameRelease.Verify(a) == first && GameRelease.Verify(b) == second);
        Reject<IOException>(() => GameRelease.Create(a));
        Reject<IOException>(() => GameRelease.CreatePatch(a, b, Path.Combine(b, "nested")));
        Check(GameRelease.CreatePatch(a, b, patch) == 1);
        string payload = Directory.EnumerateFiles(Path.Combine(patch, "Objects")).Single();
        Check(File.ReadAllText(payload) == "v2");
        Check(GameRelease.ApplyPatch(a, patch, installed) == second);
        Check(GameRelease.Verify(installed) == second && GameRelease.Verify(a) == first);
        Check(File.Exists(Path.Combine(installed, "Content", "new")) && !File.Exists(Path.Combine(installed, "Removed")));
        Reject<IOException>(() => GameRelease.ApplyPatch(a, patch, installed));
        Reject<InvalidDataException>(() => GameRelease.ApplyPatch(b, patch, Folder("Wrong")));
        var zip = Folder("PC.zip");
        GameRelease.Archive(installed, zip);
        using (var package = ZipFile.OpenRead(zip))
            Check(package.Entries.Count == 6 && package.GetEntry(GameRelease.Index) != null &&
                package.GetEntry("Content/new") != null);
        Reject<IOException>(() => GameRelease.Archive(installed, zip));

        void Msix(string id = "Toy3D.Test", string publisher = "CN=Toy3D", string version = "1.0.0.0",
            string? certificate = null, string file = "Game.msix") =>
            GameRelease.MsixAsync(installed, Folder(file), id, publisher, version, certificate).GetAwaiter().GetResult();
        foreach (string id in new[] { "a", "Bad/Name", ".Start", "invalid space", new string('A', 51) })
            Reject<ArgumentException>(() => Msix(id));
        foreach (string invalid in new[] { "0.1.0.0", "1.0.0", "1.0.0.-1", "1.0.0.65536", "1.0.0.0.0", "1.00.0.0" })
            Reject<ArgumentException>(() => Msix(version: invalid));
        Reject<ArgumentException>(() => Msix(publisher: "Toy3D"));
        Reject<ArgumentException>(() => Msix(publisher: "CN=Bad\nName"));
        Reject<ArgumentException>(() => Msix(certificate: "fd /a"));
        Reject<ArgumentException>(() => Msix(certificate: new string('Z', 40)));
        Reject<IOException>(() => Msix(file: "Game.exe"));
        Reject<IOException>(() => Msix(file: "Installed/Game.msix"));
        Check(!File.Exists(Folder("Game.msix")) && !Directory.EnumerateDirectories(temp.Root, ".toy-msix-*").Any());

        File.WriteAllText(payload, "xx");
        Reject<InvalidDataException>(() => GameRelease.ApplyPatch(a, patch, Folder("Damaged")));
        Check(!Directory.Exists(Folder("Damaged")) && !Directory.EnumerateDirectories(temp.Root, ".toy-update-*").Any());
        string descriptor = Path.Combine(patch, "Update.json");
        var json = JsonNode.Parse(File.ReadAllText(descriptor))!;
        foreach (var path in new[] { "../escape", "/root", "C:/drive", "Device/CON.txt", "Name:stream" })
        {
            json["Target"]!["Files"]![0]!["Path"] = path;
            File.WriteAllText(descriptor, json.ToJsonString());
            Reject<InvalidDataException>(() => GameRelease.ApplyPatch(a, patch, Folder("Unsafe")));
        }
        Check(!File.Exists(Folder("escape")) && !Directory.Exists(Folder("Unsafe")));
        File.AppendAllText(Path.Combine(installed, "Edited"), "!");
        Reject<InvalidDataException>(() => GameRelease.Verify(installed));
        Check(GameRelease.Verify(a) == first);
    }
}
