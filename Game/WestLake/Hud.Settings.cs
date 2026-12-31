using System.Numerics;
using Toy3D.Core;
using Toy3D.Scenes;
using Toy3D.UI;
using F = Toy3D.Scenes.RenderFeature;

namespace WestLake;

internal sealed partial class Hud
{
    internal const int NextView = 100, Done = 101, FinalView = 102, TabStart = 200, PresetStart = 210,
        Hour = 220, Sky = 221;
    private int _hover = -1;
    private (int Drawn, int Hidden, int Occluded) _stats;
    public int Page { get; private set; }

    private (int, int, int) Statistics() => (_device?.IndirectInstances ?? 0, _lighting?.Hidden ?? 0,
        _device?.OccludedInstances ?? 0);

    internal void SelectPage(int index)
    {
        Page = (index + LakeRenderer.Pages.Length) % LakeRenderer.Pages.Length;
        _hover = -1;
        _canvas.Invalidate();
    }

    internal void Hover(Vector2 location, Vector2 size)
    {
        int item = Click(location, size);
        if (_hover == item) return;
        _hover = item;
        _canvas.Invalidate();
    }

    internal void Activate(int item, LakeRenderer renderer)
    {
        if ((uint)item < LakeRenderer.Features.Length)
            renderer.Toggle(LakeRenderer.Features[item].Feature);
        else if ((uint)(item - TabStart) < LakeRenderer.Pages.Length)
            SelectPage(item - TabStart);
        else if ((uint)(item - PresetStart) < LakeRenderer.Presets.Length)
            renderer.ApplyPreset(item - PresetStart);
        else switch (item)
        {
            case Hour:
                game.Period = (LakeTime)(((int)game.Period + 1) % LakeRenderer.Hours.Length);
                game.Dirty = true;
                break;
            case Sky:
                if (!renderer.Enabled(F.Weather)) renderer.Set(F.Weather, true);
                else
                {
                    game.Conditions = (Weather)(((int)game.Conditions + 1) % LakeRenderer.Skies.Length);
                    game.Dirty = true;
                }
                break;
            case NextView: renderer.SetView(renderer.View + 1); break;
            case FinalView: renderer.SetView(0); break;
            default: return;
        }
        _canvas.Invalidate();
    }

