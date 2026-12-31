using System.Numerics;
using Toy3D.UI;

namespace Starfall;

internal sealed partial class GameView
{
    private static readonly (UiColor Top, UiColor Bottom, UiColor Rim, UiColor Text)[] Colors =
    [
        (new(218, 244, 255), new(131, 189, 252), new(78, 129, 211), new(22, 59, 118)),
        (new(185, 253, 237), new(84, 208, 193), new(39, 145, 154), new(5, 74, 90)),
        (new(255, 239, 179), new(255, 182, 85), new(213, 117, 53), new(114, 54, 21)),
        (new(255, 187, 146), new(245, 110, 97), new(195, 61, 75), new(97, 27, 54)),
        (new(240, 128, 198), new(191, 65, 149), new(135, 37, 111), White),
        (new(180, 126, 249), new(118, 68, 210), new(76, 37, 165), White),
        (new(105, 160, 255), new(54, 83, 206), new(42, 48, 146), White),
        (new(46, 184, 204), new(6, 109, 156), new(12, 73, 144), White),
        (new(255, 147, 74), new(217, 56, 53), new(172, 37, 66), White),
        (new(100, 93, 219), new(43, 34, 126), new(25, 15, 83), Gold),
        (new(255, 250, 200), new(253, 181, 43), new(202, 102, 30), new(121, 45, 15))
    ];

    private void Board(UiCanvas c, Layout layout)
    {
        var b = layout.Board;
        var frame = b.Inset(-4, -4);
        c.Shadow(frame, new(1, 3, 19, 190), 30, 28, new(0, 18));
        c.Gradient(frame, new(59, 90, 152), new(14, 20, 63), Vector2.UnitY, 30);
        c.Gradient(frame, new(177, 209, 255), new(104, 128, 188), Vector2.UnitY, 30, 1.5f);
        c.Gradient(b, new(23, 43, 101), new(13, 23, 60), new(.2f, 1), 27);
        c.Panel(b.Inset(5, 5), Ice.WithAlpha(37), 22, 1);
        for (int i = 0; i < Game.Count; i++)
        {
            var cell = layout.Cell(i);
            c.Gradient(cell, new(8, 17, 50), new(17, 36, 82), Vector2.UnitY, 15);
            c.Gradient(cell, new(5, 13, 38), new(61, 86, 145), Vector2.UnitY, 15, 1.5f);
            Spark(c, cell.Center.X, cell.Center.Y, 5, Ice.WithAlpha(39));
        }
        for (int i = 1; i < Game.Side; ++i)
        for (int j = 1; j < Game.Side; ++j)
            c.Circle(b.X + 12 + 144 * i, b.Y + 12 + 144 * j, 1.6f, Ice.WithAlpha(109));

        var turn = session.Last;
        float age = session.Age;
        if (turn != null && age < Session.Travel)
        {
            float t = age / Session.Travel;
            t = t * t * (3 - 2 * t);
            foreach (var motion in turn.Pieces)
            {
                var from = layout.Cell(motion.From);
                var to = layout.Cell(motion.To);
                var position = Vector2.Lerp(from.Center, to.Center, t);
                if (turn.Spawn < 0 && motion.From != motion.To)
                {
                    var d = Vector2.Normalize(to.Center - from.Center);
                    position += new Vector2(-d.Y, d.X) * (MathF.Sin(t * MathF.PI) * 25);
                }
                Tile(c, new(position.X - 66, position.Y - 66, 132, 132), motion.Value);
            }
        }
        else
        {
            for (int i = 0; i < Game.Count; ++i)
            {
                var value = _game.Current.Cells[i];
                if (value.IsZero) continue;
                var cell = layout.Cell(i);
                if (turn != null && age < .55f)
                {
                    float t = age - Session.Travel;
                    if (i == turn.Spawn && t < .16f)
                    {
                        float amount = MathF.Pow(1 - t / .16f, 3) * 65;
                        cell = cell.Inset(amount, amount);
                    }
                    if (turn.Merges.Contains(i))
                    {
                        float pop = -5 * MathF.Sin(Math.Min(t / .18f, 1) * MathF.PI);
                        cell = cell.Inset(pop, pop);
                        c.Shadow(cell, Gold.WithAlpha((byte)(140 * Math.Max(0, 1 - t / .36f))), 18, 15, default);
                    }
                }
                Tile(c, cell, value);
            }
            if (turn != null && age < .54f)
                foreach (int index in turn.Merges) Burst(c, layout.Cell(index).Center, age - Session.Travel);
        }
        foreach (var strike in session.Strikes) Lightning(c, layout, strike, session.Time - strike.Time);
        if (session.Selecting)
        {
            int hover = layout.Index(session.Pointer);
            for (int i = 0; i < Game.Count; ++i)
            {
                var cell = layout.Cell(i).Inset(-3, -3);
                if (session.Selected == i || hover == i)
                {
                    c.Panel(cell, session.Selected == i ? Gold : Sky, 16, 4);
                    c.Panel(cell.Inset(-3, -3), White, 18, 1);
                }
                else c.Panel(cell, Navy.WithAlpha(57), 15);
            }
        }
    }

