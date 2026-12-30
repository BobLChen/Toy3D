using System.Numerics;

namespace Toy3D.Scenes;

/// <summary>Interleaved Windows channel order. Surround channel 3 is reserved for low-frequency effects.</summary>
public enum SpeakerLayout { Stereo = 2, Surround51 = 6, Surround71 = 8, Surround714 = 12 }

internal readonly record struct SpeakerPair(int A, int B, float GainA, float GainB)
{
    // Interpolate from the bed to four overhead speakers at 45 degrees elevation.
    // Above that ring, converge on equal gain at the zenith, independent of azimuth.
    public static Vector4 Heights(float degrees, float elevation, ref float bedGain)
    {
        if (elevation <= 0) return default;
        float gain = bedGain;
        if (elevation < 45)
        {
            var (height, bed) = MathF.SinCos(elevation * (MathF.PI / 90));
            gain *= height;
            bedGain *= bed;
        }
        else bedGain = 0;
        float sector = (degrees + 135) / 90;
        if (sector < 0) sector += 4;
        int edge = (int)sector;
        var (b, a) = MathF.SinCos((sector - edge) * (MathF.PI / 2));
        Vector4 pan = edge switch
        {
            0 => new(b, 0, a, 0),
            1 => new(a, b, 0, 0),
            2 => new(0, a, 0, b),
            _ => new(0, 0, b, a),
        };
        if (elevation > 45)
            pan = Vector4.Normalize(Vector4.Lerp(pan, new Vector4(0.5f), (elevation - 45) / 45));
        return pan * gain;
    }

    // Equal-power pan between the nearest two azimuths. Positive angles are to the listener's right.
    public static SpeakerPair Surround(SpeakerLayout layout, float degrees, float gain)
    {
        bool right = degrees >= 0;
        float azimuth = Math.Abs(degrees);
        int front = right ? 1 : 0, back = right ? 5 : 4;
        if (azimuth <= 30) return Between(2, front, azimuth / 30);
        if (layout == SpeakerLayout.Surround51)
        {
            if (azimuth <= 110) return Between(front, back, (azimuth - 30) / 80);
            return Between(back, right ? 4 : 5, (azimuth - 110) / 140);
        }
        int side = right ? 7 : 6;
        if (azimuth <= 90) return Between(front, side, (azimuth - 30) / 60);
        if (azimuth <= 150) return Between(side, back, (azimuth - 90) / 60);
        return Between(back, right ? 4 : 5, (azimuth - 150) / 60);

        SpeakerPair Between(int a, int b, float t)
        {
            var (sine, cosine) = MathF.SinCos(t * (MathF.PI / 2));
            return new(a, b, gain * cosine, gain * sine);
        }
    }
}

/// <summary>Route a non-positional bed without changing speaker order. The mixer adds front L/R and sends.</summary>
internal static class SurroundBed
{
    public static void Route(ReadOnlySpan<float> input, uint mask, Span<float> output, float gain,
        out float left, out float right)
    {
        const float minus3dB = 0.70710678f;
        left = input[0];
        right = input[1];
        if (input.Length == 12 && output.Length < 12)
        {
            if (output.Length == 2)
            {
                left += 0.5f * (input[8] + input[10]);
                right += 0.5f * (input[9] + input[11]);
            }
            else
            {
                left += minus3dB * input[8];
                right += minus3dB * input[9];
                output[4] += minus3dB * input[10] * gain;
                output[5] += minus3dB * input[11] * gain;
            }
            input = input[..8];
        }
        if (output.Length == 2)
        {
            left += minus3dB * input[2];
            right += minus3dB * input[2];
            if (input.Length == 6)
            {
                left += minus3dB * input[4];
                right += minus3dB * input[5];
            }
            else
            {
                left += 0.5f * (input[4] + input[6]);
                right += 0.5f * (input[5] + input[7]);
            }
            return;
        }
        output[2] += input[2] * gain;
        if (output.Length == 6 && input.Length == 8)
        {
            output[4] += minus3dB * (input[4] + input[6]) * gain;
            output[5] += minus3dB * (input[5] + input[7]) * gain;
        }
        else
        {
            int shift = output.Length >= 8 && mask == 0x60F ? 2 : 0;
            for (int i = 4; i < input.Length; i++) output[i + shift] += input[i] * gain;
        }
    }
}
