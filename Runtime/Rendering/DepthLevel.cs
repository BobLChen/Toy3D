namespace Toy3D.Rendering;

/// <summary>Offsets in float samples. Edge blocks of odd-sized images retain their last row or column.</summary>
internal readonly record struct DepthLevel(uint Width, uint Height, uint Offset)
{
    public uint End => checked(Offset + Width * Height);

    public static DepthLevel[] Layout(uint width, uint height)
    {
        ArgumentOutOfRangeException.ThrowIfZero(width);
        ArgumentOutOfRangeException.ThrowIfZero(height);
        uint start = 0;
        List<DepthLevel> levels = [];
        while (true)
        {
            var level = new DepthLevel(width, height, start);
            levels.Add(level);
            start = level.End;
            if (width == 1 && height == 1) return [.. levels];
            width = width / 2 + width % 2;
            height = height / 2 + height % 2;
        }
    }
}
