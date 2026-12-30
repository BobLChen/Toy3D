namespace Toy3D.Scenes;

/// <summary>Interleaved Windows channel order. Surround channel 3 is reserved for low-frequency effects.</summary>
public enum SpeakerLayout { Stereo = 2, Surround51 = 6, Surround71 = 8 }

internal readonly record struct SpeakerPair(int A, int B, float GainA, float GainB)
{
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
