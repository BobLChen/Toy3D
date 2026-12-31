using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Silk.NET.Input;

namespace Starfall;

internal sealed partial class Session
{
    private IPAddress[] _addresses = [IPAddress.Loopback];
    private int _adapter, _page;
    private RoomDirectory? _directory;
    private Listing? _pressedRoom;
    internal int RoomCount => _directory?.Count ?? 0;
    internal int PageCount => Math.Max(1, (RoomCount + 2) / 3);
    internal int Page => Math.Min(_page, PageCount - 1);
    internal bool Discoverable => _directory?.Online == true;

    internal Listing? RoomAt(Button action)
    {
        if (action is < Button.Room1 or > Button.Room3) return null;
        int index = 3 * Page + (action - Button.Room1);
        return index < RoomCount ? _directory![index] : null;
    }

    private void UpdateDirectory()
    {
        _directory?.Dispose();
        _directory = null;
        try
        {
            if (Match is { Host: true, Phase: Phase.Waiting, Endpoint.Port: Duel.Port } room)
                _directory = new RoomDirectory(new Listing(room.Endpoint.Address, room.RoomNumber));
            else if (_popup == Popup.Lan && Match == null) _directory = new RoomDirectory();
            _directory?.Pump();
        }
        catch (SocketException) { /* Direct address and code still work without UDP. */ }
    }

    internal IPAddress LocalAddress => _addresses[_adapter];
    internal bool HasAdapters => _addresses.Length > 1;
    internal Duel? Match { get; private set; }
    internal string Address { get; private set; } = "";
    internal string Code { get; private set; } = "";
    internal bool EditingCode { get; private set; }
    internal string Problem { get; private set; } = "";

    internal void Type(char c)
    {
        if (Modal != Popup.Join) return;
        if (EditingCode)
        {
            if (char.IsAsciiDigit(c) && Code.Length < 6) Code += c;
        }
        else if (c == ' ') EditingCode = true;
        else if ((char.IsAsciiDigit(c) || c == '.') && Address.Length < 15) Address += c;
        Problem = "";
    }

    private bool RoomKey(Key key)
    {
        if (key is Key.M or Key.B || Modal is not (Popup.Lan or Popup.Join or Popup.Room or Popup.Leave)) return false;
        if (Modal == Popup.Room && Match?.Phase == Phase.Countdown) return true;
        if (key == Key.Escape) Activate(Button.Back);
        else if (Modal == Popup.Lan && key == Key.Left) Activate(Button.Previous);
        else if (Modal == Popup.Lan && key == Key.Right) Activate(Button.Next);
        else if (key == Key.Enter)
        {
            if (Modal == Popup.Join && !EditingCode) EditingCode = true;
            else if (Match is { Phase: Phase.Pending, Host: true }) Activate(Button.Approve);
            else Activate(Button.Accept);
        }
        else if (Modal == Popup.Join)
        {
            if (key == Key.Tab) EditingCode = !EditingCode;
            if (key == Key.Backspace)
            {
                if (EditingCode && Code.Length > 0) Code = Code[..^1];
                else if (EditingCode) EditingCode = false;
                else if (Address.Length > 0) Address = Address[..^1];
            }
            if (key == Key.Delete) { if (EditingCode) Code = ""; else Address = ""; }
        }
        return true;
    }

    private bool RoomAction(Button action)
    {
        if (action is Button.Sound or Button.Music) return false;
        if (Match != null && action is Button.Undo or Button.New or Button.Lan) return true;
        if (action == Button.Lan && Modal is Popup.None or Popup.Win or Popup.Loss)
        {
            CancelSelection();
            _popup = Popup.Lan;
            _adapter = _page = 0;
            UpdateDirectory();
            Problem = "";
            try { _addresses = Duel.Addresses(); }
            catch (NetworkInformationException) { _addresses = [IPAddress.Loopback]; }
            return true;
        }
        if (action == Button.Leave && Match?.Phase == Phase.Running)
        {
            CancelSelection();
            _popup = Popup.Leave;
            return true;
        }
        if (Modal == Popup.Leave)
        {
            if (action == Button.Accept) Match?.Resign();
            _popup = Popup.None;
            return true;
        }
        if (Modal == Popup.Room && Match is { } duel)
        {
            if (duel is { Host: true, Phase: Phase.Pending })
            {
                if (action == Button.Approve) duel.Approve();
                else if (action is Button.Back or Button.Decline) duel.Decline();
                UpdateDirectory();
            }
            else if (action == Button.Back || action == Button.Accept && duel.Phase is Phase.Result or Phase.Error)
            {
                duel.Dispose();
                Match = null;
                _popup = action == Button.Back && duel.Phase != Phase.Result ? Popup.Lan : Popup.None;
                ClearAnimation();
                UpdateDirectory();
            }
            else if (action == Button.Accept)
            {
                duel.Begin();
                if (duel.Phase == Phase.Waiting && _directory == null) UpdateDirectory();
            }
            return true;
        }
        if (Modal is not (Popup.Lan or Popup.Join)) return false;
        Problem = "";
        switch (action)
        {
            case Button.Back:
                _popup = Modal == Popup.Join ? Popup.Lan : Popup.None;
                UpdateDirectory();
                break;
            case Button.Previous: _page = Math.Max(0, Page - 1); break;
            case Button.Next: _page = Math.Min(PageCount - 1, Page + 1); break;
            case >= Button.Room1 and <= Button.Room3 when RoomAt(action) is { } listing:
                try { Attach(Duel.Request(listing)); }
                catch (SocketException) { Problem = "连接失败，请重试或手动加入"; }
                break;
            case Button.Cycle: _adapter = (_adapter + 1) % _addresses.Length; break;
            case Button.Join: _popup = Popup.Join; Code = ""; EditingCode = false; UpdateDirectory(); break;
            case Button.Address: EditingCode = false; break;
            case Button.Code: EditingCode = true; break;
            case Button.Host when Modal == Popup.Lan: OpenRoom(LocalAddress, null); break;
            case Button.Accept when Modal == Popup.Join:
                if (!IPAddress.TryParse(Address, out var ip) || !Duel.Private(ip) || ip.ToString() != Address)
                {
                    Problem = "请输入房主的局域网 IPv4 地址";
                    EditingCode = false;
                }
                else if (!uint.TryParse(Code, out uint code) || code is < 100000 or > 999999)
                {
                    Problem = "请输入六位房间码";
                    EditingCode = true;
                }
                else OpenRoom(ip, code);
                break;
        }
        return true;
    }

    private void OpenRoom(IPAddress ip, uint? code)
    {
        try { Attach(new Duel(ip, code)); }
        catch (SocketException) { Problem = "无法建立连接，请检查网卡或端口占用"; }
    }

    internal void Attach(Duel duel)
    {
        Match?.Dispose();
        Match = duel;
        _popup = Popup.None;
        CancelInput();
        ClearAnimation();
        UpdateDirectory();
    }

    internal void PumpDuel()
    {
        _directory?.Pump();
        if (Match == null) return;
        var phase = Match.Phase;
        Match.Pump();
        if (phase == Match.Phase) return;
        UpdateDirectory();
        CancelInput();
        if (Match.Phase is Phase.Result or Phase.Error or Phase.Countdown or Phase.Running)
        {
            _popup = Popup.None;
            ClearAnimation();
        }
    }

    public void Dispose()
    {
        _directory?.Dispose();
        _directory = null;
        Match?.Dispose();
    }
}
