using System.Numerics;

namespace Toy3D.Core;

/// <summary>Premultiplied sRGB RGBA8 pixels. Publish a new bitmap after editing. Keep bytes stable through submission.</summary>
public sealed class CanvasBitmap
{
    private static long _sequence;
    public long Version { get; } = Interlocked.Increment(ref _sequence);
    public int Width { get; }
    public int Height { get; }
    public ReadOnlyMemory<byte> Pixels { get; }

    public CanvasBitmap(int width, int height, ReadOnlyMemory<byte> pixels)
    {
        if (width is < 1 or > 8192 || height is < 1 or > 8192 || pixels.Length != width * height * 4)
            throw new ArgumentException("Expected a tightly packed RGBA8 canvas (up to 8192 × 8192).");
        Width = width;
        Height = height;
        Pixels = pixels;
    }
}

/// <summary>Transform maps the top-left origin unit rectangle to Vulkan clip space.</summary>
public readonly record struct CanvasLayer(CanvasBitmap Bitmap, Matrix4x4 Transform, bool DepthTest = false);
