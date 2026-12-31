using System.Numerics;
using Toy3D;
using Toy3D.Core;
using Toy3D.Core.Geometry;
using Toy3D.Scenes;
using Toy3D.Rendering;
using Toy3D.UI;

namespace WestLake;

internal sealed class Hud(Explorer game) : IDisposable
{
    private static readonly UiColor Ink = new(12, 37, 41, 216), Cream = new(255, 250, 231),
        Gold = new(255, 212, 130), Mist = new(194, 223, 215), Jade = new(99, 213, 184);
    private readonly UiCanvas _canvas = new();
    private readonly Dictionary<Tile, CanvasTexture> _icons = [];
    private readonly List<(Box Area, int Index)> _buttons = [];
    private CanvasTexture? _terrain;
    private static readonly string[] Bearings = ["北", "东北", "东", "东南", "南", "西南", "西", "西北"];
    private int _heading;
    private LakeRenderer? _lighting;
    private SceneRenderer? _device;
    private bool _panel;
    private int _lightCount;
    private Target? _target;
    private CameraView _camera;
    private bool _map, _paused, _focus;
    private string _message = "";
    private (int, int, int, int, bool, bool, bool, bool, bool, string, Tile) _last;

    public void Draw(SceneFrame frame, int w, int h, bool map, bool paused, Target? focus,
        LakeRenderer? lighting = null, SceneRenderer? device = null, bool panel = false)
    {
        float scale = Math.Min(2, Math.Min(w / 1180f, h / 676f));
        var size = new Vector2(w, h) / scale;
        var target = lighting != null ? focus : null;
        if (panel || _panel || _lighting != lighting || target != _target || target != null && _camera != frame.Camera)
            _canvas.Invalidate();
        _camera = frame.Camera;
        _lighting = lighting;
        _device = device;
        _lightCount = frame.LocalLightCount;
        _target = target;
        _panel = panel;
        _map = map;
        _paused = paused;
        _focus = focus != null;
        _message = game.MessageTime > 0 ? game.Message : "";
        _heading = ((int)MathF.Round(float.RadiansToDegrees(game.Yaw)) + 360) % 360;
        var state = (_heading, game.Nearest, game.Selected, game.Visits, map, paused, _focus, game.Flying,
            game.Swimming, _message, game.Slots[game.Selected]);
        if (state != _last) _canvas.Invalidate();
        _last = state;
        var mesh = _canvas.Render(size, scale, Paint);
        frame.Overlays.Add(CanvasPlacement.Screen(new(w, h), size, Vector2.Zero, scale).Layer(mesh));
    }

    public int Click(Vector2 mouse, Vector2 window)
    {
        foreach (var (area, index) in _buttons)
            if (area.Contains(mouse / window * _canvas.Size)) return index;
        return -1;
    }

    public void TerrainChanged() => _terrain = null;

    private static void Card(UiCanvas c, Box b, float radius = 12)
    {
        c.Shadow(b, new(0, 16, 22, 82), radius, 9, new(0, 4));
        c.Panel(b, Ink, radius);
        c.Panel(b, Cream.WithAlpha(56), radius, 1);
    }

