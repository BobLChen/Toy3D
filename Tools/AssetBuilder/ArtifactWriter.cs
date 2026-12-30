using System.Security.Cryptography;

namespace Toy3D.Assets.Build;

internal static class ArtifactWriter
{
    // A file is published only after the producer has closed every field and the final digest is known.
    public static (string Blob, int Length) Save(string directory, Action<Stream> encode)
    {
        Directory.CreateDirectory(directory);
        string tmp = ProjectPaths.Resolve(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            int length;
            string blob;
            using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                encode(file);
                if (file.Length is <= 0 or > ProjectPaths.MaxFile) throw new InvalidDataException("Invalid asset size.");
                length = checked((int)file.Length);
                file.Position = 0;
                blob = Convert.ToHexString(SHA256.HashData(file));
            }
            string output = ProjectPaths.Resolve(directory, blob + ".t3a");
            if (File.Exists(output))
            {
                using var existing = File.OpenRead(output);
                if (existing.Length == length && Convert.ToHexString(SHA256.HashData(existing)) == blob)
                    return (blob, length);
            }
            File.Move(tmp, output, overwrite: true);
            return (blob, length);
        }
        finally { File.Delete(tmp); }
    }
}
