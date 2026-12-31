using System.Numerics;
using Toy3D.Assets;
using Toy3D.Rendering;

namespace WestLake;

internal static class LakeMaterials
{
    internal static readonly int[] Colors =
    [
        0xb9e0df,0x459b9d,0x84b454,0x947359,0x929299,0x747984,0xe9cfa0,0x498743,0x296849,0xfe9eb5,
        0x8cba43,0x734836,0xc3915d,0xc8c3ae,0x9f9d96,0xeee8d4,0x354855,0xb53e2d,0xf1b941,0xffc651,
        0x737779,0x66979f,0xb97155,0xece8da,0x539044,0xfb7e9a,0x96b650,0xbe8056,0x50342c,0x498c88,
        0x40404a,0xf3f9fa,0x989595,0x62844a,0xf6f3e8
    ];
    private static readonly TextureData[] Textures = Enum.GetValues<Tile>().Select(Grain).ToArray();
    private static readonly Sampling Repeat = new(WrapMode.Repeat, WrapMode.Repeat, true);
    private static readonly Matrix4x4 Model = Matrix4x4.CreateTranslation(-LakeRenderer.Origin);

    public static ProceduralSurface Make(MeshData mesh, int part, Tile tile)
    {
        var (roughness, metal) = tile switch
        {
            Tile.Gold => (.22f, 1f),
            Tile.Copper => (.38f, .85f),
            Tile.Window => (.14f, .32f),
            Tile.Roof => (.31f, .08f),
            Tile.Slate => (.70f, 0f),
            Tile.Granite or Tile.Path => (.78f, 0f),
            Tile.Ivory => (.61f, 0f),
            Tile.Peach or Tile.Willow or Tile.Leaves or Tile.Lotus => (.55f, 0f),
            Tile.Wood or Tile.DarkWood or Tile.Red => (.44f, 0f),
            _ => (.83f, 0f),
        };
        int rgb = Colors[(int)tile];
        float Channel(int offset) => MathF.Pow((rgb >> offset & 255) / 255f, 2.2f);
        var data = new InstanceData(Model, new(Channel(16), Channel(8), Channel(0), 1), Vector2.One)
        {
            Surface = new(roughness, metal),
            Emission = tile == Tile.Lantern ? new(7.5f, 5.8f, 4) : default,
            Previous = Model,
        };
        return new(mesh, part, data, Textures[(int)tile], Repeat, SolidMeshShadow: true);
    }

    // Each metre of a merged face covers one texture repeat. Keep stable mip levels on distant stonework.
    private static TextureData Grain(Tile tile)
    {
        const int size = 32;
        const int levels = 6;
        var pixels = new byte[TextureData.ByteCount(size, size, levels)];
        var rand = new Random(831 + (int)tile);
        for (int y = 0; y < size; ++y)
        for (int x = 0; x < size; ++x)
        {
            int i = 4 * (x + y * size);
            int grain = tile is Tile.Granite or Tile.Ivory or Tile.Path or Tile.Slate ? 7 : 16;
            int value = 227 + rand.Next(-grain, grain + 1);
            bool joint = tile switch
            {
                Tile.Slate or Tile.Brick => y % 16 == 0 || (x + y / 16 * 16) % 32 == 0,
                Tile.Wood or Tile.DarkWood or Tile.Roof => y % 8 == 0,
                Tile.Path or Tile.Granite or Tile.Ivory or Tile.Window => x == 0 || y == 0,
                Tile.Trunk => x % 7 == 0 || x % 11 == 1,
                Tile.Lantern => x < 2 || y < 2 || x > 29 || y > 29,
                _ => false,
            };
            if (joint) value = tile == Tile.Lantern ? 42 : value * 2 / 3;
            pixels[i] = pixels[i + 1] = pixels[i + 2] = (byte)value;
            pixels[i + 3] = 255;
        }
        int start = 0;
        for (int side = size; side > 1; side >>= 1)
        {
            int next = start + 4 * side * side;
            for (int y = 0; y < side / 2; ++y)
            for (int x = 0; x < side / 2; ++x)
            for (int c = 0; c < 4; ++c)
            {
                int i = start + 8 * (y * side + x) + c;
                int j = i + 4 * side;
                pixels[next + (y * side / 2 + x) * 4 + c] =
                    (byte)((pixels[i] + pixels[i + 4] + pixels[j] + pixels[j + 4] + 2) / 4);
            }
            start = next;
        }
        return new(size, size, levels, false, pixels);
    }
}