    private void Paint(UiCanvas c)
    {
        _buttons.Clear();
        float x = c.Size.X / 2, y = c.Size.Y / 2;
        if (_panel && _lighting != null)
            Settings(c, c.Size.X - 354, y - 289, _lighting);
        else if (_map || _paused)
        {
            c.Panel(c.Bounds, new(9, 28, 36, 142), 0);
            if (_map) Map(c, x - 429, y - 280);
            else Pause(c, x - 272, y - 229);
        }
        else
        {
            Card(c, new(24, 22, 218, 67));
            c.Circle(59, 55, 22, Gold, 1.4f);
            c.Circle(65, 46, 4, Gold);
            c.Line(42, 57, 53, 46, Gold, 1.8f);
            c.Line(53, 46, 65, 58, Gold, 1.8f);
            c.Line(60, 53, 64, 51, Gold, 1.4f);
            c.Line(64, 51, 75, 58, Gold, 1.4f);
            c.Line(44, 61, 74, 61, Gold, 1.6f);
            c.Line(52, 66, 66, 66, Gold, 1.6f);
            c.Label(new(94, 29, 144, 28), "西湖  /  " + Explorer.Spots[game.Nearest].Name, 17, Cream, Face.Strong);
            c.Label(new(94, 56, 85, 23), $"到访   {game.Collected} / 4", 12, Mist);
            for (int i = 0; i < 4; ++i)
                c.Panel(new(169 + i * 14, 65, 10, 4), (game.Visits & (1 << i)) != 0 ? Gold : Mist.WithAlpha(85), 2);

            Card(c, new(x - 74, 22, 148, 35), 18);
            string direction = Bearings[((_heading + 22) / 45) % 8];
            c.Label(new(x - 50, 22, 100, 35), $"{direction}   {_heading:000}°", 14, Cream, Face.Strong, TextAlign.Center);
            for (int i = 0; i < 3; i++)
            {
                float offset = 47 + 7 * i;
                c.Line(x - offset, 37, x - offset, 42, Mist.WithAlpha(190), 1.3f);
                c.Line(x + offset, 37, x + offset, 42, Mist.WithAlpha(190), 1.3f);
            }

            Card(c, new(c.Size.X - 332, 22, 308, 42));
            string mode = game.Flying ? "飞行" : game.Swimming ? "游泳" : "步行";
            c.Circle(c.Size.X - 312, 43, 4, Jade);
            string graphics = _lighting == null ? "经典版" : "F2  画质";
            c.Label(new(c.Size.X - 298, 22, 265, 42), $"{mode}   /   M  地图   /   {graphics}   /   Esc  帮助", 14, Cream);
            if (_target is { } target) Highlight(c, target);
            c.Circle(x, y, 5, Ink, 3.5f);
            c.Circle(x, y, 5, _focus ? Gold : Cream, 1.8f);
            c.Circle(x, y, 1, Cream);
            Toolbar(c, x, c.Size.Y - 88);
        }
        c.Label(new(c.Size.X - 239, c.Size.Y - 29, 225, 21), "© OpenStreetMap contributors", 11, Ink, Face.Strong, TextAlign.Right);
        c.Label(new(c.Size.X - 240, c.Size.Y - 30, 225, 21), "© OpenStreetMap contributors", 11, Cream, Face.Strong, TextAlign.Right);
    }

    private void Highlight(UiCanvas c, Target hit)
    {
        Vector3 face = hit.Adjacent.Position - hit.Block.Position;
        if (face == Vector3.Zero) return;
        var p = hit.Block;
        float height = LakeMesh.Height(game.World.Get(p.X, p.Y, p.Z));
        var extent = new Vector3(.5f, .5f * height, .5f);
        var center = p.Position + extent + extent * face - LakeRenderer.Origin;
        var u = face.X != 0 ? Vector3.UnitZ * .5f : Vector3.UnitX * .5f;
        var v = face.Y != 0 ? Vector3.UnitZ * .5f : Vector3.UnitY * extent.Y;
        Span<Vector3> corners = [center - u - v, center + u - v, center + u + v, center - u + v];
        Span<Vector2> points = stackalloc Vector2[4];
        for (int i = 0; i < 4; ++i)
        {
            var clip = Vector4.Transform(new Vector4(corners[i], 1), _camera.ViewProjection);
            if (clip.W < .15f) return;
            points[i] = (new Vector2(clip.X, clip.Y) / clip.W + Vector2.One) * .5f * c.Size;
        }
        for (int i = 0; i < 4; ++i)
        {
            Vector2 a = points[i], b = points[(i + 1) % 4];
            c.Line(a.X, a.Y, b.X, b.Y, Ink, 2.8f);
            c.Line(a.X, a.Y, b.X, b.Y, Gold, 1.3f);
        }
    }

