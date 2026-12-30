using System.Numerics;

namespace Toy3D.UI;

public enum UiKey { Tab, Enter, Space, Escape, Left, Right, Up, Down, Home, End, Backspace, Delete, SelectAll }

public sealed partial class UiCanvas
{
    private sealed record Hit(string Id, Box Bounds, Box Clip, Action? Click, Action<Vector2>? Drag,
        Action<UiKey>? Key, TextField? Text, ScrollState? Scroll, bool Popup, MaskNode? Mask);
    private readonly List<Hit> _hits = [];
    private string? _focus, _capture, _hover, _menu;
    private Vector2 _pointer = new(-1, -1);
    private bool _keyboard, _inPopup;
    private Action? _popup;
    private int _choice, _choiceCount;
    private Action<int>? _select;
    private TextField? _editing;
    private string _text = "";
    private int _caret, _anchor;
    private float _textOffset;

    public bool Editing => _editing != null;
    public bool HasFocus => _focus != null;
    public bool Captured => _capture != null;
    public bool MenuOpen => _menu != null;
    public string? Focused => _focus;
    public bool Hovered(string id) => _hover == id && (_capture == null || _capture == id);
    public bool Pressed(string id) => _capture == id;
    public Box? BoundsOf(string id) => Find(id)?.Bounds;
    private Hit? Find(string id) => _hits.Find(h => h.Id == id);

    private Hit? At(Vector2 point)
    {
        for (int i = _hits.Count - 1; i >= 0; i--)
        {
            var hit = _hits[i];
            if ((_menu != null) == hit.Popup && hit.Clip.Contains(point) && hit.Bounds.Contains(point) &&
                (hit.Mask == null || hit.Mask.Contains(point))) return hit;
        }
        return null;
    }

    private void Register(string id, Box box, Action? click = null, Action<Vector2>? drag = null,
        Action<UiKey>? key = null, TextField? field = null)
    {
        _hits.Add(new(id, box, _clip, click, drag, key, field, _scroll, _inPopup, _mask));
        if (_keyboard && _focus == id) Panel(box.Inset(1, 1), Theme.Accent, 5, 1);
    }

    public bool Focus(string id)
    {
        var hit = Find(id);
        if (hit == null) return false;
        SetFocus(hit, true);
        return true;
    }

    private void SetFocus(Hit hit, bool keyboard)
    {
        _keyboard = keyboard;
        if (_focus != hit.Id)
        {
            Blur();
            _focus = hit.Id;
            _editing = hit.Text;
            _text = _editing?.Value ?? "";
            _caret = _text.Length;
            _anchor = 0;
            _textOffset = 0;
        }
        if (keyboard && hit.Scroll is { } area)
        {
            if (hit.Bounds.Y < area.Bounds.Y) area.Move(hit.Bounds.Y - area.Bounds.Y);
            else if (hit.Bounds.Bottom > area.Bounds.Bottom) area.Move(hit.Bounds.Bottom - area.Bounds.Bottom);
        }
        Invalidate();
    }

    public void Blur(bool commit = true)
    {
        var field = _editing;
        string text = _text;
        _capture = _focus = _menu = null;
        _editing = null;
        _text = "";
        _select = null;
        if (field != null && !field.Live && commit && field.Value != text) field.Changed(text);
        Invalidate();
    }

    public bool Move(Vector2 point)
    {
        _pointer = point;
        string? hover = At(point)?.Id;
        if (_hover != hover)
        {
            _hover = hover;
            Invalidate();
        }
        if (_capture != null && Find(_capture)?.Drag is { } drag)
        {
            drag(point);
            Invalidate();
        }
        return _capture != null || _menu != null || Bounds.Contains(point);
    }

    public bool Down(Vector2 point)
    {
        Move(point);
        var hit = At(point);
        if (_menu != null && hit == null)
        {
            _menu = null;
            Invalidate();
            return true;
        }
        if (hit == null)
        {
            Blur();
            return Bounds.Contains(point);
        }
        if (!hit.Popup) SetFocus(hit, false);
        _capture = hit.Id;
        hit.Drag?.Invoke(point);
        Invalidate();
        return true;
    }

