using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Toy3D.Assets;

public sealed record ProjectSettings(string Name, string? StartupScene = null, int Version = 1, int CacheMB = 64);

public sealed class ProjectPaths
{
    public const string SettingsFile = "Project.toyproject";
    public const int MaxFile = 256 * 1024 * 1024;
    public static JsonSerializerOptions Json { get; } = new()
    {
        WriteIndented = true, AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 32, Converters = { new JsonStringEnumConverter() },
    };

    public string Root { get; }
    public string Sources => Resolve(Root, "Assets");
    public string Imported => Resolve(Root, "Imported");
    public string Library => Resolve(Root, "Library");
    public string Manifest => Resolve(Library, "catalog.json");
    public ProjectSettings Settings { get; private set; }

    public ProjectPaths(string root)
    {
        Root = Path.GetFullPath(root);
        Settings = ReadJson<ProjectSettings>(Resolve(Root, SettingsFile));
        Validate(Settings);
    }

    public static ProjectPaths Create(string root, string name)
    {
        var settings = new ProjectSettings(name);
        Validate(settings);
        Directory.CreateDirectory(root);
        using (var file = new FileStream(Resolve(root, SettingsFile), FileMode.CreateNew, FileAccess.Write))
            JsonSerializer.Serialize(file, settings, Json);
        var project = new ProjectPaths(root);
        Directory.CreateDirectory(project.Sources);
        Directory.CreateDirectory(project.Library);
        return project;
    }

    /// <summary>Select an entry from the cooked catalog for this run only. The on-disk settings stay unchanged.</summary>
    public ProjectPaths WithStartupScene(string path)
    {
        var entry = AssetCatalog.Open(this)[path];
        if (entry.Kind != AssetKind.Scene) throw new InvalidDataException("Expected a game scene.");
        var session = (ProjectPaths)MemberwiseClone();
        session.Settings = Settings with { StartupScene = entry.Path };
        return session;
    }

    public void Configure(ProjectSettings settings)
    {
        Validate(settings);
        WriteAtomic(Resolve(Root, SettingsFile), JsonSerializer.SerializeToUtf8Bytes(settings, Json));
        Settings = settings;
    }

    private static void Validate(ProjectSettings settings)
    {
        if (settings.Version != 1 || string.IsNullOrWhiteSpace(settings.Name) || settings.CacheMB is < 0 or > 4096)
            throw new InvalidDataException("Invalid project configuration.");
        if (settings.StartupScene != null) Normalize(settings.StartupScene);
    }

    private static readonly SearchValues<char> Invalid = InvalidCharacters();

    private static SearchValues<char> InvalidCharacters()
    {
        // Cover C0 and C1 controls plus reserved filename characters in one scan.
        Span<char> chars = stackalloc char[160];
        int count = 0;
        for (char c = '\0'; c < chars.Length; c++)
            if (char.IsControl(c) || ":*?\"<>|".Contains(c)) chars[count++] = c;
        return SearchValues.Create(chars[..count]);
    }

    public static string Normalize(string path)
    {
        string normalized = path?.Replace('\\', '/') ?? throw new InvalidDataException("Expected a relative path.");
        ValidateNormalized(normalized);
        return normalized;
    }

    internal static void ValidateNormalized(ReadOnlySpan<char> text)
    {
        if (text.IsWhiteSpace() || Path.IsPathRooted(text)) throw new InvalidDataException("Expected a relative path.");
        if (text.ContainsAny(Invalid))
            throw new InvalidDataException("Invalid project path.");
        foreach (var range in text.Split('/'))
        {
            var part = text[range];
            if (part.IsEmpty || part[^1] is '.' or ' ') throw new InvalidDataException("Invalid project path.");
        }
    }

    public static string Resolve(string root, string relative) => Resolve(root, relative, out _);

    /// <summary>Also report whether the last validated segment was an existing file at lookup time.</summary>
    public static string Resolve(string root, string relative, out bool fileExists)
    {
        string path = Path.GetFullPath(root);
        fileExists = false;
        ReadOnlySpan<char> text = Normalize(relative);
        foreach (var range in text.Split('/'))
        {
            path = Path.Join(path, text[range]);
            // Attributes covers files and directories in one query. Missing paths
            // return -1, which must not be interpreted as a set of attribute bits.
            var attributes = new FileInfo(path).Attributes;
            bool present = attributes != (FileAttributes)(-1);
            fileExists = present && (attributes & FileAttributes.Directory) == 0;
            if (present && (attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Project paths cannot follow links.");
        }
        return path;
    }

    public static T ReadJson<T>(string path) where T : class => ReadJson<T>(path, out _);

    public static T ReadJson<T>(string path, out byte[] bytes) where T : class
    {
        bytes = ReadBytes(path, 16 * 1024 * 1024);
        try { return JsonSerializer.Deserialize<T>(bytes, Json)
            ?? throw new InvalidDataException("Missing JSON object."); }
        catch (JsonException ex) { throw new InvalidDataException($"Invalid {Path.GetFileName(path)}.", ex); }
    }

    public static byte[] ReadBytes(string path, int max = MaxFile)
    {
        // ReadExactly already targets a full-size destination. Small metadata files
        // should not allocate a separate 4 KiB stream buffer on every scan.
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1);
        long length = input.Length;
        if (length > max) throw new InvalidDataException("File exceeds size limit.");
        var bytes = new byte[checked((int)length)];
        input.ReadExactly(bytes);
        return bytes;
    }

    public static void WriteAtomic(string path, ReadOnlySpan<byte> bytes) => WriteAtomic(path, bytes, overwrite: true);

    public static void WriteAtomic(string path, ReadOnlySpan<byte> bytes, bool overwrite) =>
        WriteAtomic(path, bytes, static (stream, data) => stream.Write(data), overwrite);

    /// <summary>Publish only after the synchronous writer and the file close have both succeeded.</summary>
    public static void WriteAtomic(string path, Action<Stream> write, bool overwrite = true)
    {
        ArgumentNullException.ThrowIfNull(write);
        WriteAtomic(path, write, static (stream, writer) => writer(stream), overwrite);
    }

    private static void WriteAtomic<T>(string path, T state, Action<Stream, T> write, bool overwrite)
        where T : allows ref struct
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output) write(output, state);
            File.Move(temporary, path, overwrite);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }
}
