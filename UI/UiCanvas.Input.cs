using System.Globalization;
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
    private readonly List<(int Offset, float X)> _stops = [];
    private Face _textFace;
    private char _highSurrogate;
    private bool _selectOnPress;

    public bool Editing => _editing != null;
    public bool HasFocus => _focus != null;
    public bool Captured => _capture != null;
    public bool MenuOpen => _menu != null;
    public string? Focused => _focus;
    public bool Hovered(string id) => _hover == id && (_capture == null || _capture == id);
    public bool Pressed(string id) => _capture == id;
    public Box? BoundsOf(string id) => Find(id)?.Bounds;
    private Hit? Find(string id)
    {
        foreach (var hit in _hits)
            if (hit.Id == id) return hit;
        return null;
    }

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
        if (!_drawing) throw new InvalidOperationException("Draw from inside UiCanvas.Render.");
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
            if (_editing != null) LayoutText(_editing.Face);
            _caret = Math.Max(0, _stops.Count - 1);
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

    private void ResetInput()
    {
        _hits.Clear();
        _areas.Clear();
        _hover = null;
        _popup = null;
        Blur(false);
    }

    private void CloseMenu()
    {
        _menu = null;
        _select = null;
        _choiceCount = 0;
    }

    public void Blur(bool commit = true)
    {
        var field = _editing;
        string text = _text;
        _capture = _focus = null;
        CloseMenu();
        _editing = null;
        _highSurrogate = default;
        _stops.Clear();
        if (_stops.Capacity > 4096) _stops.TrimExcess();
        _text = "";
        Invalidate();
        if (field != null && !field.Live && commit && field.Value != text) field.Changed(text);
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
            Invalidate();
            drag(point);
        }
        return _capture != null || _menu != null || Bounds.Contains(point);
    }

    public bool Down(Vector2 point)
    {
        Move(point);
        var hit = At(point);
        if (_menu != null && hit == null)
        {
            CloseMenu();
            Invalidate();
            return true;
        }
        if (hit == null)
        {
            Blur();
            return Bounds.Contains(point);
        }
        _selectOnPress = hit.Text != null && _focus != hit.Id;
        _highSurrogate = default;
        if (!hit.Popup) SetFocus(hit, false);
        _capture = hit.Id;
        hit.Drag?.Invoke(point);
        Invalidate();
        return true;
    }

    public bool Up(Vector2 point)
    {
        if (_capture is not { } captured) return false;
        Move(point);
        if (_capture != captured) return true; // A drag callback can cancel or replace capture.
        var hit = At(point);
        _capture = null;
        Invalidate();
        if (!_selectOnPress && hit?.Id == captured) hit.Click?.Invoke();
        return true;
    }

    public bool Key(UiKey key, bool shift = false)
    {
        _highSurrogate = default;
        if (_menu != null)
        {
            if (key == UiKey.Enter || key == UiKey.Space) _select?.Invoke(_choice);
            else if (key == UiKey.Up || key == UiKey.Down)
                _choice = (_choice + (key == UiKey.Up ? -1 : 1) + _choiceCount) % _choiceCount;
            else if (key == UiKey.Home) _choice = 0;
            else if (key == UiKey.End) _choice = _choiceCount - 1;
            else CloseMenu();
            _keyboard = true;
            Invalidate();
            return true;
        }
        if (key == UiKey.Tab)
        {
            int current = -1;
            for (int i = 0; i < _hits.Count; i++)
                if (_hits[i].Id == _focus) { current = i; break; }
            int index = current < 0 && shift ? 0 : current;
            for (int i = 0; i < _hits.Count; i++)
            {
                index = (index + (shift ? -1 : 1) + _hits.Count) % _hits.Count;
                var item = _hits[index];
                if (item.Popup || item.Click == null && item.Key == null && item.Text == null) continue;
                SetFocus(item, true);
                return true;
            }
            return false;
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

    private sealed record TextField(string Value, Action<string> Changed, bool Live, int Limit, Face Face);

    // Caret and anchor are indices into grapheme boundaries, including the end.
    // Keep advances in the same order and units as Label.
    private void LayoutText(Face face)
    {
        _textFace = face;
        _stops.Clear();
        _stops.Add((0, 0));
        float x = 0;
        for (int i = 0; i < _text.Length;)
        {
            int length = StringInfo.GetNextTextElementLength(_text.AsSpan(i));
            foreach (var rune in _text.AsSpan(i, length).EnumerateRunes())
                x += Fonts.Get(rune.Value, face, false).Advance * 13;
            i += length;
            _stops.Add((i, x));
        }
    }

    private int NearestStop(float x)
    {
        int low = 0, high = _stops.Count - 1;
        while (low < high)
        {
            int mid = (low + high) >> 1;
            if (x < (_stops[mid].X + _stops[mid + 1].X) * 0.5f) high = mid;
            else low = mid + 1;
        }
        return low;
    }

    public bool Input(char c)
    {
        char high = _highSurrogate;
        _highSurrogate = default;
        if (_editing == null || char.IsControl(c)) return false;
        if (char.IsHighSurrogate(c))
        {
            _highSurrogate = c;
            return true;
        }
        if (char.IsLowSurrogate(c))
        {
            if (high == default) return false;
            ReplaceSelection([high, c]);
        }
        else ReplaceSelection([c]);
        return true;
    }

    /// <summary>Insert a complete, single-line UTF-16 text event without splitting surrogate pairs.</summary>
    public bool Input(ReadOnlySpan<char> text)
    {
        _highSurrogate = default;
        if (_editing == null || text.IsEmpty) return false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsControl(c) || char.IsLowSurrogate(c)) return false;
            if (char.IsHighSurrogate(c) && (++i == text.Length || !char.IsLowSurrogate(text[i]))) return false;
        }
        ReplaceSelection(text);
        return true;
    }

    private void ReplaceSelection(ReadOnlySpan<char> insert)
    {
        int start = _stops[Math.Min(_caret, _anchor)].Offset;
        int end = _stops[Math.Max(_caret, _anchor)].Offset;
        if (!insert.IsEmpty && insert.Length > _editing!.Limit - (_text.Length - (end - start))) return;
        if (insert.IsEmpty && start == end) return;
        _text = string.Concat(_text.AsSpan(0, start), insert, _text.AsSpan(end));
        // Adjacent text can become a single grapheme after insertion or deletion.
        LayoutText(_textFace);
        _caret = 0;
        while (_stops[_caret].Offset < start + insert.Length) _caret++;
        _anchor = _caret;
        Invalidate();
        if (_editing is { Live: true } field) field.Changed(_text);
    }

    private void EditKey(UiKey key, bool shift)
    {
        switch (key)
        {
            case UiKey.Enter: Blur(); return;
            case UiKey.SelectAll: _anchor = 0; _caret = _stops.Count - 1; return;
            case UiKey.Home: _caret = 0; break;
            case UiKey.End: _caret = _stops.Count - 1; break;
            case UiKey.Left: _caret = Math.Max(0, _caret - 1); break;
            case UiKey.Right: _caret = Math.Min(_stops.Count - 1, _caret + 1); break;
            case UiKey.Backspace:
            case UiKey.Delete:
                if (_caret == _anchor) _anchor = Math.Clamp(_caret + (key == UiKey.Backspace ? -1 : 1), 0, _stops.Count - 1);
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