    private static void Burst(UiCanvas c, Vector2 center, float age)
    {
        float t = Math.Clamp(age / .42f, 0, 1);
        for (int j = 0; j < 10; ++j)
        {
            float angle = j * MathF.Tau / 10 + .28f;
            float distance = 45 + (38 + 4 * (j % 4)) * (1 - MathF.Pow(1 - t, 3));
            var p = center + new Vector2(MathF.Cos(angle) * distance, MathF.Sin(angle) * distance + 32 * t * t);
            Spark(c, p.X, p.Y, 8 * (1 - t), (j % 2 == 0 ? Gold : White).WithAlpha((byte)(255 * (1 - t))));
        }
    }

    private static void Tile(UiCanvas c, Box box, BigInteger number, bool preview = false)
    {
        if (box.Width < 3) return;
        long rank = number.GetBitLength() - 1;
        var (light, dark, rim, ink) = Colors[(rank - 1) % Colors.Length];
        float unit = box.Height / 132, radius = Math.Min(15 * unit, box.Width / 5);
        if (preview) radius = 10;
        if (rank >= 7 && !preview) c.Shadow(box, light.WithAlpha(96), radius, 10, default);
        var face = box with { Height = box.Height - 6 * unit };
        c.Panel(box, rim, radius);
        c.Gradient(face, light, dark, new(.25f, 1), radius);
        c.Panel(face.Inset(1.2f * unit, 1.2f * unit), White.WithAlpha(145), radius - unit, 1.4f * unit);
        if (!preview && box.Width > 60)
        {
            // A small star chart is engraved into each piece, below the baseline of its number.
            var tint = (rank < 5 ? rim : White).WithAlpha(113);
            float x = box.X, y = box.Y;
            float prior = 0;
            for (int j = 0; j < 5; ++j)
            {
                float level = y + unit * (106 + MathF.Sin(rank * 2.1f + j * 1.99f) * 6);
                float px = x + (26 + 20 * j) * unit;
                if (j != 0) c.Line(px - 20 * unit, prior, px, level, tint, 1.15f * unit);
                c.Circle(px, level, j % 2 == 0 ? 2 * unit : 1.5f * unit, tint);
                prior = level;
            }
            Spark(c, x + 19 * unit, y + 20 * unit, 6 * unit, White.WithAlpha(213));
            Spark(c, x + 109 * unit, y + 30 * unit, 3.5f * unit, White.WithAlpha(188));
            c.Circle(x + 30 * unit, y + 14 * unit, 1.3f * unit, White);
            if (number >= Game.Goal) c.Panel(face.Inset(5, 5), White, radius - 3, 1.5f);
        }
        string value = NumberText.Tile(number);
        float padding = preview ? 10 : (number >= Game.Goal ? 29 : 19) * unit;
        float font = Math.Min(preview ? 23 : 63 * unit, (box.Width - padding) / c.Measure(value, 1, Face.Strong));
        var label = face with { Y = face.Y - (preview ? 0 : 4 * unit) };
        c.Label(label with { Y = label.Y + 2 * unit }, value, font,
            rank < 5 ? White.WithAlpha(123) : Navy.WithAlpha(70), Face.Strong, TextAlign.Center);
        c.Label(label, value, font, ink, Face.Strong, TextAlign.Center);
    }
}
