using System.Security.Cryptography;
using Toy3D.Scenes;

namespace Toy3D.Assets.Build;

/// <summary>Shared snapshot on a trusted filesystem with exclusive create and atomic rename (including SMB).
/// An exchange either publishes a local transaction or returns a newer revision to merge. It never does both.</summary>
public sealed class LiveScene
{
    public sealed record Revision(long Number, Guid Author, Guid Selection, ReadOnlyMemory<byte> Content);
    private const int Limit = 16 * 1024 * 1024;
    private const int HeaderSize = 8 + 1 + 16 + 32 + 8 + 16 + 16;
    private static ReadOnlySpan<byte> Magic => "ToyLive1"u8;
    private readonly Guid _session;
    private readonly byte[] _seed;
    public Guid Author { get; } = Guid.NewGuid();
    public string FileName { get; }
    public bool Prefab { get; }
    public Revision Initial { get; }

    private LiveScene(string file, byte[] baseline, bool prefab, SceneWorld? host)
    {
        FileName = Path.GetFullPath(file);
        if (!FileName.EndsWith(".toylive", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(FileName).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("Select a .toylive session file.");
        if (baseline.Length is 0 or > Limit) throw new InvalidDataException("Invalid base scene size.");
        Prefab = prefab;
        _seed = SHA256.HashData(baseline);
        if (host != null)
        {
            var initial = new SceneMerge(baseline, baseline, host.Serialize(), prefab, host.Schema).Resolve();
            _session = Guid.NewGuid();
            Initial = new(1, Author, Guid.Empty, initial);
            Write(Initial, false);
        }
        else
        {
            using var reader = Open();
            _ = ReadHeader(reader, out _session, out var seed);
            // A fresh editor may have a local checkout of either the initial asset or the latest saved revision.
            if (!_seed.AsSpan().SequenceEqual(seed))
            {
                if (!ReadContent(reader).AsSpan().SequenceEqual(baseline))
                    throw new InvalidDataException("Open the same base asset or the latest shared revision before joining.");
                _seed = seed;
            }
            Initial = new(0, Guid.Empty, Guid.Empty, baseline.ToArray());
        }
    }

    public static LiveScene Start(string file, byte[] baseline, SceneWorld host, bool prefab = false) =>
        new(file, baseline, prefab, host);

    public static LiveScene Join(string file, byte[] baseline, bool prefab = false) =>
        new(file, baseline, prefab, null);

    private BinaryReader Open()
    {
        if (File.GetAttributes(FileName).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Session files cannot be links.");
        return new(new FileStream(FileName, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));
    }

    private Revision ReadHeader(BinaryReader reader, out Guid session, out byte[] seed)
    {
        if (reader.BaseStream.Length is <= HeaderSize or > HeaderSize + Limit ||
            !reader.ReadBytes(8).AsSpan().SequenceEqual(Magic) || reader.ReadByte() != (Prefab ? 1 : 0))
            throw new InvalidDataException("Invalid shared scene or prefab header.");
        session = new Guid(reader.ReadBytes(16));
        seed = reader.ReadBytes(32);
        long number = reader.ReadInt64();
        Guid author = new(reader.ReadBytes(16)), selection = new(reader.ReadBytes(16));
        if (number < 1 || session == Guid.Empty || author == Guid.Empty)
            throw new InvalidDataException("Invalid session revision.");
        return new(number, author, selection, default);
    }

    private static byte[] ReadContent(BinaryReader reader)
    {
        byte[] bytes = new byte[checked((int)reader.BaseStream.Length - HeaderSize)];
        reader.BaseStream.ReadExactly(bytes);
        return bytes;
    }

    private void Write(Revision revision, bool replace)
    {
        if (revision.Content.Length is 0 or > Limit) throw new InvalidDataException("Invalid live scene size.");
        using var data = new MemoryStream(HeaderSize + revision.Content.Length);
        using var writer = new BinaryWriter(data);
        writer.Write(Magic);
        writer.Write((byte)(Prefab ? 1 : 0));
        writer.Write(_session.ToByteArray());
        writer.Write(_seed);
        writer.Write(revision.Number);
        writer.Write(revision.Author.ToByteArray());
        writer.Write(revision.Selection.ToByteArray());
        writer.Write(revision.Content.Span);
        ProjectPaths.WriteAtomic(FileName, data.GetBuffer().AsSpan(0, (int)data.Length), overwrite: replace);
    }

    /// <summary>Input is a normalized local snapshot from SceneWorld.Serialize. Unchanged polls read only the header.
    /// Reconcile a remote revision against the previous common content before submitting another edit.</summary>
    public Revision Exchange(Revision common, ReadOnlyMemory<byte> local, Guid selection = default)
    {
        bool publish = !common.Content.Span.SequenceEqual(local.Span);
        if (publish && local.Length is 0 or > Limit) throw new InvalidDataException("Invalid local scene size.");
        using var guard = publish ? new FileStream(FileName + ".edit.tmp", FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 1, FileOptions.DeleteOnClose) : null;
        using (var reader = Open())
        {
            var head = ReadHeader(reader, out var session, out var seed);
            if (session != _session || !seed.AsSpan().SequenceEqual(_seed) || head.Number < common.Number)
                throw new InvalidDataException("Session replaced or rolled back. Rejoin to review the new document.");
            if (head.Number != common.Number) return head with { Content = ReadContent(reader) };
            if (publish && !common.Content.Span.SequenceEqual(ReadContent(reader)))
                throw new InvalidDataException("Session contents changed outside the editor. Refusing to overwrite.");
        }
        if (!publish) return common;
        // Never put an invalid intermediate prefab, a different scene or a broken reference into the session.
        var content = new SceneMerge(common.Content, common.Content, local, Prefab).Resolve();
        var next = new Revision(checked(common.Number + 1), Author, selection, content);
        Write(next, true);
        return next;
    }
}
