using System.Numerics;
using Toy3D.UI;

namespace Starfall;

internal sealed partial class GameView
{
    private static void Lightning(UiCanvas c, Layout layout, Strike strike, float elapsed)
    {
        float t = Math.Clamp(elapsed / .38f, 0, 1);
        if (t >= 1) return;
        var target = layout.Cell(strike.To);
        Vector2 center = target.Center;
        Vector2 origin = layout.Cell(strike.From).Center;
        Vector2 axis = Vector2.Normalize(origin - center);
        Vector2 across = new(-axis.Y, axis.X);
        float fade = (1 - t) * (1 - t);
        var glow = strike.Charged ? new UiColor(135, 95, 255) : new UiColor(32, 147, 255);
        var core = strike.Charged ? new UiColor(255, 207, 115) : new UiColor(80, 246, 255);
        uint state = (uint)(641 + strike.To * 131 + strike.From * 313 + (int)(elapsed * 28) * 727);
        float Noise()
        {
            state = unchecked(state * 1664525u + 1013904223u);
            return ((state >> 16) / 32768f) - 1;
        }
        void Bolt(Vector2 a, Vector2 b, int count, float width, float jitter)
        {
            Span<Vector2> points = stackalloc Vector2[13];
            points[0] = a;
            points[count] = b;
            var difference = b - a;
            var normal = Vector2.Normalize(new Vector2(-difference.Y, difference.X));
            for (int i = 1; i < count; i++)
                points[i] = Vector2.Lerp(a, b, (float)i / count) + normal * (jitter * Noise());
            for (int pass = 0; pass < 3; pass++)
            {
                var line = pass switch
                {
                    0 => glow.WithAlpha((byte)(79 * fade)),
                    1 => core.WithAlpha((byte)(218 * fade)),
                    _ => White.WithAlpha((byte)(255 * MathF.Sqrt(fade)))
                };
                float stroke = width * (pass == 0 ? 11 : pass == 1 ? 4.8f : 2.1f) * (1 - .48f * t);
                for (int i = 1; i <= count; ++i)
                    c.Line(points[i - 1].X, points[i - 1].Y, points[i].X, points[i].Y, line, stroke);
            }
        }

        // Follow the incoming piece and fork around the rim, keeping the number unobscured.
        Vector2 hit = center + axis * 63;
        var bend = hit + axis * 13 + across * 61;
        var tail = bend + axis * MathF.Min(128 - 76 * t, Vector2.Distance(center, origin) - 74);
        c.Panel(target.Inset(-2, -2), glow.WithAlpha((byte)(160 * fade)), 17, 7);
        Bolt(tail, bend, 9, 1.1f, 10);
        Bolt(bend, hit, 7, 1.3f, 10);
        for (int side = -1; side <= 1; side += 2)
        {
            var corner = center + axis * 54 + across * (60 * side);
            var opposite = center - axis * 52 + across * (60 * side);
            Bolt(hit, corner, 6, 1, 8);
            Bolt(corner, opposite, 9, 1, 10);
            Bolt(opposite, center - axis * 63, 5, .75f, 7);
            Bolt(corner, corner + axis * (33 + Noise() * 14) + across * (side * 36), 5, .68f, 7);
            Spark(c, corner.X, corner.Y, 13 * (1 - t), White.WithAlpha((byte)(252 * fade)));
        }
        Spark(c, hit.X, hit.Y, 26 * (1 - t), White.WithAlpha((byte)(255 * MathF.Sqrt(fade))));
    }
}
