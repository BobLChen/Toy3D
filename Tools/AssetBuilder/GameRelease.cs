using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Toy3D.Assets.Build;

/// <summary>File-level release manifests for trusted builds. Hashes detect damage, they do not authenticate a publisher.</summary>
public static partial class GameRelease
{
    public const string Index = "Toy3D.release.json";
    private const string Delta = "Update.json";
    private sealed record Entry(string Path, long Bytes, string Hash);
    private sealed record Manifest(int Format, Entry[] Files);
    private sealed record Patch(string From, Manifest Target);

    public static string Create(string folder) => Create(folder, default);

    public static string Create(string folder, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string root = DirectoryRoot(folder);
        var manifest = Scan(root, token);
        var bytes = Write(ProjectPaths.Resolve(root, Index), manifest, token);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static string Verify(string folder) => Id(Read(DirectoryRoot(folder)));

    private static string Id(Manifest manifest) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(manifest, ProjectPaths.Json)));

    private static string DirectoryRoot(string path)
    {
        var info = new DirectoryInfo(path);
        if (!info.Exists || info.Parent == null) throw new DirectoryNotFoundException("Select a release directory.");
        for (var item = info; item != null; item = item.Parent)
            if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Cannot follow a link.");
        return Path.TrimEndingDirectorySeparator(info.FullName);
    }

    // If a destination is supplied, validate the very same blocks we hand to it.
    // ZIP and patch writers keep their output private until the entire scan succeeds.
    private static Manifest Scan(string root, CancellationToken token = default, Manifest? expected = null,
        Func<Entry, DateTime, Stream?>? destination = null)
    {
        var paths = new List<(string Name, DateTime Modified)>();
        ScanFolder(new DirectoryInfo(root));
        paths.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.Name, b.Name));
        var result = expected ?? new Manifest(1, new Entry[paths.Count]);
        if (expected != null)
        {
            for (int i = 0; i < paths.Count; i++)
            {
                if (i >= expected.Files.Length) throw Mismatch(paths[i].Name);
                int order = StringComparer.Ordinal.Compare(paths[i].Name, expected.Files[i].Path);
                if (order != 0) throw Mismatch(order < 0 ? paths[i].Name : expected.Files[i].Path);
            }
            if (paths.Count < expected.Files.Length) throw Mismatch(expected.Files[paths.Count].Path);
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            for (int i = 0; i < paths.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var (relative, modified) = paths[i];
                using var data = new FileStream(ProjectPaths.Resolve(root, relative), FileMode.Open,
                    FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
                long length = data.Length;
                var entry = expected?.Files[i];
                if (entry != null && entry.Bytes != length) throw Mismatch(relative);
                using var output = entry == null ? null : destination?.Invoke(entry, modified);
                for (long left = length; left > 0;)
                {
                    token.ThrowIfCancellationRequested();
                    var block = buffer.AsSpan(0, (int)Math.Min(buffer.Length, left));
                    data.ReadExactly(block);
                    hash.AppendData(block);
                    output?.Write(block);
                    left -= block.Length;
                }
                string digest = Convert.ToHexString(hash.GetHashAndReset());
                if (data.Length != length || entry != null && digest != entry.Hash) throw Mismatch(relative);
                if (entry == null) result.Files[i] = new(relative, length, digest);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        token.ThrowIfCancellationRequested();
        if (expected == null) Validate(result);
        return result;

        static InvalidDataException Mismatch(string path) =>
            new($"Unexpected, absent or damaged release file '{path}'.");

        void ScanFolder(DirectoryInfo folder)
        {
            foreach (var item in folder.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Unexpected link in build.");
                if (item is DirectoryInfo sub) { ScanFolder(sub); continue; }
                string relative = Path.GetRelativePath(root, item.FullName).Replace('\\', '/');
                if (relative != Index) paths.Add((relative, item.LastWriteTime));
            }
        }
    }

    private static void Validate(Manifest? manifest)
    {
        if (manifest is not { Format: 1, Files.Length: > 0 }) throw new InvalidDataException("Invalid release manifest.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Index };
        string? previous = null;
        foreach (var file in manifest.Files)
        {
            if (file == null || file.Bytes < 0 || file.Hash is not { Length: 64 } ||
                file.Hash.Any(c => !char.IsAsciiHexDigitUpper(c)) || ProjectPaths.Normalize(file.Path) != file.Path ||
                !seen.Add(file.Path) || StringComparer.Ordinal.Compare(previous, file.Path) >= 0)
                throw new InvalidDataException("Invalid release file entry.");
            foreach (var component in file.Path.Split('/'))
            {
                string name = component.Split('.')[0].TrimEnd().ToUpperInvariant();
                if (name is "CON" or "AUX" or "PRN" or "NUL" or "CONIN$" or "CONOUT$" ||
                    name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal) ||
                    name.StartsWith("LPT", StringComparison.Ordinal)) && "0123456789¹²³".Contains(name[3]))
                    throw new InvalidDataException("Reserved Windows path.");
            }
            previous = file.Path;
        }
        if (!seen.Contains("Toy3D.exe") || !seen.Contains("Content/" + ProjectPaths.SettingsFile))
            throw new InvalidDataException("Missing player or project settings.");
    }

    private static Manifest Read(string folder) => Read(folder, out _);

    private static Manifest Read(string folder, out byte[] index, Func<Entry, DateTime, Stream?>? destination = null)
    {
        var manifest = ProjectPaths.ReadJson<Manifest>(ProjectPaths.Resolve(folder, Index), out index);
        Validate(manifest);
        return Scan(folder, expected: manifest, destination: destination);
    }

    private static byte[] Write<T>(string name, T value, CancellationToken token = default)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(value, ProjectPaths.Json);
        if (data.Length > 16 * 1024 * 1024) throw new InvalidDataException("Release manifest too large.");
        token.ThrowIfCancellationRequested();
        ProjectPaths.WriteAtomic(name, data, overwrite: false);
        return data;
    }

    public static int CreatePatch(string oldFolder, string newFolder, string output)
    {
        string first = DirectoryRoot(oldFolder), second = DirectoryRoot(newFolder);
        var original = Read(first);
        var found = original.Files.Select(f => f.Hash).ToHashSet(StringComparer.Ordinal);
        int changed = 0;
        Stage(output, first, second, staging =>
        {
            Directory.CreateDirectory(ProjectPaths.Resolve(staging, "Objects"));
            var target = Read(second, out _, (file, _) =>
            {
                if (!found.Add(file.Hash)) return null;
                changed++;
                return new FileStream(ProjectPaths.Resolve(staging, "Objects/" + file.Hash),
                    FileMode.CreateNew, FileAccess.Write, FileShare.None);
            });
            Write(ProjectPaths.Resolve(staging, Delta), new Patch(Id(original), target));
        });
        return changed;
    }

    public static string ApplyPatch(string oldFolder, string patchFolder, string output)
    {
        string first = DirectoryRoot(oldFolder), patch = DirectoryRoot(patchFolder);
        var original = Read(first);
        var delta = ProjectPaths.ReadJson<Patch>(ProjectPaths.Resolve(patch, Delta));
        if (Id(original) != delta.From) throw new InvalidDataException("Patch requires a different base release.");
        Validate(delta.Target);
        var existing = original.Files.DistinctBy(f => f.Hash).ToDictionary(f => f.Hash);
        Stage(output, first, patch, staging =>
        {
            foreach (var file in delta.Target.Files)
            {
                if (existing.TryGetValue(file.Hash, out var local))
                    Copy(first, local.Path, staging, file.Path, file.Bytes);
                else Copy(patch, "Objects/" + file.Hash, staging, file.Path, file.Bytes);
            }
            Write(ProjectPaths.Resolve(staging, Index), delta.Target);
            Read(staging);
        });
        return Id(delta.Target);
    }

    private static void Copy(string root, string source, string staging, string name, long length)
    {
        string output = ProjectPaths.Resolve(staging, name);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        using var input = File.OpenRead(ProjectPaths.Resolve(root, source));
        if (input.Length != length) throw new InvalidDataException("Release file length mismatch.");
        using var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        input.CopyTo(file);
    }

    private static FileInfo Target(string output, params string[] inputs)
    {
        var result = new FileInfo(output);
        if (result.Directory == null || result.Exists || Directory.Exists(result.FullName))
            throw new IOException("Select a new output path.");
        for (var folder = result.Directory; folder != null; folder = folder.Parent)
        {
            if (inputs.Contains(folder.FullName, StringComparer.OrdinalIgnoreCase) ||
                folder.Exists && folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Select a destination outside the input directories and links.");
        }
        result.Directory.Create();
        return result;
    }

    private static void Stage(string output, string first, string second, Action<string> write)
    {
        var target = Target(output, first, second);
        var staging = target.Directory!.CreateSubdirectory(".toy-update-" + Guid.NewGuid().ToString("N"));
        try
        {
            write(staging.FullName);
            Directory.Move(staging.FullName, target.FullName);
        }
        finally
        {
            staging.Refresh();
            if (staging.Exists && !staging.Attributes.HasFlag(FileAttributes.ReparsePoint)) staging.Delete(true);
        }
    }

    public static void Archive(string folder, string output)
    {
        string source = DirectoryRoot(folder);
        var target = Target(output, source);
        if (!target.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)) throw new IOException("Expected a ZIP output.");
        string path = target.FullName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                Stream Open(string name, DateTime modified)
                {
                    var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
                    entry.LastWriteTime = modified.Year is >= 1980 and <= 2107 ? modified : new DateTime(1980, 1, 1);
                    return entry.Open();
                }
                Read(source, out var index, (file, modified) => Open(file.Path, modified));
                using var manifest = Open(Index, File.GetLastWriteTime(ProjectPaths.Resolve(source, Index)));
                manifest.Write(index);
            }
            File.Move(path, target.FullName);
        }
        finally { File.Delete(path); }
    }
}
