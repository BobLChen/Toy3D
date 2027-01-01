using System.Numerics;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

public sealed partial class TimelineTrack
{
    private static readonly Vector4 Inherit = new(-1);
    [EngineProperty(Hidden = true)] private Vector4[] Easing { get; set; } = [];

    private Vector4 Handles(int index) => Easing.Length == 0 || index < 0 ? Inherit : Easing[index];

    private static bool ValidHandles(Vector4 p) => p.X is >= 0 and <= 1 && p.Y is >= 0 and <= 1 &&
        p.Z is >= 0 and <= 1 && p.W is >= 0 and <= 1;

    /// <summary>Normalized outgoing control pair (x1, y1, x2, y2). Null inherits Curve.</summary>
    public Vector4? EasingAt(int segment)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)segment, (uint)Math.Max(0, _times.Length - 1));
        var handles = Handles(segment);
        return handles == Inherit ? null : handles;
    }

    /// <summary>Store the handles with the left key so retiming and sorting preserve the edit.</summary>
    public void SetEasing(int segment, Vector4? handles)
    {
        if (EasingAt(segment) == handles) return;
        if (handles is { } p && !ValidHandles(p)) throw new ArgumentOutOfRangeException(nameof(handles));
        if (Easing.Length == 0)
        {
            Easing = new Vector4[_times.Length];
            Array.Fill(Easing, Inherit);
        }
        Easing[segment] = handles ?? Inherit;
        if (handles == null && Array.TrueForAll(Easing, h => h == Inherit)) Easing = [];
    }

    public float Progress(int segment, double fraction)
    {
        if (!double.IsFinite(fraction)) throw new ArgumentOutOfRangeException(nameof(fraction));
        return Interpolate(fraction, EasingAt(segment));
    }

    private float Interpolate(double fraction, Vector4? controls)
    {
        if (fraction <= 0) return 0;
        if (fraction >= 1) return 1;
        if (controls is not { } p) return Curve switch
        {
            TimelineCurve.Hold => 0,
            TimelineCurve.Smooth => (float)(fraction * fraction * (3 - 2 * fraction)),
            _ => (float)fraction,
        };

        // Solve the time component first. Bisection handles vertical tangents and the
        // stationary midpoint of the limiting x1=1, x2=0 curve.
        double lower = 0, upper = 1, t = fraction;
        for (int i = 0; i < 34; i++)
        {
            double error = Cubic(t, p.X, p.Z) - fraction;
            if (error == 0) break;
            if (error > 0) upper = t; else lower = t;
            double next = (lower + upper) * 0.5;
            if (i < 8)
            {
                double u = 1 - t;
                double slope = 3 * (u * u * p.X + 2 * u * t * (p.Z - p.X) + t * t * (1 - p.Z));
                if (slope > 1e-10)
                {
                    double guess = t - error / slope;
                    if (guess > lower && guess < upper)
                    {
                        if (Math.Abs(guess - t) < 1e-11) { t = guess; break; }
                        next = guess;
                    }
                }
            }
            t = next;
        }
        return (float)Math.Clamp(Cubic(t, p.Y, p.W), 0, 1);

        static double Cubic(double t, double a, double b)
        {
            double u = 1 - t;
            return 3 * u * t * (u * a + t * b) + t * t * t;
        }
    }
}
