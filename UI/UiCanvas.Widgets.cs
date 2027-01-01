using System.Numerics;

namespace Toy3D.UI;

public sealed partial class UiCanvas
{
    private UiColor Fill(string id) => Pressed(id) ? Theme.Accent.WithAlpha(74) :
        Hovered(id) ? Theme.Hover : Theme.Field;

    public void Button(string id, Box box, string text, Action clicked, bool selected = false,
        bool enabled = true, bool flat = false, Action<Box, UiColor>? icon = null)
    {
        var color = selected ? Theme.Accent : enabled ? Theme.Text : Theme.Muted.WithAlpha(115);
        if (selected || !flat || Hovered(id))
            Panel(box, selected ? Theme.Accent.WithAlpha(32) : Fill(id));
        if (icon != null) icon(box, color);
        else Label(box, text, 12.5f, color, Face.Strong, TextAlign.Center);
        if (enabled) Register(id, box, clicked);
    }

    public void Tabs(string id, Box box, IReadOnlyList<string> items, int selected, Action<int> changed)
    {
        if (items.Count == 0) return;
        Panel(box, Theme.Field);
        float w = (box.Width - 6) / items.Count;
        for (int i = 0; i < items.Count; i++)
        {
            int index = i;
            Button(id + "/" + i, new(box.X + 3 + w * i, box.Y + 3, w, box.Height - 6), items[i],
                () => changed(index), i == selected, flat: true);
        }
    }

    public void Switch(string id, Box box, bool value, Action<bool> changed, string label = "", bool enabled = true)
    {
        float y = box.Center.Y, x = box.Right - 34;
        var on = enabled ? Theme.Accent : Theme.Muted;
        if (Hovered(id) && enabled) Panel(box, Theme.Hover.WithAlpha(120));
        Label(box.Left(box.Width - 42), label, color: enabled ? Theme.Text : Theme.Muted);
        Panel(new(x, y - 9, 34, 18), value ? on : Theme.Hover, 9);
        Circle(x + (value ? 25 : 9), y, 6, value ? Theme.Ink : Theme.Muted);
        if (enabled) Register(id, box, () => changed(!value));
    }

    public void CheckBox(string id, Box box, string label, bool value, Action<bool> changed)
    {
        float x = box.X, y = box.Center.Y;
        var mark = new Box(x, y - 8, 16, 16);
        Panel(mark, value ? Theme.Accent : Fill(id), 4);
        if (!value) Panel(mark, Theme.Edge, 4, 1);
        else
        {
            Line(x + 4, y, x + 7, y + 3, Theme.Ink, 1.8f);
            Line(x + 7, y + 3, x + 12, y - 3, Theme.Ink, 1.8f);
        }
        Label(box.End(box.Width - 24), label);
        Register(id, box, () => changed(!value));
    }

    public void RadioButton(string id, Box box, string label, bool selected, Action choose)
    {
        float x = box.X + 8, y = box.Center.Y;
        Circle(x, y, 7, selected || Hovered(id) ? Theme.Accent : Theme.Muted, 1.5f);
        if (selected) Circle(x, y, 4, Theme.Accent);
        Label(box.End(box.Width - 24), label);
        Register(id, box, choose);
    }

    public void Progress(Box box, float fraction)
    {
        Panel(box, Theme.Hover, box.Height / 2);
        if (fraction > 0) Panel(box.Left(box.Width * Math.Min(1, fraction)), Theme.Accent, box.Height / 2);
    }

    public void Slider(string id, Box box, double value, double min, double max, double step, Action<double> changed)
    {
        if (!(min < max && step > 0 && double.IsFinite(max - min + value + step)))
            throw new ArgumentOutOfRangeException(nameof(max));
        float f = (float)Math.Clamp((value - min) / (max - min), 0, 1);
        float width = Math.Max(1, box.Width - 12);
        float x = box.X + 6, y = box.Center.Y;
        Progress(new(x, y - 1.5f, width, 3), f);
        if (Hovered(id) || Pressed(id)) Circle(x + width * f, y, 10, Theme.Accent.WithAlpha(55));
        Shadow(new(x + width * f - 5, y - 5, 10, 10), new(0, 0, 0, 150), 5, 1.3f, new(0, 1));
        Circle(x + width * f, y, 5, Theme.Text);
        Register(id, box, drag: point =>
        {
            double t = Math.Clamp((point.X - x) / width, 0, 1);
            changed(t >= 1 ? max : Math.Clamp(min + Math.Round(t * (max - min) / step) * step, min, max));
        }, key: key =>
        {
            double next = key switch
            {
                UiKey.Left or UiKey.Down => value - step, UiKey.Up or UiKey.Right => value + step,
                UiKey.Home => min, UiKey.End => max, _ => value,
            };
            changed(Math.Clamp(next, min, max));
        });
    }

