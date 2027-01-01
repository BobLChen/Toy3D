using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;

namespace Toy3D.Assets.Build;

internal static class ArtifactWriter
{
    public static void CompressSource(string file, string output, string digest, int length, CancellationToken token, bool replace = false)
    {
        if (!replace && File.Exists(output)) return;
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

    // Verify the exact bytes being staged. Legacy names identify the decompressed
    // bytes, so require one complete Brotli stream and cap expansion at the declared size.
    public static void CopyVerified(string source, string target, AssetRecord asset, CancellationToken token) =>
        Verify(source, asset, token, target);

    public static void Verify(string source, AssetRecord asset, CancellationToken token, string? target = null)
    {
        const int blockSize = 64 * 1024;
        bool compressed = asset.Storage == AssetStorage.Legacy;
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
        if (compressed ? input.Length is <= 0 or > ProjectPaths.MaxFile + 1024 * 1024 : input.Length != asset.Length)
            throw Invalid();
        using var output = target == null ? null : new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(compressed ? blockSize * 2 : blockSize);
        var decoder = default(BrotliDecoder);
        int remaining = asset.Length;
        bool complete = false;
        try
        {
            for (long left = input.Length; left > 0;)
            {
                token.ThrowIfCancellationRequested();
                if (complete) throw Invalid();
                var block = buffer.AsSpan(0, (int)Math.Min(left, blockSize));
                input.ReadExactly(block);
                left -= block.Length;
                output?.Write(block);
                if (!compressed)
                {
                    Append(block);
                    continue;
                }
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    var decoded = buffer.AsSpan(blockSize, Math.Min(blockSize, remaining + 1));
                    var status = decoder.Decompress(block, decoded, out int consumed, out int written);
                    Append(decoded[..written]);
                    block = block[consumed..];
                    if (status == OperationStatus.Done && block.IsEmpty) { complete = true; break; }
                    if (status == OperationStatus.NeedMoreData && block.IsEmpty) break;
                    if (status != OperationStatus.DestinationTooSmall || consumed + written == 0) throw Invalid();
                }
            }
            if (remaining != 0 || compressed && !complete || Convert.ToHexString(hash.GetHashAndReset()) != asset.Blob)
                throw Invalid();
        }
        finally
        {
            decoder.Dispose();
            ArrayPool<byte>.Shared.Return(buffer);
        }

        void Append(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length > remaining) throw Invalid();
            remaining -= bytes.Length;
            hash.AppendData(bytes);
        }
        InvalidDataException Invalid() => new($"Damaged build input '{asset.Path}'.");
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
