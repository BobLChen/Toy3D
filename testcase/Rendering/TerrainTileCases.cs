using System.Buffers.Binary;
using System.Diagnostics;
using Toy3D.Assets;
using Toy3D.Rendering;
using static Tests;

internal static class TerrainTileCases
{
    public static void Run()
    {
        const int count = CoastTerrain.PageSize;
        byte[] bytes = new byte[1 + count * sizeof(float)];
        float[] expected = new float[count];
        var random = new Random(17);
        for (int i = 0; i < count; i++)
        {
            float h = i == 0 ? -32000 : i == count - 1 ? 32000 : random.NextSingle() * 64000 - 32000;
            expected[i] = h;
            Write(i, h);
        }
        // The first sample is deliberately unaligned.
        ReadOnlySpan<float> values = CoastTerrain.DecodeTile(bytes.AsSpan(1));
        Check(values.SequenceEqual(expected));
        Reject<InvalidDataException>(() => CoastTerrain.DecodeTile(bytes));
        Reject<InvalidDataException>(() => CoastTerrain.DecodeTile(bytes.AsSpan(2)));
        foreach (int i in new[] { 0, 1, 7, 8, 16, 512, count - 2, count - 1 })
        {
            foreach (float bad in new[] { float.NaN, float.NegativeInfinity, float.PositiveInfinity,
                MathF.BitIncrement(32000f), MathF.BitDecrement(-32000f) })
            {
                Write(i, bad);
                Reject<InvalidDataException>(() => CoastTerrain.DecodeTile(bytes.AsSpan(1)));
            }
            Write(i, expected[i]);
        }
        const int reads = 4096;
        float sum = 0;
        long before = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < reads; i++) sum += CoastTerrain.DecodeTile(bytes.AsSpan(1))[i % count];
        long end = Stopwatch.GetTimestamp();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(float.IsFinite(sum) && (!BitConverter.IsLittleEndian || allocated == 0));
        Console.WriteLine($"[R32] {reads} reads of {count} samples, {Stopwatch.GetElapsedTime(start, end).TotalMilliseconds:F2} ms, {allocated} B");

        var digest = new string('A', 64);
        var record = new AssetRecord(Guid.NewGuid(), "TERRAIN/6/-2147483648_2147483647.r32", AssetKind.Binary,
            digest, digest, count * sizeof(float), []);
        var catalog = new AssetCatalog(new(1, [record]));
        CoastTerrain.Address key = new(int.MinValue, int.MaxValue, 6);
        Check(CoastTerrain.HeightTile(catalog, key) == record);
        Check(CoastTerrain.HeightTile(catalog, default) == null);
        before = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        int hits = 0;
        for (int i = 0; i < 65536; i++)
            if (CoastTerrain.HeightTile(catalog, i % 2 == 0 ? key : new(i, -i, i % 7)) != null) hits++;
        end = Stopwatch.GetTimestamp();
        allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"[R32] 65536 tile lookups, {hits} hits, {Stopwatch.GetElapsedTime(start, end).TotalMilliseconds:F2} ms, {allocated} B");
        Check(hits == 32768);
        Check(allocated == 0);

        void Write(int i, float value) => BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(1 + i * 4), value);
    }
}
