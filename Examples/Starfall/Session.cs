using System.Numerics;
using Silk.NET.Input;
using Toy3D.UI;

namespace Starfall;

internal enum Popup { None, Help, Restart, Win, Loss, Lan, Join, Room, Leave }
internal enum Button
{
    None, Help, Sound, Music, Swap, Undo, New, Accept, Back, Lan, Host, Join, Cycle, Address, Code, Leave,
    Room1, Room2, Room3, Previous, Next, Approve, Decline
}
internal enum Cue { Step, Merge, Charge, Swap, Undo, Win, Click }

internal readonly record struct Layout(Vector2 Size, float Scale, bool Compact, Vector2 Origin, bool Duel)
{
    public static Layout Fit(float width, float height, bool duel = false)
    {
        bool compact = width / height < 1.17f;
        Vector2 design = compact ? new(660, duel ? 1100 : 970) : new(1200, 800);
        float scale = Math.Min(width / design.X, height / design.Y);
        var size = new Vector2(width, height) / scale;
        return new(size, scale, compact, (size - design) * .5f, duel);
    }

    public Box Board => new(Origin.X + (Compact ? 30 : 528), Origin.Y + (Compact ? Duel ? 326 : 196 : 97), 600, 600);
    public Box Cell(int index) => new(Board.X + 18 + index % 4 * 144, Board.Y + 18 + index / 4 * 144, 132, 132);
    public int Index(Vector2 p)
    {
        for (int i = 0; i < Game.Count; ++i)
            if (Cell(i).Contains(p)) return i;
        return -1;
    }
}

internal readonly record struct Strike(int From, int To, float Time, bool Charged);

internal sealed partial class Session(Game game) : IDisposable
{
    internal const float Travel = .112f;
    private readonly Queue<Direction> _buffer = new();
    private Popup _popup;
    private Vector2? _down;
    private Button _pressed;
    private float _noticeTime;
    private string _notice = "";
    internal readonly List<(Box Area, Button Action)> Buttons = [];
    internal readonly List<Strike> Strikes = [];
    internal Game Solo { get; } = game;
    internal Game Game => Match?.Local ?? Solo;
    internal Layout Layout { get; set; }
    internal Vector2 Pointer { get; private set; } = new(-1);
    internal float Time { get; private set; }
    internal float Age { get; private set; } = 1;
    internal Transition? Last { get; private set; }
    internal bool Selecting { get; private set; }
    internal int Selected { get; private set; } = -1;
    internal string Notice => _noticeTime > 0 ? _notice : "";
    internal Popup Modal => Match is { Phase: not Phase.Running } ? Popup.Room :
        _popup != Popup.None ? _popup : Match != null || Age < .3f ? Popup.None :
        Game.Won ? Popup.Win : Game.Lost ? Popup.Loss : Popup.None;
    internal event Action<Cue, int>? Sound;

    internal void Tell(string message, float duration = 2.1f)
    {
        _notice = message;
        _noticeTime = duration;
    }

    private void Play(Cue cue, int rank = 0)
    {
        if (!Solo.Muted) Sound?.Invoke(cue, rank);
    }

    internal void Tick(float seconds)
    {
        bool travelling = Age < Travel;
        Time += seconds;
        Age += seconds;
        _noticeTime -= seconds;
        for (int i = Strikes.Count - 1; i >= 0; --i)
            if (Time - Strikes[i].Time >= .38f) Strikes.RemoveAt(i);
        if (travelling && Age >= Travel && Last is { Merges.Length: > 0 } turn)
        {
            foreach (int cell in turn.Merges)
            {
                var source = turn.Pieces.Last(p => p.To == cell);
                Strikes.Add(new(source.From, cell, Time - Age + Travel, turn.Merges.Length > 1));
            }
            int rank = (int)Math.Min(int.MaxValue, turn.Merges.Max(i => Game.Current.Cells[i].GetBitLength() - 1));
            Play(Game.Won ? Cue.Win : turn.Merges.Length > 1 ? Cue.Charge : Cue.Merge, rank);
        }
        if (Modal == Popup.None && Age >= Travel + .035f && _buffer.TryDequeue(out var direction)) Slide(direction);
    }

    private void Show(Transition change)
    {
        Last = change;
        Age = _noticeTime = 0;
        if (Game.Won || Game.Lost) _buffer.Clear();
        if (change.Spawn < 0) Play(Cue.Swap);
        else if (change.Merges.Length == 0) Play(Cue.Step);
    }

    private void Slide(Direction direction)
    {
        var result = Match != null ? Match.Slide(direction) : Game.Slide(direction);
        if (result != null) Show(result);
        else if (Game.Charged && Game.Stuck) Tell("使用星能换位，腾出合并机会");
    }

