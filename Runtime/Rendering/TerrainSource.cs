using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Toy3D.Assets;

namespace Toy3D.Rendering;

internal sealed partial class CoastTerrain
{
    internal readonly record struct Content(int Seed, bool Heightmap, bool Procedural, bool Pcg, AssetCatalog? Catalog, bool BeaconEnabled = true);

    public float Height(float x, float z) => _sampler.Height(x, z);

    private static float Fade(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / (b - a), 0, 1);
        return t * t * (3 - 2 * t);
    }

    internal static float ScalarNoise(float x, float z, int seed)
    {
        int u = (int)MathF.Floor(x), v = (int)MathF.Floor(z);
        float sx = Fade(0, 1, x - u), sz = Fade(0, 1, z - v);
        float a = float.Lerp(Hash(u, v, seed), Hash(u + 1, v, seed), sx);
        float b = float.Lerp(Hash(u, v + 1, seed), Hash(u + 1, v + 1, seed), sx);
        return float.Lerp(a, b, sz) * (2f / uint.MaxValue) - 1;
    }

    private static readonly Vector256<float> Frequencies = Octaves();

    private static Vector256<float> Octaves()
    {
        var result = Vector256<float>.Zero;
        float frequency = 0.004f;
        for (int i = 0; i < 7; i++)
        {
            result = result.WithElement(i, frequency);
            frequency *= 2.07f;
        }
        return result.WithElement(7, 0.0075f);
    }

    // Lanes 0..6 sample the seven ridge octaves. Lane 7 carries the broad island field.
    internal static Vector256<float> SampleOctaves(float wx, float wz, int worldSeed)
    {
        var x = Frequencies * wx + Vector256.Create(12.3f).WithElement(7, 0);
        var z = Frequencies * wz - Vector256.Create(3.7f).WithElement(7, 0);
        var ix = Vector256.Floor(x);
        var iz = Vector256.Floor(z);
        var u = Vector256.ConvertToInt32(ix).AsUInt32() * HashX;
        var v = Vector256.ConvertToInt32(iz).AsUInt32() * HashZ;
        var seed = Vector256.Create((uint)worldSeed * HashSeed);
        var nextU = u + Vector256.Create(HashX);
        var nextV = v + Vector256.Create(HashZ);
        var sx = Smooth(x - ix);
        var sz = Smooth(z - iz);
        var a = Vector256.Lerp(Mix(u ^ v ^ seed), Mix(nextU ^ v ^ seed), sx);
        var b = Vector256.Lerp(Mix(u ^ nextV ^ seed), Mix(nextU ^ nextV ^ seed), sx);
        return Vector256.Lerp(a, b, sz) * (2f / uint.MaxValue) - Vector256<float>.One;

        static Vector256<float> Smooth(Vector256<float> t) => t * t * (Vector256.Create(3f) - 2 * t);
        static Vector256<float> Mix(Vector256<uint> h)
        {
            h = (h ^ (h >> 16)) * MixFirst;
            h = (h ^ (h >> 15)) * MixSecond;
            return Vector256.ConvertToSingle(h ^ (h >> 16));
        }
    }

    // The span aliases the leased bytes on little-endian systems. Finish all
    // height and derivative reads before returning that lease to the cache.
    internal static ReadOnlySpan<float> DecodeTile(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != PageSize * sizeof(float)) throw new InvalidDataException("Height tile must contain 33×33 R32 samples.");
        ReadOnlySpan<float> heights;
        if (BitConverter.IsLittleEndian) heights = MemoryMarshal.Cast<byte, float>(bytes);
        else
        {
            var decoded = new float[PageSize];
            for (int j = 0; j < decoded.Length; j++) decoded[j] = BinaryPrimitives.ReadSingleLittleEndian(bytes[(j * 4)..]);
            heights = decoded;
        }
        int i = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            var max = Vector256.Create(32000f);
            ref float first = ref MemoryMarshal.GetReference(heights);
            for (; i <= heights.Length - Vector256<float>.Count; i += Vector256<float>.Count)
                if (!Vector256.LessThanOrEqualAll(Vector256.Abs(Vector256.LoadUnsafe(ref first, (nuint)i)), max))
                    throw new InvalidDataException("Height out of terrain range.");
        }
        for (; i < heights.Length; i++)
            if (!(Math.Abs(heights[i]) <= 32000)) throw new InvalidDataException("Height out of terrain range.");
        return heights;
    }

    internal static AssetRecord? HeightTile(AssetCatalog catalog, Address key)
    {
        // Direct integer formatting also avoids boxing on the non-AVX2 tier-0 path.
        const string prefix = "Terrain/", suffix = ".r32";
        Span<char> buffer = stackalloc char[prefix.Length + 3 * 11 + 2 + suffix.Length];
        prefix.CopyTo(buffer);
        int length = prefix.Length;
        length += Write(key.Level, buffer[length..]);
        buffer[length++] = '/';
        length += Write(key.X, buffer[length..]);
        buffer[length++] = '_';
        length += Write(key.Z, buffer[length..]);
        suffix.CopyTo(buffer[length..]);
        if (!catalog.TryGet(buffer[..(length + suffix.Length)], out var record)) return null;
        if (record.Kind != AssetKind.Binary || record.Length != PageSize * sizeof(float))
            throw new InvalidDataException($"Invalid height tile '{record.Path}'.");
        return record;

        static int Write(int value, Span<char> target) => value.TryFormat(target, out int count, provider: CultureInfo.InvariantCulture)
            ? count : throw new InvalidOperationException("Terrain address overflow.");
    }

    // Match the diagonal of the two triangles generated by geometry.glsl.
    internal static float Sample(ReadOnlySpan<Vector4> values, float x, float z)
    {
        if (values.Length != PageSize || !(x >= 0 && x <= Cells && z >= 0 && z <= Cells))
            throw new ArgumentOutOfRangeException(nameof(values));
        int ix = Math.Min(Cells - 1, (int)x), iz = Math.Min(Cells - 1, (int)z);
        int i = iz * Side + ix;
        float fx = x - ix, fz = z - iz;
        return fx + fz <= 1
            ? values[i].X * (1 - fx - fz) + values[i + 1].X * fx + values[i + Side].X * fz
            : values[i + Side + 1].X * (fx + fz - 1) + values[i + 1].X * (1 - fz) + values[i + Side].X * (1 - fx);
    }

    /// <summary>Immutable per generation. Worker threads never read fields of the live renderer.</summary>
    private sealed class Sampler(Content source, AssetManager? assets)
    {
        private readonly Content _source = source;
        public Content Source => _source;

        private AssetLease<byte[]>? Tile(Address key)
        {
            if (!_source.Heightmap || _source.Catalog == null || assets == null) return null;
            var record = HeightTile(_source.Catalog, key);
            if (record == null || assets.Catalog != _source.Catalog) return null;
            return assets.Acquire(record.Id);
        }

        private float Noise(float x, float z) => ScalarNoise(x, z, _source.Seed);

        public float Height(float x, float z)
        {
            if (!_source.Heightmap || !_source.Procedural) return 0;
            if (!_source.BeaconEnabled) return (Ridge(x, z, out _) - 1.19f) * 22 + Detail(x, z);

            // Outside the transition annulus the other field has zero weight.
            float distance = MathF.Sqrt(x * x + z * z);
            if (distance <= 52) return Land(x, z);
            float peaks = (Ridge(x, z, out float broad) - 1.19f) * 78 + 31 * broad;
            peaks *= float.Lerp(0.72f, 1.55f, Fade(170, 690, distance));
            // Soften the old Z half-space to avoid a 99 m cliff across LODs.
            if (x > 0 && z < 0) peaks -= 99 * Fade(0.08f, 0.38f, x / distance) * Fade(0, 0.25f, -z / distance);
            return distance >= 150 ? peaks : float.Lerp(Land(x, z), peaks, Fade(52, 150, distance));
        }

        private float Detail(float x, float z) =>
            Noise(x * 0.14f, z * 0.14f) + 0.37f * Noise(x * 0.54f, z * 0.54f) + 0.11f * Noise(x * 1.8f, z * 1.8f);

        private float Land(float x, float z)
        {
            float detail = Detail(x, z);
            float coast = -10 - x + 0.26f * z + 5 * Noise(z * 0.042f, 0.45f);
            float baseHeight = -4 + 10 * Fade(-7, 9, coast) + MathF.Max(coast - 12, 0) * 0.24f;
            float head = Vector2.Distance(new(x, z), new(Beacon.X, Beacon.Z));
            float platform = BeaconY - 11 * Fade(6.5f, 12, head + detail * 1.45f);
            float cliff = 4.2f - 0.62f * (16 - z) - x * 0.21f;
            float land = MathF.Max(MathF.Max(platform, baseHeight), cliff);
            return land + detail * float.Lerp(0.06f, 1.1f, Fade(5, 10, head));
        }

        private float Ridge(float x, float z, out float broad)
        {
            if (Vector256.IsHardwareAccelerated)
            {
                var values = SampleOctaves(x, z, _source.Seed);
                // Preserve the scalar summation order, including its rounding.
                broad = values[7];
                var ridges = Vector256<float>.One - Vector256.Abs(values);
                float sum = 0, weight = 1;
                for (int i = 0; i < 7; i++)
                {
                    sum += weight * ridges[i];
                    weight *= 0.54f;
                }
                return sum;
            }
            broad = _source.BeaconEnabled ? Noise(x * 0.0075f, z * 0.0075f) : 0;
            // A chain of distant islands with ridged, erosion-like octaves.
            float ridge = 0, amplitude = 1, frequency = 0.004f;
            for (int i = 0; i < 7; i++)
            {
                ridge += amplitude * (1 - MathF.Abs(Noise(x * frequency + 12.3f, z * frequency - 3.7f)));
                amplitude *= 0.54f;
                frequency *= 2.07f;
            }
            return ridge;
        }

        private void FillHeights(Page page, Vector2 start, float step, ReadOnlySpan<float> raw, CancellationToken token)
        {
            var heights = page.AllocateSource();
            for (int z = 0; z < Side; z++)
            {
                token.ThrowIfCancellationRequested();
                for (int x = 0; x < Side; x++)
                {
                    float wx = start.X + step * x, wz = start.Y + step * z;
                    int i = z * Side + x;
                    float h = raw.IsEmpty ? Height(wx, wz) : raw[i];
                    page.Low = Math.Min(page.Low, h);
                    page.High = Math.Max(page.High, h);
                    float e = step * 0.4f;
                    float dx = raw.IsEmpty ? (Height(wx + e, wz) - Height(wx - e, wz)) / (2 * e) :
                        (raw[i + (x < Cells ? 1 : 0)] - raw[i - (x > 0 ? 1 : 0)]) / ((x == 0 || x == Cells ? 1 : 2) * step);
                    float dz = raw.IsEmpty ? (Height(wx, wz + e) - Height(wx, wz - e)) / (2 * e) :
                        (raw[i + (z < Cells ? Side : 0)] - raw[i - (z > 0 ? Side : 0)]) / ((z == 0 || z == Cells ? 1 : 2) * step);
                    float grass = Fade(0.7f, 2.4f, h) * (1 - Fade(0.48f, 1.18f, MathF.Sqrt(dx * dx + dz * dz)));
                    heights[i] = new(h, dx, dz, grass);
                }
            }
        }

        public void Fill(Page page, CancellationToken token)
        {
            var key = page.Key;
            var start = key.Corner;
            float step = key.Size / (float)Cells;
            try
            {
                using var lease = Tile(key);
                if (lease != null)
                {
                    FillHeights(page, start, step, DecodeTile(lease.Value), token);
                    page.Authored = true;
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                // Retain coverage when a cached tile is missing, invalid or being replaced.
                page.Unavailable = true;
            }
            if (!page.Authored)
            {
                if (_source.Heightmap && _source.Procedural) FillHeights(page, start, step, [], token);
                else page.Low = page.High = 0;
            }
            if (!_source.Pcg || key.Level > 3 || page.High < -1.5f) return;
            int samples = key.Level == 0 ? 365 : key.Level == 1 ? 36 : 60;
            uint state = Hash(key.X, key.Z, _source.Seed + key.Level);
            float Next()
            {
                state = state * 1664525u + 1013904223u;
                return (state >> 8) * (1f / 16777216);
            }
            for (int i = 0; i < samples; i++)
            {
                int x = (int)(Next() * Cells), z = (int)(Next() * Cells);
                var v = page.Texels[z * Side + x];
                float wx = start.X + (x + Next()) * step, wz = start.Y + (z + Next()) * step;
                float h = Sample(page.Texels, Math.Clamp((wx - start.X) / step, 0, Cells), Math.Clamp((wz - start.Y) / step, 0, Cells));
                if (_source.BeaconEnabled && Vector2.Distance(new(wx, wz), new(Beacon.X, Beacon.Z)) < 6) continue;
                float scale = Next(), yaw = Next() * 6.2831853f;
                if (i < 14 && h > -1.2f && (v.W < 0.5f || Next() < 0.2f))
                {
                    float r = (0.34f + 1.36f * scale * scale) * (1 + key.Level);
                    Add(Kind.Boulder, r, 0.17f * r, new(0.17f, 0.154f, 0.137f, Next()));
                }
                else if (i < 60 && v.W > 0.45f && h > 2.4f && h < 90 &&
                    (wx < -14 || Math.Abs(wz) > 40 || wx > 13) && Noise(wx * 0.067f, wz * 0.067f) > -0.22f)
                {
                    float tall = (3.5f + 6 * scale) * (1 + 0.25f * key.Level);
                    Add(key.Level == 0 ? Kind.Pine : Kind.Impostor, tall, tall * 0.5f, new(0.049f, 0.118f, 0.057f, Next()));
                }
                else if (i >= 60 && key.Level == 0 && v.W > 0.37f && h > 1.2f)
                {
                    Add(Kind.Grass, 0.18f + scale * 0.44f, 0.15f, new(0.235f, 0.315f, 0.052f, Next()));
                }

                void Add(Kind kind, float size, float center, Vector4 tint) =>
                    page.Props.Add(new(new(wx, h + center, wz, kind == Kind.Grass ? size * 1.6f + 0.25f : size * 1.25f),
                        new(size, yaw, center, (int)kind), tint));
            }
        }
    }
}