    private void Settings(UiCanvas c, float x, float y, LakeRenderer renderer)
    {
        var frame = new Box(x, y, 880, 598);
        c.Panel(c.Bounds, new(3, 16, 25, 103), 0);
        c.Shadow(frame, new(0, 10, 15, 155), 18, 24, new(0, 12));
        c.Gradient(frame, new(18, 47, 51, 252), new(10, 30, 38, 252), new(.6f, 1), 18);
        c.Gradient(frame.Left(239), new(27, 77, 74), new(11, 44, 50), Vector2.UnitY, 18);
        c.Line(x + 239, y + 20, x + 239, y + 578, Gold.WithAlpha(62));
        c.Panel(frame, Gold.WithAlpha(127), 18, 1);
        var seal = new Box(x + 34, y + 35, 34, 34);
        c.Panel(seal, new(175, 68, 50), 6);
        c.Panel(seal.Inset(3, 3), Cream.WithAlpha(170), 4, 1);
        c.Label(seal, "湖", 19, Cream, Face.Strong, TextAlign.Center);
        c.Label(new(x + 81, y + 28, 147, 45), "画质设置", 26, Cream, Face.Strong);
        c.Label(new(x + 35, y + 80, 189, 21), "烟 雨 西 湖    /    断 桥", 12, Gold);
        for (int i = 0; i < LakeRenderer.Pages.Length; i++)
        {
            var tab = new Box(x + 19, y + 133 + i * 56, 201, 47);
            bool current = Page == i;
            _buttons.Add((tab, TabStart + i));
            if (current || _hover == TabStart + i)
                c.Gradient(tab, (current ? Gold : Mist).WithAlpha(current ? (byte)48 : (byte)30),
                    Mist.WithAlpha(9), Vector2.UnitX, 7);
            if (current) c.Panel(new(tab.X, tab.Y + 10, 3, 27), Gold, 2);
            UiColor color = current ? Gold : Mist;
            Symbol(c, tab.X + 31, tab.Center.Y, i, color);
            c.Label(tab.Inset(58, 0), LakeRenderer.Pages[i], 17, color, current ? Face.Strong : Face.Normal);
            if (current) Arrow(c, tab.Right - 16, tab.Center.Y, Gold);
        }
        Landscape(c, x + 13, y + 533);

        float left = x + 273, right = frame.Right - 34;
        c.Label(new(left, y + 25, 100, 40), "画质预设", 18, Cream, Face.Strong);
        if (renderer.Custom) c.Label(new(left + 94, y + 25, 94, 40), "自定义", 14, Gold);
        var group = new Box(right - 336, y + 24, 336, 43);
        c.Panel(group, new(6, 23, 30, 160), 9);
        bool custom = renderer.Custom;
        for (int i = 0; i < LakeRenderer.Presets.Length; ++i)
        {
            var option = new Box(group.X + 4 + i * 110, group.Y + 4, 108, 35);
            _buttons.Add((option, PresetStart + i));
            bool selected = renderer.Preset == i && !custom;
            if (selected) c.Gradient(option, new(250, 226, 173), new(235, 188, 112), Vector2.UnitY, 6);
            else if (_hover == PresetStart + i) c.Panel(option, Mist.WithAlpha(28), 6);
            c.Label(option, LakeRenderer.Presets[i], 15, selected ? Ink : Mist, Face.Strong, TextAlign.Center);
        }

        Selector(new(left, y + 84, 278, 39), Hour, "时辰", LakeRenderer.Hours[(int)game.Period]);
        Selector(new(right - 278, y + 84, 278, 39), Sky, "天气",
            renderer.Enabled(F.Weather) ? LakeRenderer.Skies[(int)game.Conditions] : "点击启用天气");
        for (int j = 0; j < LakeRenderer.PerPage; ++j)
        {
            int index = Page * LakeRenderer.PerPage + j;
            var setting = LakeRenderer.Features[index];
            var row = new Box(left - 10, y + 136 + j * 60, right - left + 20, 60);
            var feature = setting.Feature;
            bool on = renderer.Enabled(feature);
            string? dependency = feature switch
            {
                F.RayTracing when _device?.SupportsPathTracing == false => "已回退到光栅",
                F.HiZ when !renderer.Enabled(F.GPUDriven) => "需启用间接绘制",
                F.Rayleigh or F.Mie when !renderer.Enabled(F.AtmosphericScattering) => "需启用大气散射",
                F.GPUParticle when !renderer.Enabled(F.Weather) => "需启用天气效果",
                _ => null
            };
            _buttons.Add((row, index));
            if (j > 0) c.Line(left, row.Y, right, row.Y, Mist.WithAlpha(25));
            if (_hover == index) c.Panel(row.Inset(0, 2), Jade.WithAlpha(19), 7);
            c.Label(new(left, row.Y + 5, 360, 26), setting.Label, 16, on ? Cream : Mist, Face.Strong);
            c.Label(new(left, row.Y + 31, 415, 21), setting.Hint, 13, Mist.WithAlpha(203));
            if (on && dependency != null)
                c.Label(row.Inset(72, 0), dependency, 13, Gold, Face.Normal, TextAlign.Right);
            var rail = new Box(right - 44, row.Center.Y - 11, 44, 22);
            c.Panel(rail, !on ? Mist.WithAlpha(56) : dependency == null ? new(46, 171, 145) : new(153, 123, 74), 11);
            c.Panel(rail, (_hover == index ? Cream : Mist).WithAlpha(_hover == index ? (byte)230 : (byte)95), 11, 1);
            c.Circle(rail.X + (on ? 33 : 11), rail.Center.Y, 8, on ? Cream : Mist);
        }
        c.Line(left, y + 506, right, y + 506, Gold.WithAlpha(75));
        var view = new Box(left, y + 513, 214, 32);
        _buttons.Add((view, NextView));
        c.Label(view, "F3    " + LakeRenderer.Views[renderer.View].Title, 14, _hover == NextView ? Gold : Jade, Face.Strong);
        if (renderer.View != 0)
        {
            var back = new Box(left + 221, view.Y, 105, view.Height);
            _buttons.Add((back, FinalView));
            c.Label(back, "恢复画面", 13, Gold, Face.Strong);
        }
        _stats = Statistics();
        string tip = Page == 4
            ? $"灯光  {_lightCount}     间接绘制  {_stats.Drawn}     PVS  {_stats.Hidden}     Hi-Z  {_stats.Occluded}"
            : "按住空格预览画面      /      滚轮切换分类";
        c.Label(new(left, y + 543, 395, 25), tip, 13, Mist);
        var done = new Box(right - 138, y + 528, 138, 43);
        _buttons.Add((done, Done));
        c.Gradient(done, _hover == Done ? Cream : new(251, 225, 163), new(233, 187, 115), Vector2.UnitY, 8);
        c.Label(done, "完成    Esc", 16, Ink, Face.Strong, TextAlign.Center);

        void Selector(Box box, int action, string label, string value)
        {
            _buttons.Add((box, action));
            c.Panel(box, Mist.WithAlpha(_hover == action ? (byte)35 : (byte)15), 7);
            c.Panel(box, Mist.WithAlpha(52), 7, 1);
            c.Label(box.Inset(15, 0), label, 14, Mist);
            c.Label(box.Inset(37, 0), value, 15, Cream, Face.Strong, TextAlign.Right);
            Arrow(c, box.Right - 18, box.Center.Y, Gold);
        }
    }

