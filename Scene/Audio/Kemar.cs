using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;

namespace Toy3D.Scenes;

/// <summary>MIT KEMAR diffuse-field measurements by Bill Gardner and Keith Martin. See KEMAR.txt.</summary>
internal sealed class Kemar
{
    // 128 samples at 44.1 kHz yield 140 at 48 kHz. Include four more taps for the window and SIMD alignment.
    internal const int Taps = 144;
    private sealed record Response(int Angle, float[] Samples);
    private readonly List<Response>[] _rings = new List<Response>[14];

    private static readonly Lock Gate = new();
    private static WeakReference<Kemar>? _shared;

    // The simulation thread acquires an immutable table when enabling headphones.
    // The audio callback never takes this lock. Only active owners keep the data alive.
    public static Kemar Acquire()
    {
        lock (Gate)
        {
            if (_shared != null && _shared.TryGetTarget(out var table)) return table;
            var next = new Kemar();
            _shared = new(next);
            return next;
        }
    }

    private Kemar()
    {
        using var source = typeof(Kemar).Assembly.GetManifestResourceStream("Toy3D.KEMAR")
            ?? throw new InvalidDataException("Missing KEMAR measurements.");
        using var zip = new ZipArchive(source, ZipArchiveMode.Read);
        foreach (ref var ring in _rings.AsSpan()) ring = [];
        var kernel = ResamplingKernel();
        Span<byte> wav = stackalloc byte[556];
        int count = 0;
        foreach (var item in zip.Entries)
        {
            if (item.Name.Length == 0) continue;
            string name = item.Name;
            int separator = name.IndexOf('e');
            if (item.Length != wav.Length || separator < 2 || name.Length != separator + 9 ||
                !int.TryParse(name.AsSpan(1, separator - 1), CultureInfo.InvariantCulture, out int elevation) ||
                !int.TryParse(name.AsSpan(separator + 1, 3), CultureInfo.InvariantCulture, out int azimuth) ||
                elevation is < -40 or > 90 || elevation % 10 != 0 || azimuth is < 0 or > 180)
                throw new InvalidDataException("Invalid KEMAR measurement.");
            using var stream = item.Open();
            stream.ReadExactly(wav);
            if (!wav[..4].SequenceEqual("RIFF"u8) || !wav[8..16].SequenceEqual("WAVEfmt "u8) ||
                BinaryPrimitives.ReadInt32LittleEndian(wav[20..]) != 0x20001 ||
                BinaryPrimitives.ReadInt32LittleEndian(wav[24..]) != 44100 ||
                BinaryPrimitives.ReadInt16LittleEndian(wav[34..]) != 16 || !wav[36..40].SequenceEqual("data"u8))
                throw new InvalidDataException("Invalid KEMAR wave format.");
            var response = new float[2 * Taps];
            for (int t = 0; t < Taps; ++t)
            {
                var (first, weights) = kernel[t];
                for (int k = 0; k < weights.Length; ++k)
                {
                    int offset = 44 + (first + k) * 4;
                    response[t] += weights[k] * BinaryPrimitives.ReadInt16LittleEndian(wav[offset..]);
                    response[t + Taps] += weights[k] * BinaryPrimitives.ReadInt16LittleEndian(wav[(offset + 2)..]);
                }
            }
            _rings[(elevation + 40) / 10].Add(new(azimuth, response));
            count++;
        }
        if (count != 368) throw new InvalidDataException("Incomplete KEMAR set.");
        foreach (var ring in _rings)
        {
            ring.Sort(static (a, b) => a.Angle.CompareTo(b.Angle));
            if (ring.Count == 0 || ring[0].Angle != 0) throw new InvalidDataException("Missing KEMAR direction.");
        }
    }

    private static (int First, float[] Weights)[] ResamplingKernel()
    {
        const int radius = 12;
        var kernel = new (int, float[])[Taps];
        for (int t = 0; t < Taps; t++)
        {
            double position = t * 44100.0 / AudioMixer.SampleRate;
            int center = (int)position;
            int first = Math.Max(0, center - radius + 1), end = Math.Min(128, center + radius + 1);
            float[] weights = new float[end - first];
            for (int i = first; i < end; i++)
            {
                double x = Math.PI * (i - position);
                double sinc = x == 0 ? 1 : Math.Sin(x) / x;
                double window = 0.5 + 0.5 * Math.Cos(x / radius);
                // Convert PCM16 to float, preserving headroom for the louder near ear.
                weights[i - first] = (float)(sinc * window * (44100.0 / AudioMixer.SampleRate) * (0.70710678 / 32768));
            }
            kernel[t] = (first, weights);
        }
        return kernel;
    }

    public void Sample(float azimuth, float elevation, Span<float> output)
    {
        float ring = Math.Clamp((elevation + 40) * 0.1f, 0, _rings.Length - 1);
        int lower = (int)ring;
        output.Clear();
        Add(_rings[lower], azimuth, 1 - (ring - lower), output);
        if (ring > lower) Add(_rings[lower + 1], azimuth, ring - lower, output);
    }

    private static void Add(List<Response> ring, float angle, float gain, Span<float> output)
    {
        float azimuth = Math.Clamp(Math.Abs(angle), 0, 180);
        int right = 0;
        while (right < ring.Count && ring[right].Angle < azimuth) right++;
        if (right == 0 || ring.Count == 1)
        {
            Accumulate(ring[0].Samples, gain, false, output);
            return;
        }
        var a = ring[right - 1];
        // The 50 degree elevation ends at 176 degrees. Its next sample is the mirrored response at 184.
        bool across = right == ring.Count;
        var b = across ? a : ring[right];
        float weight = (azimuth - a.Angle) / ((across ? 360 - b.Angle : b.Angle) - a.Angle);
        Accumulate(a.Samples, gain * (1 - weight), angle < 0, output);
        Accumulate(b.Samples, gain * weight, (angle < 0) != across, output);

        static void Accumulate(float[] samples, float weight, bool swap, Span<float> pair)
        {
            int left = swap ? Taps : 0, right = Taps - left;
            for (int i = 0; i < Taps; i++)
            {
                pair[i] += samples[left + i] * weight;
                pair[i + Taps] += samples[right + i] * weight;
            }
        }
    }
}