    public void TextBox(string id, Box box, string value, Action<string> changed, string placeholder = "",
        bool live = false, int limit = 128, Face face = Face.Normal, float padding = 9)
    {
        if (limit < 0) throw new ArgumentOutOfRangeException(nameof(limit));
        bool active = _focus == id && _editing != null;
        // Follow model changes while the field is clean, preserving any uncommitted edit.
        if (active && _text == _editing!.Value && _text != value)
        {
            _text = value;
            LayoutText(face);
            _caret = _stops.Count - 1;
            _anchor = 0;
        }
        Panel(box, active ? Theme.Field : Fill(id));
        if (active) Panel(box, Theme.Accent, 6, 1);
        var inside = box.Inset(padding, 0);
        string text = active ? _text : value;
        if (active && face != _textFace) LayoutText(face);
        float caret = active ? _stops[_caret].X : 0;
        if (active)
            _textOffset = Math.Clamp(_textOffset, Math.Max(0, caret - Math.Max(0, inside.Width - 1)), caret);
        float x = inside.X - (active ? _textOffset : 0);
        Clip(inside, () =>
        {
            if (active && _anchor != _caret)
            {
                float anchor = _stops[_anchor].X;
                Panel(new(x + Math.Min(caret, anchor), inside.Center.Y - 9, Math.Abs(caret - anchor), 18),
                    Theme.Accent.WithAlpha(80), 1);
            }
            if (text.Length == 0) Label(inside, placeholder, 13, Theme.Muted);
            else Label(new(x, inside.Y, inside.Right - x, inside.Height), text, 13, face: face);
            if (active) Line(x + caret, inside.Center.Y - 8, x + caret, inside.Center.Y + 8, Theme.Accent);
        });
        Register(id, box, click: () =>
        {
            if (_focus == id && _editing != null) _caret = _anchor = NearestStop(_pointer.X - x);
        }, field: new(value, changed, live, limit, face));
    }

    public void DropDown(string id, Box box, IReadOnlyList<string> options, int selected, Action<int> changed)
    {
        if ((uint)selected >= options.Count) throw new ArgumentOutOfRangeException(nameof(selected));
        Panel(box, Fill(id));
        Label(box.Inset(11, 0).Left(box.Width - 38), options[selected], 13, face: Face.Strong);
        float x = box.Right - 16, y = box.Center.Y;
        Line(x - 4, y - 2, x, y + 2, Theme.Muted, 1.5f);
        Line(x, y + 2, x + 4, y - 2, Theme.Muted, 1.5f);
        void Select(int index)
        {
            if (_menu != id) return;
            CloseMenu();
            Invalidate();
            if ((uint)index < options.Count) changed(index);
        }
        Register(id, box, () =>
        {
            if ((uint)selected >= options.Count) return;
            _choice = selected;
            _choiceCount = options.Count;
            _menu = id;
            _select = Select;
        });
        if (_menu != id) return;
        _choiceCount = options.Count;
        _choice = Math.Min(_choice, _choiceCount - 1);
        _select = Select;
        _popup = () =>
        {
            _inPopup = true;
            const float row = 29;
            int count = Math.Min(options.Count, Math.Max(1, (int)((Size.Y - 24) / row)));
            int start = Math.Clamp(_choice - count / 2, 0, options.Count - count);
            float height = count * row + 8, width = Math.Min(Size.X - 12, Math.Max(box.Width, 155));
            float top = Math.Clamp(box.Bottom + 4, 4, Math.Max(4, Size.Y - height - 4));
            var menu = new Box(Math.Max(4, Math.Min(Size.X - width - 6, box.Right - width)), top, width, height);
            Shadow(menu, new(0, 0, 0, 164), 9, 8, new(0, 5));
            Panel(menu, Theme.Panel.WithAlpha(255), 9);
            Panel(menu, Theme.Edge, 9, 1);
            for (int i = 0; i < count; i++)
            {
                int index = start + i;
                string key = id + "/item/" + index;
                var item = new Box(menu.X + 4, top + 4 + i * row, width - 8, row);
                if (Hovered(key) || index == _choice) Panel(item, Theme.Hover, 5);
                Label(item.Inset(9, 0), options[index], 13, index == selected ? Theme.Accent : Theme.Text);
                Register(key, item, () => _select?.Invoke(index));
            }
            _inPopup = false;
        };
    }

    public void ScrollView(string id, Box box, float contentHeight, float offset, Action<float> scrolled, Action<Box> draw)
    {
        if (!float.IsFinite(offset)) throw new ArgumentOutOfRangeException(nameof(offset));
        float range = Math.Max(0, contentHeight - box.Height);
        if (!float.IsFinite(range) || contentHeight < 0) throw new ArgumentOutOfRangeException(nameof(contentHeight));
        var area = new ScrollState(box, _clip, _mask, _scroll, range, Math.Clamp(offset, 0, range), scrolled);
        if (range > 0) _areas.Add(area);
        var previous = _scroll;
        _scroll = area;
        try { Clip(box, () => draw(new(box.X, box.Y - area.Offset, box.Width - 10, contentHeight))); }
        finally { _scroll = previous; }
        if (range <= 0) return;
        float thumb = Math.Min(box.Height, Math.Max(22, box.Height * box.Height / contentHeight));
        float travel = box.Height - thumb;
        float y = box.Y + travel * area.Offset / range;
        Panel(new(box.Right - 5, y, 4, thumb), Hovered(id) || Pressed(id) ? Theme.Accent : Theme.Muted.WithAlpha(115), 2);
        Register(id, box.End(10), drag: p =>
        {
            if (travel > 0) area.Move((p.Y - box.Y - thumb / 2) / travel * range - area.Offset);
        });
    }
}