    internal void Move(Direction direction)
    {
        if (Modal != Popup.None || Game.Won || Game.Lost || Selecting) return;
        if (Age < Travel + .035f || _buffer.Count > 0)
        {
            if (_buffer.Count < 4) _buffer.Enqueue(direction);
        }
        else Slide(direction);
    }

    internal void KeyDown(Key key)
    {
        if (RoomKey(key)) return;
        if (key == Key.Escape)
        {
            if (Selecting) CancelSelection();
            else if (_popup != Popup.None) Activate(Button.Back);
            else if (Modal == Popup.None) Activate(Match == null ? Button.Help : Button.Leave);
            return;
        }
        if (key == Key.L) { Activate(Button.Lan); return; }
        if (key == Key.B) { Activate(Button.Music); return; }
        if (key == Key.M) { Activate(Button.Sound); return; }
        if (key == Key.Enter && Modal != Popup.None) { Activate(Button.Accept); return; }
        if (key is Key.Z or Key.Backspace && Modal is Popup.None or Popup.Loss)
        {
            Activate(Button.Undo);
            return;
        }
        if (Modal != Popup.None) return;
        switch (key)
        {
            case Key.A or Key.Left: Move(Direction.Left); break;
            case Key.D or Key.Right: Move(Direction.Right); break;
            case Key.W or Key.Up: Move(Direction.Up); break;
            case Key.S or Key.Down: Move(Direction.Down); break;
            case Key.R: Activate(Button.New); break;
            case Key.F1: Activate(Button.Help); break;
            case Key.Space: Activate(Button.Swap); break;
        }
    }

    private void CancelSelection()
    {
        Selected = -1;
        Selecting = false;
        _noticeTime = 0;
    }

    private void ClearAnimation()
    {
        Last = null;
        Strikes.Clear();
        Age = 1;
        CancelSelection();
    }

    internal void Activate(Button button)
    {
        if (button == Button.None) return;
        _buffer.Clear();
        var popup = Modal;
        if (RoomAction(button)) return;
        switch (button)
        {
            case Button.Help:
                CancelSelection();
                _popup = Popup.Help;
                break;
            case Button.Sound:
                Solo.ToggleSound();
                break;
            case Button.Music:
                Solo.ToggleMusic();
                break;
            case Button.Swap:
                if (Selecting) CancelSelection();
                else if (!Game.Charged) Tell("一手合并两组或更多数字，即可积攒星能");
                else { Selecting = true; _noticeTime = 0; }
                break;
            case Button.Undo:
                if (!Game.Undo()) { Tell("暂无可撤销的操作"); return; }
                ClearAnimation();
                Play(Cue.Undo);
                return;
            case Button.New:
                CancelSelection();
                _popup = Popup.Restart;
                break;
            case Button.Accept:
                if (popup is Popup.Restart or Popup.Loss)
                {
                    Game.Restart(NewSeed());
                    ClearAnimation();
                }
                else if (popup == Popup.Win) Game.Continue();
                _popup = Popup.None;
                break;
            case Button.Back:
                _popup = Popup.None;
                break;
        }
        Play(Cue.Click);
    }

    internal static uint NewSeed() => (uint)Random.Shared.NextInt64(1, 1L << 32);

    private void Select(int index)
    {
        if (index < 0) return;
        if (Selected == index) { Selected = -1; return; }
        if (Selected < 0) { Selected = index; Play(Cue.Click); return; }
        var change = Match != null ? Match.Swap(Selected, index) : Game.Swap(Selected, index);
        if (change != null)
        {
            CancelSelection();
            Show(change);
        }
        else Tell("请选择数值不同的两格");
    }

    internal Button Hit(Vector2 point)
    {
        foreach (var (area, action) in Buttons)
            if (area.Contains(point)) return action;
        return Button.None;
    }

    internal void Hover(Vector2 point) => Pointer = point;

    internal void Down(Vector2 point)
    {
        Pointer = point;
        _pressed = Hit(point);
        _pressedRoom = RoomAt(_pressed);
        _down = point;
    }

    internal void Release(Vector2 point)
    {
        Pointer = point;
        if (_down is not { } start) return;
        _down = null;
        if (_pressed != Button.None)
        {
            if (Hit(point) == _pressed && _pressedRoom == RoomAt(_pressed)) Activate(_pressed);
            return;
        }
        if (Modal != Popup.None || !Layout.Board.Contains(start)) return;
        if (Selecting)
        {
            if (Layout.Index(start) == Layout.Index(point)) Select(Layout.Index(point));
            return;
        }
        var delta = point - start;
        if (delta.LengthSquared() < 18 * 18) return;
        Move(Math.Abs(delta.X) > Math.Abs(delta.Y)
            ? delta.X > 0 ? Direction.Right : Direction.Left
            : delta.Y > 0 ? Direction.Down : Direction.Up);
    }

    internal void CancelInput()
    {
        _down = null;
        _buffer.Clear();
        Pointer = new(-1);
    }
}
