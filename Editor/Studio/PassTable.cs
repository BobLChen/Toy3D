using System.Text;
using Toy3D.Rendering;

namespace Toy3D.Editor.Studio;

/// <summary>Format timing rows without changing the captured graph order or retaining pass names.</summary>
internal sealed class PassTable
{
    private readonly StringBuilder _text = new();
    private Entry[] _order = [];

    private readonly record struct Entry(double Duration, int Index) : IComparable<Entry>
    {
        public int CompareTo(Entry other)
        {
            int order = other.Duration.CompareTo(Duration);
            return order == 0 ? Index.CompareTo(other.Index) : order;
        }
    }

    public string Format(ReadOnlySpan<RenderPassTiming> passes)
    {
        if (passes.IsEmpty) return "No pass timestamps";
        if (_order.Length < passes.Length) _order = new Entry[passes.Length];
        var order = _order.AsSpan(0, passes.Length);
        for (int i = 0; i < passes.Length; i++)
            order[i] = new(passes[i].GpuMilliseconds ?? passes[i].CpuMilliseconds, i);
        order.Sort();
        _text.Clear();
        _text.EnsureCapacity(checked(passes.Length * 42));
        foreach (var row in order)
        {
            ref readonly var pass = ref passes[row.Index];
            if (_text.Length > 0) _text.Append('\n');
            if (pass.Name.Length <= 17) _text.Append($"{pass.Name,-17}");
            else
            {
                int count = char.IsHighSurrogate(pass.Name[15]) ? 15 : 16;
                _text.Append(pass.Name.AsSpan(0, count)).Append('…').Append(' ', 16 - count);
            }
            Number(pass.CpuMilliseconds, "F3");
            if (pass.GpuMilliseconds is { } gpu) Number(gpu, "F3");
            else _text.Append("       —");
            Number(pass.ThreadAllocatedBytes / 1024.0, "F1");
        }
        return _text.ToString();
    }

    private void Number(double value, string format)
    {
        // Right-aligned interpolation formats a temporary string for each cell.
        Span<char> digits = stackalloc char[48];
        if (value.TryFormat(digits, out int chars, format))
            _text.Append(' ', Math.Max(0, 8 - chars)).Append(digits[..chars]);
        else _text.Append(value.ToString(format));
    }
}
