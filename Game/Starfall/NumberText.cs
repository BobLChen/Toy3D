using System.Globalization;
using System.Numerics;

namespace Starfall;

internal static class NumberText
{
    // Tiles are powers of two. Show an exact exponent once six digits no longer fit.
    internal static string Tile(BigInteger value)
    {
        if (value < 1_000_000) return value.ToString(CultureInfo.InvariantCulture);
        string exponent = (value.GetBitLength() - 1).ToString(CultureInfo.InvariantCulture);
        return string.Create(exponent.Length + 1, exponent, static (text, digits) =>
        {
            text[0] = '2';
            for (int i = 0; i < digits.Length; i++) text[i + 1] = "⁰¹²³⁴⁵⁶⁷⁸⁹"[digits[i] - '0'];
        });
    }

    // Keep formatting bounded even when the exact score has thousands of digits.
    internal static string Score(BigInteger value, bool grouped = true)
    {
        if (value < 1_000_000_000)
            return value.ToString(grouped ? "N0" : "D", CultureInfo.InvariantCulture);
        double power = BigInteger.Log10(value);
        long exponent = (long)Math.Floor(power);
        double leading = Math.Round(Math.Pow(10, power - exponent), 2);
        if (leading >= 10) { leading = 1; exponent++; }
        return FormattableString.Invariant($"{leading:0.00}e{exponent}");
    }
}