    private void Settings(UiCanvas c, float x, float y, LakeRenderer lighting)
    {
        var card = new Box(x, y, 330, 578);
        c.Shadow(card, new(0, 16, 22, 105), 16, 11, new(0, 5));
        c.Panel(card, new(11, 37, 42, 242), 16);
        c.Panel(card, Mist.WithAlpha(85), 16, 1);
        var title = new Box(x + 22, y + 16, 286, 38);
        c.Label(title, "画质与渲染", 21, Cream, Face.Strong);
        var close = new Box(x + 224, y + 16, 84, 38);
        _buttons.Add((close, 101));
        c.Label(close, "F2   收起", 13, Gold, Face.Strong, TextAlign.Right);
        var view = new Box(x + 18, y + 66, 294, 43);
        c.Panel(view, Cream.WithAlpha(25), 8);
        _buttons.Add((view, 100));
        c.Label(view.Inset(12, 0), LakeRenderer.Views[lighting.View].Title, 15, Cream, Face.Strong);
        c.Label(view.Inset(12, 0), "F3   切换", 13, Jade, Face.Normal, TextAlign.Right);
        for (int i = 0; i < LakeRenderer.Features.Length; ++i)
        {
            var (_, label, feature) = LakeRenderer.Features[i];
            var row = new Box(x + 18, y + 120 + i * 42, 294, 42);
            bool on = lighting.Enabled(feature);
            bool fallback = feature == RenderFeature.RayTracing && _device?.SupportsPathTracing == false;
            bool inactive = feature == RenderFeature.HiZ && !lighting.Enabled(RenderFeature.GPUDriven);
            _buttons.Add((row, i));
            c.Label(row.Inset(10, 0), label, 15, on ? Cream : Mist);
            if (fallback || inactive)
                c.Label(row.Inset(10, 0), fallback ? "回退" : "未启用", 13, Gold, Face.Normal, TextAlign.Right);
            else
            {
                c.Panel(new(x + 259, row.Y + 11, 42, 20), on ? Jade : Mist.WithAlpha(70), 10);
                c.Circle(x + (on ? 291 : 269), row.Y + 21, 7, on ? Ink : Cream);
            }
        }
        c.Line(x + 26, y + 466, x + 304, y + 466, Mist.WithAlpha(65), 1);
        c.Label(new(x + 28, y + 475, 276, 26), $"延迟渲染     /     局部光源   {_lightCount}", 14, Gold, Face.Strong);
        c.Label(new(x + 28, y + 502, 276, 25),
            $"间接实例  {_device?.IndirectInstances ?? 0}     PVS  {lighting.Hidden}     Hi-Z  {_device?.OccludedInstances ?? 0}", 13, Mist);
        c.Label(new(x + 28, y + 535, 276, 24), "F4   对比经典版     /     Esc   返回游戏", 13, Mist);
    }

    private void Toolbar(UiCanvas c, float x, float y)
    {
        Card(c, new(x - 249, y, 498, 65));
        for (int i = 0; i < game.Slots.Length; i++)
        {
            var tile = game.Slots[i];
            bool selected = i == game.Selected;
            var box = new Box(x - 240 + 54 * i, y + 8, 48, 49);
            c.Panel(box, selected ? Gold.WithAlpha(49) : Cream.WithAlpha(19), 7);
            if (selected) c.Panel(box, Gold, 7, 2);
            if (!_icons.TryGetValue(tile, out var icon)) _icons[tile] = icon = Cube(tile);
            c.Image(new(box.X + 10, box.Y + 9, 31, 33), icon);
            c.Label(new(box.X + 4, box.Y + 1, 12, 14), (i + 1).ToString(), 10, selected ? Gold : Mist, Face.Mono);
        }
        string label = _message.Length > 0 ? _message : Explorer.Names[(int)game.Slots[game.Selected]] +
            (_focus ? "     /     左键移除   右键放置" : game.Flying ? "     /     B  落到断桥" : "     /     Tab  飞行");
        float w = c.Measure(label, 14) + 36;
        Card(c, new(x - w / 2, y - 43, w, 33), 17);
        c.Label(new(x - w / 2, y - 43, w, 33), label, 14, _message.Length > 0 ? Gold : Cream, Face.Normal, TextAlign.Center);
    }

    private static CanvasTexture Cube(Tile tile)
    {
        var pixels = new byte[64 * 68 * 4];
        for (int j = 0; j < 68; j++)
        for (int i = 0; i < 64; i++)
        {
            int dx = Math.Abs(i - 32);
            if (dx > 29 || j < 3 + dx / 2 || j > 65 - dx / 2) continue;
            float shade = j < 31 - dx / 2 ? 1.18f : i < 32 ? .94f : .68f;
            shade += ((i / 6 * 13 ^ j / 6 * 7) % 5 - 2) * .032f;
            Color(pixels, j * 64 + i, tile, shade);
        }
        return new(64, 68, pixels);
    }

    private static void Color(byte[] pixels, int index, Tile tile, float shade)
    {
        int rgb = LakeMaterials.Colors[(int)tile];
        for (int i = 0; i < 3; ++i)
            pixels[index * 4 + i] = (byte)Math.Min(255, ((rgb >> (16 - 8 * i)) & 255) * shade);
        pixels[index * 4 + 3] = 255;
    }

