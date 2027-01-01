using System.Diagnostics;
using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Toy3D.Assets;
using Toy3D.Assets.Build;
using static Tests;

internal static class ClipStorageCases
{
    internal static void Run()
    {
        const int tracks = 96, keys = 256, loads = 6;
        using var temp = new TestDirectory();
        var project = ProjectPaths.Create(temp.Root, "Clip");
        var builder = new ProjectBuilder(project);
        var values = new ModelTrack[tracks];
        for (int i = 0; i < tracks; i++)
        {
            var kind = (TrackType)(i % 4);
            var points = new ModelKey[keys];
            for (int j = 0; j < keys; j++)
                points[j] = new(3 + (j / 2) * 0.125, new Vector4(i, j, j - i, kind == TrackType.Rotation ? 1 : i % 5),
                    (byte)(j % 8));
            values[i] = new(i, kind, kind == TrackType.Property ? "属性/弯曲" : "", points);
        }
        values[^1] = new(0, TrackType.Scale, "", []);
        var clip = new ModelAnimation(3, 19, values)
        {
            Events = [new(3, "开场"), new(8.25, "Left"), new(8.25, "Right"), new(19, "结束")],
        };
        var raw = JsonSerializer.SerializeToUtf8Bytes(clip, new JsonSerializerOptions(ProjectPaths.Json)
            { IncludeFields = true, WriteIndented = false });
        string source = Path.Combine(project.Sources, "Sample.anim");
        File.WriteAllBytes(source, raw);
        var asset = builder.Build().Catalog["Sample.anim"];
        using var assets = new AssetManager(project, 0);
        var file = new ProjectAssetStore(project).Location(asset);
        using (var first = assets.AcquireAnimation(asset.Id)) Verify(first.Value);
        long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        for (int i = 0; i < loads; i++)
        {
            using var lease = assets.AcquireAnimation(asset.Id);
            Check(lease.Value.Tracks.Length == tracks && lease.Value.Events.Length == 4);
        }
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds / loads;
        long allocated = (GC.GetAllocatedBytesForCurrentThread() - before) / loads;
        Console.WriteLine($"[Clip] {asset.Storage}, {new FileInfo(file).Length} B on disk, {ms:F2} ms, {allocated} B/load");
        Check(assets.ResidentCount == 0 && builder.Build().Reused == 1);
        Check(asset.Storage == AssetStorage.Library && allocated < 1024 * 1024);

        var duplicate = Path.Combine(project.Sources, "Pretty.anim");
        File.WriteAllBytes(duplicate, JsonSerializer.SerializeToUtf8Bytes(clip,
            new JsonSerializerOptions(ProjectPaths.Json) { IncludeFields = true }));
        Check(builder.Build().Catalog["Pretty.anim"].Blob == asset.Blob);
        var prior = File.ReadAllBytes(project.Manifest);
        File.WriteAllText(source, """{"Start":1,"End":0,"Tracks":[]}""");
        Reject<InvalidDataException>(() => builder.Build());
        Check(prior.AsSpan().SequenceEqual(File.ReadAllBytes(project.Manifest)));
        File.WriteAllBytes(source, raw);

        // Read the former JSON/Brotli envelope without rebuilding a project.
        string digest = Convert.ToHexString(SHA256.HashData(raw));
        var legacy = asset with { Blob = digest, Length = raw.Length, Storage = AssetStorage.Legacy };
        using (var stream = File.Create(new ProjectAssetStore(project).Location(legacy)))
        using (var writer = new BrotliStream(stream, CompressionLevel.Fastest))
            writer.Write(raw);
        using (var old = new AssetManager(new AssetCatalog(new(1, [legacy])), new ProjectAssetStore(project)))
        using (var first = old.AcquireAnimation(asset.Id)) Verify(first.Value);

        static ModelAnimation Decode(byte[] bytes) =>
            ModelAnimation.Load(AssetFile.Open(new MemoryStream(bytes), AssetKind.Animation));
        var packed = File.ReadAllBytes(file);
        Verify(Decode(packed));
        Reject<InvalidDataException>(() => Decode(packed[..^1]));
        packed[^1] ^= 1;
        Reject<InvalidDataException>(() => Decode(packed));
        byte[] Fixture(Action<AssetWriter> write) => AssetFile.Encode(AssetKind.Animation, fields =>
        {
            fields.Field(1, w => { w.Write(0d); w.Write(1d); });
            fields.Field(3, w => w.Write7BitEncodedInt(0));
            write(fields);
        });
        Reject<InvalidDataException>(() => Decode(Fixture(f => f.Field(2, w => w.Write7BitEncodedInt(0)))));
        Reject<InvalidDataException>(() => Decode(Fixture(f => f.Field(4, w => w.Write7BitEncodedInt(int.MaxValue)))));
        Reject<InvalidDataException>(() => Decode(Fixture(f => f.Field(4, w =>
        {
            w.Write7BitEncodedInt(1);
            w.Write(1.5d);
            w.Write("out of range");
        }))));
        Check(Decode(Fixture(_ => { })).Events.Length == 0);
        using (var untouched = new MemoryStream())
        {
            Reject<InvalidDataException>(() => (clip with { Events = [new(0, "early")] }).Save(untouched));
            Check(untouched.Length == 0);
        }

        foreach (int count in new[] { 1, 63, 64, 65, 129 })
        {
            // Former FBX layout stores a three-component value for position.
            var data = AssetFile.Encode(AssetKind.Animation, fields =>
            {
                fields.Field(1, w => { w.Write(0d); w.Write(2d); });
                fields.Field(2, w =>
                {
                    w.Write7BitEncodedInt(1);
                    w.Write7BitEncodedInt(7);
                    w.Write((byte)TrackType.Position);
                    w.Write("");
                    w.Write7BitEncodedInt(count);
                    for (int i = 0; i < count; i++)
                    {
                        w.Write(i / 64d);
                        w.Write((float)i);
                        w.Write((float)-i);
                        w.Write(0.25f);
                        w.Write((byte)i);
                    }
                });
            });
            var positions = Decode(data).Tracks.Single().Keys;
            Check(positions.Length == count);
            for (int i = 0; i < positions.Length; i++)
                Check(positions[i] == new ModelKey(i / 64d, new(i, -i, 0.25f, 0), (byte)i));
        }

        void Verify(ModelAnimation loaded)
        {
            Check(loaded.Start == clip.Start && loaded.End == clip.End);
            Check(loaded.Events.SequenceEqual(clip.Events));
            Check(loaded.Tracks.Length == clip.Tracks.Length);
            for (int i = 0; i < tracks; i++)
            {
                var track = loaded.Tracks[i];
                var expected = values[i];
                Check(track.Element == expected.Element && track.Type == expected.Type && track.Property == expected.Property);
                Check(track.Keys.SequenceEqual(expected.Keys));
            }
        }
    }
}
