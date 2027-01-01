using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;

namespace Toy3D.Assets.Build;

internal static class ArtifactWriter
{
    public static void CompressSource(string file, string output, string digest, int length, CancellationToken token)
    {
        if (File.Exists(output)) return;
        ProjectPaths.WriteAtomic(output, destination =>
        {
            using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 1, FileOptions.SequentialScan);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var encoder = new BrotliStream(destination, CompressionLevel.Fastest, leaveOpen: true);
            var buffer = ArrayPool<byte>.Shared.Rent(Math.Min(length, 64 * 1024));
            try
            {
                for (int left = length; left > 0;)
                {
                    token.ThrowIfCancellationRequested();
                    var block = buffer.AsSpan(0, Math.Min(left, buffer.Length));
                    source.ReadExactly(block);
                    hash.AppendData(block);
                    encoder.Write(block);
                    left -= block.Length;
                }
                // The content-addressed name came from discovery. Never publish a newer
                // version of the file under that name, even if its size did not change.
                if (source.ReadByte() != -1 || Convert.ToHexString(hash.GetHashAndReset()) != digest)
                    throw new IOException($"Source changed during import: {Path.GetFileName(file)}.");
                token.ThrowIfCancellationRequested();
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        });
    }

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