    public bool Up(Vector2 point)
    {
        if (_capture == null) return false;
        Move(point);
        var hit = At(point);
        string captured = _capture;
        _capture = null;
        if (hit?.Id == captured) hit.Click?.Invoke();
        Invalidate();
        return true;
    }

    public bool Key(UiKey key, bool shift = false)
    {
        if (_menu != null)
        {
            if (key == UiKey.Enter || key == UiKey.Space) _select?.Invoke(_choice);
            else if (key == UiKey.Up || key == UiKey.Down)
                _choice = (_choice + (key == UiKey.Up ? -1 : 1) + _choiceCount) % _choiceCount;
            else if (key == UiKey.Home) _choice = 0;
            else if (key == UiKey.End) _choice = _choiceCount - 1;
            else _menu = null;
            _keyboard = true;
            Invalidate();
            return true;
        }
        if (key == UiKey.Tab)
        {
            var items = _hits.Where(h => !h.Popup && (h.Click != null || h.Key != null || h.Text != null)).ToList();
            if (items.Count == 0) return false;
            int index = items.FindIndex(h => h.Id == _focus);
            if (index < 0) index = shift ? 0 : -1;
            SetFocus(items[(index + (shift ? -1 : 1) + items.Count) % items.Count], true);
            return true;
        }
        if (_focus == null || Find(_focus) is not { } hit) return false;
        if (key == UiKey.Escape) { Blur(false); return true; }
        if (_editing != null) EditKey(key, shift);
        else if (key is UiKey.Enter or UiKey.Space) hit.Click?.Invoke();
        else if (hit.Key != null) hit.Key(key);
        else return false;
        Invalidate();
        return true;
    }

    private sealed record TextField(string Value, Action<string> Changed, bool Live, int Limit);

    public bool Input(char c)
    {
        if (_editing == null || char.IsControl(c) || char.IsSurrogate(c)) return false;
        if (_text.Length - Math.Abs(_caret - _anchor) >= _editing.Limit) return true;
        ReplaceSelection(c.ToString());
        return true;
    }

    private void ReplaceSelection(string insert)
    {
        int start = Math.Min(_caret, _anchor);
        _text = _text.Remove(start, Math.Abs(_caret - _anchor)).Insert(start, insert);
        _anchor = _caret = start + insert.Length;
        if (_editing is { Live: true } field) field.Changed(_text);
        Invalidate();
    }

    private void EditKey(UiKey key, bool shift)
    {
        switch (key)
        {
            case UiKey.Enter: Blur(); return;
            case UiKey.SelectAll: _anchor = 0; _caret = _text.Length; return;
            case UiKey.Home: _caret = 0; break;
            case UiKey.End: _caret = _text.Length; break;
            case UiKey.Left: _caret = Math.Max(0, _caret - 1); break;
            case UiKey.Right: _caret = Math.Min(_text.Length, _caret + 1); break;
            case UiKey.Backspace:
            case UiKey.Delete:
                if (_caret == _anchor) _anchor = Math.Clamp(_caret + (key == UiKey.Backspace ? -1 : 1), 0, _text.Length);
                ReplaceSelection("");
                return;
            default: return;
        }
        if (!shift) _anchor = _caret;
    }

    private sealed class ScrollState(Box bounds, float range, Action<float> set)
    {
        public Box Bounds => bounds;
        public float Offset;
        public void Move(float delta) => set(Offset = Math.Clamp(Offset + delta, 0, range));
    }

    private ScrollState? _scroll;
    private readonly List<ScrollState> _areas = [];

    public bool Wheel(float lines)
    {
        if (_menu != null)
        {
            _choice = Math.Clamp(_choice - Math.Sign(lines), 0, _choiceCount - 1);
            _keyboard = true;
        }
        else
        {
            var area = _areas.FindLast(a => a.Bounds.Contains(_pointer));
            if (area == null) return false;
            area.Move(-lines * 38);
            _hover = null;
        }
        Invalidate();
        return true;
    }
}