    private CanvasTexture Terrain()
    {
        var levels = new byte[Lake.Plane];
        var blocks = game.World.Blocks;
        for (int layer = 0; layer < Lake.Height; ++layer)
        for (int i = 0; i < Lake.Plane; ++i)
            if (blocks[layer * Lake.Plane + i] != 0) levels[i] = (byte)layer;
        var pixels = new byte[Lake.Plane * 4];
        for (int i = 0; i < Lake.Plane; ++i)
        {
            int slope = levels[i] - levels[Math.Max(i - Lake.Width, 0)];
            Color(pixels, i, (Tile)blocks[levels[i] * Lake.Plane + i], 1 + .05f * Math.Clamp(slope, -5, 4));
        }
        return new(Lake.Width, Lake.Depth, pixels);
    }

    private void Map(UiCanvas c, float x, float y)
    {
        Card(c, new(x, y, 858, 560), 19);
        var terrain = new Box(x + 22, y + 22, 536, 516);
        c.Image(terrain, _terrain ??= Terrain());
        Vector2 Pin(Vector3 p) => new(terrain.X + p.X / Lake.Width * terrain.Width, terrain.Y + p.Z / Lake.Depth * terrain.Height);
        float left = x + 585;
        c.Label(new(left, y + 27, 266, 43), "西湖游览图", 26, Cream, Face.Strong);
        c.Label(new(left, y + 74, 266, 26), "选择观景点，靠近地标即可打卡", 14, Mist);
        for (int i = 0; i < Explorer.Spots.Length; ++i)
        {
            var spot = Explorer.Spots[i];
            Vector2 p = Pin(spot.Aim);
            p.Y = Math.Max(p.Y, terrain.Y + 15);
            bool visited = (game.Visits & 1 << i) != 0;
            var row = new Box(left, y + 126 + i * 81, 248, 66);
            var pin = new Box(p.X - 14, p.Y - 14, 28, 28);
            _buttons.Add((row, i));
            _buttons.Add((pin, i));
            c.Panel(row, Cream.WithAlpha(22), 9);
            c.Circle(p.X, p.Y, 14, Ink);
            c.Circle(p.X, p.Y, 13, visited ? Jade : Gold, 2);
            c.Label(pin, (i + 1).ToString(), 15, Cream, Face.Strong, TextAlign.Center);
            c.Label(row.Inset(18, 0), $"{i + 1}     {spot.Name}", 17, Cream, Face.Strong);
            c.Label(row.Inset(18, 0), visited ? "已到访" : "前往", 13, visited ? Jade : Gold, Face.Normal, TextAlign.Right);
        }
        var here = Pin(game.Eye);
        c.Circle(here.X, here.Y, 7, Ink);
        c.Circle(here.X, here.Y, 5, Cream);
        c.Line(here.X, here.Y, here.X + 16 * MathF.Sin(game.Yaw), here.Y - 16 * MathF.Cos(game.Yaw), Cream, 3);
        c.Label(new(left, y + 474, 248, 25), $"已到访   {game.Collected} / 4      ·      白点是你的位置", 14, Mist);
        c.Label(new(left, y + 507, 248, 26), "M  返回       1 – 4  快速前往", 14, Cream);
    }

    private void Pause(UiCanvas c, float x, float y)
    {
        Card(c, new(x, y, 544, 458), 18);
        c.Label(new(x + 32, y + 22, 480, 46), "烟雨西湖    /    暂停", 24, Cream, Face.Strong);
        string[] controls = ["W A S D     Shift", "Tab     空格 / Ctrl", "鼠标左 / 右 / 中键", "1 – 9    /    滚轮", "B     /     Home", "M     /     C", "N     /     T", "H     /     F11", "Ctrl + Z     /     F5"];
        string[] actions = ["移动     加速", "切换飞行     上升、跳跃 / 下降", "移除 / 放置 / 拾取材质", "选择建材", "落到桥边 / 回到初始观景点", "游览图 / 按住望远", "切换残雪 / 切换暮色", "隐藏界面 / 切换全屏", "撤销 / 保存进度"];
        for (int i = 0; i < actions.Length; ++i)
        {
            var row = new Box(x + 32, y + 84 + 31 * i, 480, 30);
            c.Label(row, controls[i], 15, Gold, Face.Strong);
            c.Label(row, actions[i], 15, Cream, Face.Normal, TextAlign.Right);
        }
        for (int i = 0; i < 2; ++i)
        {
            var b = new Box(x + 32 + 247 * i, y + 382, 233, 46);
            _buttons.Add((b, i));
            c.Panel(b, i == 0 ? Gold : Cream.WithAlpha(31), 9);
            c.Label(b, i == 0 ? "Enter   继续游览" : "Q   退出游戏", 16, i == 0 ? Ink : Cream, Face.Strong, TextAlign.Center);
        }
    }

    public void Dispose() => _canvas.Dispose();
}