    private static void Arrow(UiCanvas c, float x, float y, UiColor ink)
    {
        c.Line(x - 2, y - 4, x + 2, y, ink, 1.5f);
        c.Line(x - 2, y + 4, x + 2, y, ink, 1.5f);
    }

    private static void Symbol(UiCanvas c, float x, float y, int icon, UiColor ink)
    {
        void Stroke(float a, float b, float d, float e) => c.Line(x + a, y + b, x + d, y + e, ink, 1.6f);
        switch (icon)
        {
            case 0:
                c.Circle(x, y, 5, ink, 1.6f);
                for (int i = 0; i < 8; ++i)
                {
                    var p = Vector2.Transform(Vector2.UnitX, Matrix3x2.CreateRotation(i * MathF.PI / 4));
                    Stroke(p.X * 8, p.Y * 8, p.X * 10, p.Y * 10);
                }
                break;
            case 1:
                c.Panel(new(x - 8, y - 6, 16, 12), ink, 5, 1.5f);
                c.Panel(new(x - 3, y - 6, 6, 12), ink, 3, 1.3f);
                Stroke(-4, -8, 4, -8); Stroke(-4, 8, 4, 8); Stroke(0, 8, 0, 11);
                break;
            case 2:
                for (int i = -5; i <= 5; i += 5)
                {
                    Stroke(-10, i, -5, i - 2); Stroke(-5, i - 2, 5, i + 2); Stroke(5, i + 2, 10, i);
                }
                break;
            case 3:
                c.Circle(x, y, 9, ink, 1.6f);
                c.Circle(x, y, 4, ink, 1.5f);
                Stroke(3, -3, 2, -4);
                break;
            case 4:
                c.Panel(new(x - 10, y - 7, 20, 14), ink, 2, 1.6f);
                Stroke(0, 7, 0, 10); Stroke(-5, 10, 5, 10);
                Stroke(-5, 3, -5, 1); Stroke(0, 3, 0, -1); Stroke(5, 3, 5, -4);
                break;
        }
    }

    private static void Landscape(UiCanvas c, float x, float y)
    {
        c.Circle(x + 78, y - 57, 26, Gold.WithAlpha(16));
        c.Circle(x + 78, y - 57, 19, Gold.WithAlpha(189));
        for (int layer = 0; layer < 3; layer++)
        {
            var color = layer == 0 ? new UiColor(54, 102, 94) :
                layer == 1 ? new UiColor(34, 82, 78) : new UiColor(17, 59, 61);
            for (int i = 0; i < 210; i += 2)
            {
                float u = i + 35 * layer;
                float height = 36 - layer * 12 + 9 * MathF.Sin(.045f * u) + 4 * MathF.Cos(.14f * u) +
                    MathF.Sin(.61f * u) + 2 * MathF.Cos(.20f * u);
                c.Line(x + i, y, x + i, y - Math.Max(1, height), color, 3);
            }
        }
        var ink = new UiColor(12, 43, 45);
        float tower = x + 145;
        c.Line(tower, y - 73, tower, y - 20, ink, 2);
        for (int i = 0; i < 7; i++)
        {
            float level = y - 19 - 7 * i, r = 12 - i;
            c.Panel(new(tower - r * .56f, level - 5, r * 1.12f, 7), ink, 0);
            c.Line(tower - r, level - 6, tower + r, level - 6, ink, 2);
            c.Line(tower - r, level - 6, tower, level - 10, ink, 2);
            c.Line(tower + r, level - 6, tower, level - 10, ink, 2);
            c.Line(tower - 2, level - 3, tower + 2, level - 3, Gold.WithAlpha(160), 1.2f);
        }
        c.Line(x + 3, y + 2, x + 210, y + 2, Mist.WithAlpha(90));
        for (int i = 0; i < 8; i++)
        {
            float a = x + 76 + MathF.Cos(i * 3.7f) * 9, b = y + 6 + i * 5;
            c.Line(a - 19 + 2 * i, b, a + 19 - 2 * i, b, Gold.WithAlpha((byte)(143 - 14 * i)), 1.5f);
            c.Line(tower - i, b, tower + 2 * i, b, Mist.WithAlpha((byte)(80 - i * 8)));
        }
    }
}
