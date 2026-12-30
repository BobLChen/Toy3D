using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml.Linq;
using SkiaSharp;

namespace Toy3D.Assets.Build;

public static partial class GameRelease
{
    public static async Task MsixAsync(string folder, string output, string identity, string publisher, string version,
        string? certificate = null)
    {
        if (identity.Length is < 3 or > 50 || !char.IsAsciiLetterOrDigit(identity[0]) ||
            !char.IsAsciiLetterOrDigit(identity[^1]) || identity.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-')))
            throw new ArgumentException("Expected a package name with 3 to 50 ASCII letters, digits, dots or hyphens.");
        if (!Version.TryParse(version, out var v) || v.Major is < 1 or > 65535 || v.Minor > 65535 ||
            v.Build is < 0 or > 65535 || v.Revision is < 0 or > 65535 || v.ToString(4) != version)
            throw new ArgumentException("Expected four unsigned 16-bit version numbers with a positive major version.");
        if (certificate != null && (certificate.Length != 40 || certificate.Any(c => !char.IsAsciiHexDigit(c))))
            throw new ArgumentException("Expected a 40-digit hexadecimal signing certificate thumbprint.");
        if (publisher.Length is < 4 or > 8192 || publisher.Any(char.IsControl) ||
            !publisher.StartsWith("CN=", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected an X.500 publisher name starting with CN=.");
        string company;
        try
        {
            var subject = new X500DistinguishedName(publisher);
            company = subject.EnumerateRelativeDistinguishedNames().FirstOrDefault(r => r.GetSingleElementType().Value == "2.5.4.3")
                ?.GetSingleElementValue() ?? "";
        }
        catch (Exception e) when (e is CryptographicException or InvalidOperationException)
        {
            throw new ArgumentException("Invalid X.500 publisher.", e);
        }
        if (string.IsNullOrWhiteSpace(company)) throw new ArgumentException("Missing publisher common name.");

        string source = DirectoryRoot(folder);
        var target = Target(output, source);
        if (!target.Extension.Equals(".msix", StringComparison.OrdinalIgnoreCase)) throw new IOException("Expected an MSIX output.");
        var release = Read(source);
        string title = new ProjectPaths(Path.Combine(source, "Content")).Settings.Name;
        string sdk = WindowsSdk(certificate != null);
        var staging = target.Directory!.CreateSubdirectory(".toy-msix-" + Guid.NewGuid().ToString("N"));
        try
        {
            string PathInStage(string file) => Path.Combine(staging.FullName, file);
            var map = new List<string> { "[Files]" };
            void Map(string from, string to) => map.Add($"\"{from}\" \"{to.Replace('/', '\\')}\"");
            string manifest = PathInStage("AppxManifest.xml");
            DesktopManifest(title, identity, publisher, company, version).Save(manifest);
            Map(manifest, "AppxManifest.xml");
            foreach (int size in new[] { 44, 50, 150 })
            {
                string logo = $"Logo{size}.png";
                WriteLogo(PathInStage(logo), size);
                Map(PathInStage(logo), "Assets/" + logo);
            }
            foreach (var file in release.Files) Map(ProjectPaths.Resolve(source, file.Path), "Game/" + file.Path);
            string index = ProjectPaths.Resolve(source, Index);
            Map(index, "Game/" + Index);
            var indexData = File.ReadAllBytes(index);
            string mapping = PathInStage("Files.txt"), package = PathInStage("Game.msix");
            File.WriteAllLines(mapping, map, new UTF8Encoding(true));
            await RunSdk(sdk, "makeappx.exe", "pack", "/f", mapping, "/p", package, "/h", "SHA256");
            using (var zip = ZipFile.OpenRead(package))
            {
                var entries = zip.Entries.Where(e => e.FullName.StartsWith("Game/", StringComparison.Ordinal))
                    .ToDictionary(e => Uri.UnescapeDataString(e.FullName[5..]), StringComparer.OrdinalIgnoreCase);
                if (entries.Count != release.Files.Length + 1) throw new InvalidDataException("Unexpected MSIX file count.");
                foreach (var file in release.Files.Append(new Entry(Index, indexData.Length,
                    Convert.ToHexString(SHA256.HashData(indexData)))))
                {
                    if (!entries.TryGetValue(file.Path, out var entry) || entry.Length != file.Bytes)
                        throw new InvalidDataException($"Missing or truncated MSIX file '{file.Path}'.");
                    using var stream = entry.Open();
                    if (Convert.ToHexString(SHA256.HashData(stream)) != file.Hash)
                        throw new InvalidDataException($"MSIX content mismatch in '{file.Path}'.");
                }
            }
            if (certificate != null)
            {
                await RunSdk(sdk, "signtool.exe", "sign", "/fd", "SHA256", "/sha1", certificate, package);
                await RunSdk(sdk, "signtool.exe", "verify", "/pa", package);
            }
            File.Move(package, target.FullName);
        }
        finally
        {
            staging.Refresh();
            if (staging.Exists && !staging.Attributes.HasFlag(FileAttributes.ReparsePoint)) staging.Delete(true);
        }
    }

    private static string WindowsSdk(bool sign)
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Windows Kits", "10", "bin");
        if (OperatingSystem.IsWindows() && Directory.Exists(root))
        {
            foreach (var sdk in new DirectoryInfo(root).EnumerateDirectories()
                .Where(d => Version.TryParse(d.Name, out _)).OrderByDescending(d => Version.Parse(d.Name)))
            {
                string bin = Path.Combine(sdk.FullName, "x64");
                if (File.Exists(Path.Combine(bin, "makeappx.exe")) && (!sign || File.Exists(Path.Combine(bin, "signtool.exe"))))
                    return bin;
            }
        }
        throw new IOException("Install the x64 Windows SDK with MakeAppx and SignTool.");
    }

    private static async Task RunSdk(string sdk, string tool, params string[] arguments)
    {
        var info = new ProcessStartInfo(Path.Combine(sdk, tool))
        {
            WorkingDirectory = sdk, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (string arg in arguments) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new IOException($"Unable to run {tool}.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        string log = await stdout + await stderr;
        if (process.ExitCode != 0) throw new IOException($"{tool} failed. {log[Math.Max(0, log.Length - 2048)..]}");
    }

    private static XElement DesktopManifest(string title, string identity, string publisher, string company, string version)
    {
        XNamespace app = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
        XNamespace uap = "http://schemas.microsoft.com/appx/manifest/uap/windows10";
        XNamespace restricted = "http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities";
        return new XElement(app + "Package",
            new XAttribute(XNamespace.Xmlns + "uap", uap), new XAttribute(XNamespace.Xmlns + "rescap", restricted),
            new XAttribute("IgnorableNamespaces", "uap rescap"),
            new XElement(app + "Identity", new XAttribute("Name", identity), new XAttribute("Publisher", publisher),
                new XAttribute("Version", version), new XAttribute("ProcessorArchitecture", "x64")),
            new XElement(app + "Properties", new XElement(app + "DisplayName", title),
                new XElement(app + "PublisherDisplayName", company), new XElement(app + "Logo", @"Assets\Logo50.png")),
            new XElement(app + "Dependencies", new XElement(app + "TargetDeviceFamily",
                new XAttribute("Name", "Windows.Desktop"), new XAttribute("MinVersion", "10.0.19041.0"),
                new XAttribute("MaxVersionTested", "10.0.26100.0"))),
            new XElement(app + "Resources", new XElement(app + "Resource", new XAttribute("Language", "en-US"))),
            new XElement(app + "Applications", new XElement(app + "Application", new XAttribute("Id", "Game"),
                new XAttribute("Executable", @"Game\Toy3D.exe"), new XAttribute("EntryPoint", "Windows.FullTrustApplication"),
                new XElement(uap + "VisualElements", new XAttribute("DisplayName", title), new XAttribute("Description", title),
                    new XAttribute("Square150x150Logo", @"Assets\Logo150.png"), new XAttribute("Square44x44Logo", @"Assets\Logo44.png"),
                    new XAttribute("BackgroundColor", "#10172A")))),
            new XElement(app + "Capabilities", new XElement(restricted + "Capability", new XAttribute("Name", "runFullTrust"))));
    }

    private static void WriteLogo(string file, int size)
    {
        using var image = new SKBitmap(size, size);
        using var canvas = new SKCanvas(image);
        canvas.Clear(new SKColor(16, 23, 42));
        canvas.Scale(size / 100f);
        using var paint = new SKPaint { IsAntialias = true };
        void Face(SKColor color, params SKPoint[] points)
        {
            using var path = new SKPath();
            path.AddPoly(points);
            paint.Color = color;
            canvas.DrawPath(path, paint);
        }
        Face(new(141, 250, 225), new(50, 10), new(84, 29), new(50, 48), new(16, 29));
        Face(new(35, 188, 191), new(14, 33), new(48, 52), new(48, 91), new(14, 72));
        Face(new(83, 117, 245), new(86, 33), new(52, 52), new(52, 91), new(86, 72));
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = File.Create(file);
        png.SaveTo(stream);
    }
}
