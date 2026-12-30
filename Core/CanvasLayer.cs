using System.Numerics;
using System.Runtime.InteropServices;

namespace Toy3D.Core;

/// <summary>Immutable sprite pixels or an append-only glyph page. Each patch is tightly packed RGBA8.</summary>
public sealed class CanvasTexture
{
    public readonly record struct Patch(int X, int Y, int Width, int Height, ReadOnlyMemory<byte> Pixels);
    private readonly List<Patch> _patches = [];
    public int Width { get; }
    public int Height { get; }
    public ReadOnlySpan<Patch> Patches => CollectionsMarshal.AsSpan(_patches);

    internal CanvasTexture(int width, int height)
    {
        if (width is < 1 or > 8192 || height is < 1 or > 8192)
            throw new ArgumentException("Expected texture dimensions in the range 1–8192.");
        Width = width;
        Height = height;
    }

    /// <summary>Straight-alpha sRGB pixels. A sprite can also supply an alpha mask.</summary>
    public CanvasTexture(int width, int height, ReadOnlySpan<byte> rgba) : this(width, height)
    {
        if (rgba.Length != width * height * 4) throw new ArgumentException("Expected RGBA8.", nameof(rgba));
        Append(0, 0, width, height, rgba.ToArray());
    }

    internal void Append(int x, int y, int width, int height, byte[] rgba)
    {
        if (width < 1 || height < 1 || x < 0 || y < 0 || x > Width - width || y > Height - height ||
            rgba.Length != width * height * 4) throw new ArgumentException("Invalid texture patch.");
        _patches.Add(new(x, y, width, height, rgba));
    }
}

[StructLayout(LayoutKind.Sequential)]
public readonly record struct CanvasVertex(Vector2 Position, Vector2 UV, uint Style);

// Matches the std430 Style record in resources/ui.shader. Mask indices are one-based, zero ends the chain.
[StructLayout(LayoutKind.Sequential)]
public readonly record struct CanvasStyle(Vector4 Bounds, Vector4 Clip, Vector4 Parameters,
    uint StartColor, uint EndColor, uint Kind, uint Mask);

public readonly record struct CanvasBatch(uint FirstIndex, uint IndexCount, CanvasTexture Texture, CanvasTexture? Mask);

/// <summary>Ordered, indexed triangle list. Views stay valid until the originating canvas is redrawn.</summary>
public sealed class CanvasMesh
{
    private readonly List<CanvasVertex> _vertices;
    private readonly List<uint> _indices;
    private readonly List<CanvasStyle> _styles;
    private readonly List<CanvasBatch> _batches;
    private bool _expired;
    internal void Expire() => _expired = true;
    private ReadOnlySpan<T> View<T>(List<T> source)
    {
        if (_expired) throw new InvalidOperationException("The canvas was redrawn. Submit the most recent mesh.");
        return CollectionsMarshal.AsSpan(source);
    }

    public ReadOnlySpan<CanvasVertex> Vertices => View(_vertices);
    public ReadOnlySpan<uint> Indices => View(_indices);
    public ReadOnlySpan<CanvasStyle> Styles => View(_styles);
    public ReadOnlySpan<CanvasBatch> Batches => View(_batches);
    public int Width { get; }
    public int Height { get; }
    private static long _sequence;
    public long Version { get; } = Interlocked.Increment(ref _sequence);

    internal CanvasMesh(int width, int height, List<CanvasVertex> vertices, List<uint> indices,
        List<CanvasStyle> styles, List<CanvasBatch> batches)
    {
        Width = width;
        Height = height;
        _vertices = vertices;
        _indices = indices;
        _styles = styles;
        _batches = batches;
    }
}

/// <summary>Transform maps logical canvas coordinates to Vulkan clip space.</summary>
public readonly record struct CanvasLayer(CanvasMesh Mesh, Matrix4x4 Transform, bool DepthTest = false);
