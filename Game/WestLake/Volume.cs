using Toy3D.Assets;

namespace WestLake;

// One RGBA8 image. A flat 8³ brick takes a single header texel; mixed bricks have
// 128 payload texels each. The shader can cross a whole empty brick in one step.
internal sealed class Volume
{
    private const int Across = (Lake.Width + 7) / 8, Deep = (Lake.Depth + 7) / 8;
    private const int Width = 2048;
    private const int Rows = (Across * Deep * (Lake.Height / 8) + Width - 1) / Width;
    private const int Start = Width * Rows * 4;
    private byte[] _pixels = new byte[Start + 512 * 16384];
    private int _bricks;
    private readonly Stack<int> _free = [];
    private readonly Lake _lake;
    public TextureData Texture { get; private set; }
    public int Bricks => _bricks - _free.Count;

    public Volume(Lake lake)
    {
        _lake = lake;
        for (int y = 0; y < Lake.Height; y += 8)
        for (int z = 0; z < Lake.Depth; z += 8)
        for (int x = 0; x < Lake.Width; x += 8)
            Pack(x, y, z);
        Resize(_bricks + 256);
        Texture = Image();
    }

    private static int Header(int x, int y, int z) => 4 * ((x >> 3) + Across * ((z >> 3) + Deep * (y >> 3)));
    private void Resize(int capacity) => Array.Resize(ref _pixels, Start + ((capacity + 15) / 16) * Width * 4);
    private TextureData Image() => new(Width, _pixels.Length / (4 * Width), 1, false, _pixels);

    private void Pack(int x, int y, int z)
    {
        int i = Header(x, y, z);
        Span<byte> brick = stackalloc byte[512];
        brick.Clear();
        int length = Math.Min(8, Lake.Width - x);
        for (int dy = 0; dy < 8; ++dy)
        for (int dz = 0; dz < 8 && z + dz < Lake.Depth; ++dz)
            _lake.Blocks.AsSpan(Lake.Index(x, y + dy, z + dz), length).CopyTo(brick[(dy * 64 + dz * 8)..]);
        if (!brick.ContainsAnyExcept(brick[0]))
        {
            if (_pixels[i] == 255) _free.Push(_pixels[i + 1] + 256 * _pixels[i + 2]);
            _pixels[i] = brick[0];
            return;
        }
        if (_pixels[i] != 255)
        {
            if (!_free.TryPop(out int id))
            {
                if (_bricks >= 65536) throw new InvalidOperationException("Voxel atlas full.");
                if (_pixels.Length == Start + _bricks * 512) Resize(Math.Min(65536, _bricks + _bricks / 4));
                id = _bricks++;
            }
            _pixels[i] = 255;
            _pixels[i + 1] = (byte)id;
            _pixels[i + 2] = (byte)(id >> 8);
        }
        int offset = Start + (_pixels[i + 1] + 256 * _pixels[i + 2]) * 512;
        brick.CopyTo(_pixels.AsSpan(offset));
    }

    // Render copies staging data before it returns. Publish a new GPU image only on edits.
    public void Refresh(int x, int y, int z)
    {
        Pack(x & ~7, y & ~7, z & ~7);
        Texture = Image();
    }

    internal Tile Sample(int x, int y, int z)
    {
        int i = Header(x, y, z);
        if (_pixels[i] != 255) return (Tile)_pixels[i];
        int offset = Start + (_pixels[i + 1] + 256 * _pixels[i + 2]) * 512;
        return (Tile)_pixels[offset + (x & 7) + (z & 7) * 8 + (y & 7) * 64];
    }
}
