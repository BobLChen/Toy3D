using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Starfall;

internal enum Phase { Waiting, Connecting, Pending, Ready, Countdown, Running, Result, Error }

// Both players simulate both boards. The wire carries a seed and ordered inputs, never scores or saves.
internal sealed class Duel : IDisposable
{
    internal const int Port = 47836, Duration = 180;
    private const uint Protocol = 0x31524653; // SFR1
    private const int PacketSize = 12;
    private enum Op : uint { Hello, Denied, Ready, Start, Slide, Swap, Done, Heartbeat, Resign, Request, Pending, Declined }

    private readonly Func<double> _now;
    private readonly byte[] _incoming = new byte[PacketSize], _outgoing = new byte[512];
    private readonly TcpListener? _listener;
    private Socket? _peer;
    private Task? _connecting;
    private int _received, _pending, _failed;
    private double _lastRead, _lastPing, _start, _expires;
    private double _rivalChanged = double.NegativeInfinity;
    private bool _authenticated, _finished, _otherFinished;
    internal bool Host => _listener != null;
    internal IPEndPoint Endpoint { get; }
    internal uint Code { get; }
    internal uint RoomNumber { get; private set; }
    internal string PeerAddress { get; private set; } = "";
    internal int RequestSeconds => Math.Clamp((int)Math.Ceiling(_expires - _now()), 0, 20);
    internal Transition? RivalLast { get; private set; }
    internal float RivalAge => (float)(_now() - _rivalChanged);
    internal Phase Phase { get; private set; }
    internal string Message { get; private set; } = "";
    internal Game? Local { get; private set; }
    internal Game? Rival { get; private set; }
    internal bool Playing => Phase == Phase.Running && !_finished && _now() < _start + Duration;
    internal int Seconds => Math.Clamp((int)Math.Ceiling(_start + (Phase == Phase.Countdown ? 0 : Duration) - _now()), 0, Duration);

    internal static bool Private(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var bytes = address.GetAddressBytes();
        return bytes[0] is 10 or 127 || bytes[0] == 192 && bytes[1] == 168 ||
            bytes[0] == 172 && bytes[1] is >= 16 and <= 31 || bytes[0] == 169 && bytes[1] == 254;
    }

    internal static IPAddress[] Addresses()
    {
        var addresses = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Count > 0)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address).Where(Private);
        return addresses.Append(IPAddress.Loopback).Distinct().ToArray();
    }

    internal Duel(IPAddress address, uint? joinCode = null, int port = Port, Func<double>? clock = null)
        : this(address, joinCode, port, clock, 0) { }

    internal static Duel Request(Listing room) => room.Number is >= 1000 and <= 9999
        ? new Duel(room.Address, null, Port, null, room.Number) : throw new ArgumentException("Invalid LAN listing.");

    private Duel(IPAddress address, uint? joinCode, int port, Func<double>? clock, uint number)
    {
        if (!Private(address) || joinCode is < 100000 or > 999999) throw new ArgumentException("Invalid LAN room.");
        _now = clock ?? (() => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency);
        _lastRead = _lastPing = _now();
        if (joinCode == null && number == 0)
        {
            RoomNumber = (uint)RandomNumberGenerator.GetInt32(1000, 10000);
            Code = (uint)RandomNumberGenerator.GetInt32(100000, 1000000);
            _listener = new TcpListener(address, port) { ExclusiveAddressUse = true };
            _listener.Server.Blocking = false;
            try { _listener.Start(2); }
            catch { _listener.Stop(); throw; }
            Endpoint = (IPEndPoint)_listener.LocalEndpoint;
            Phase = Phase.Waiting;
        }
        else
        {
            RoomNumber = number;
            Code = joinCode.GetValueOrDefault();
            Phase = Phase.Connecting;
            Endpoint = new(address, port);
            _peer = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try { _connecting = _peer.ConnectAsync(Endpoint); }
            catch { _peer.Dispose(); throw; }
        }
    }

    private void Connected()
    {
        _peer!.Blocking = false;
        _peer.NoDelay = true;
        _lastRead = _lastPing = _now();
        PeerAddress = ((IPEndPoint)_peer.RemoteEndPoint!).Address.ToString();
        if (!Host)
        {
            if (RoomNumber != 0) Send(Op.Request, RoomNumber);
            else Send(Op.Hello, Code);
        }
    }

    internal void Approve()
    {
        if (Host && Phase == Phase.Pending) Welcome();
    }

    private void Welcome()
    {
        if (!Send(Op.Ready, RoomNumber)) return;
        Phase = Phase.Ready;
        _authenticated = true;
    }

    internal void Decline()
    {
        if (!Host || Phase != Phase.Pending) return;
        if (Send(Op.Declined)) WaitForNext();
    }

    internal void Begin(uint? opening = null)
    {
        if (!Host || Phase != Phase.Ready) return;
        uint seed = opening ?? Session.NewSeed();
        if (seed == 0) throw new ArgumentOutOfRangeException(nameof(opening));
        if (Send(Op.Start, seed)) Start(seed);
    }

    private void Start(uint seed)
    {
        _listener?.Stop();
        Local = new Game(seed);
        Rival = new Game(seed);
        _start = _now() + 3;
        Phase = Phase.Countdown;
    }

    internal Transition? Slide(Direction direction) => Act(Op.Slide, (uint)direction);
    internal Transition? Swap(int from, int to) => (uint)from < Game.Count && (uint)to < Game.Count
        ? Act(Op.Swap, (uint)(from * Game.Count + to)) : null;

    private Transition? Act(Op op, uint value)
    {
        if (!Playing || Local!.Lost) return null;
        var result = Apply(Local, op, value);
        if (result == null || !Send(op, value)) return null;
        return result;
    }

    private static Transition? Apply(Game board, Op op, uint value)
    {
        var transition = op switch
        {
            Op.Slide when value < 4 => board.Slide((Direction)value),
            Op.Swap when value < Game.Count * Game.Count => board.Swap((int)value / Game.Count, (int)value % Game.Count),
            _ => null
        };
        if (board.Won) board.Continue();
        return transition;
    }

    // A second applicant may still have a stale listing. Do not leave their request
    // queued to take the seat automatically when the current guest leaves.
    private void CloseExtraConnection()
    {
        try
        {
            if (_listener!.Pending()) _listener.AcceptSocket().Dispose();
        }
        catch (SocketException) { /* The extra connection closed before accept. */ }
    }

    internal void Pump()
    {
        if (Phase is Phase.Error or Phase.Result) return;
        try
        {
            double now = _now();
            if (Host && Phase is Phase.Pending or Phase.Ready) CloseExtraConnection();
            if (_peer == null)
            {
                if (_listener == null || !_listener.Pending()) return;
                try { _peer = _listener.AcceptSocket(); }
                catch (SocketException e) when (e.SocketErrorCode == SocketError.WouldBlock) { return; }
                if (_peer.RemoteEndPoint is not IPEndPoint ep || !Private(ep.Address)) { Reject(); return; }
                Connected();
            }
            if (_connecting != null)
            {
                if (!_connecting.IsCompleted)
                {
                    if (now - _lastRead > 6) Fail("连接超时，请核对地址和防火墙设置");
                    return;
                }
                _connecting.GetAwaiter().GetResult();
                _connecting = null;
                Connected();
                if (_peer == null) return;
            }
            if (Phase == Phase.Pending && now >= _expires)
            {
                if (Host) Decline();
                else Fail("房主暂未响应，请重新申请");
                return;
            }
            if (Phase == Phase.Countdown && now >= _start) Phase = Phase.Running;
            Flush();
            // Bound both buffering and work on the render thread, including partial TCP reads.
            for (int i = 0; i < 24 && _peer != null && _peer.Poll(0, SelectMode.SelectRead); i++)
            {
                int bytes = _peer.Receive(_incoming.AsSpan(_received), SocketFlags.None, out var error);
                if (error == SocketError.WouldBlock) break;
                if (bytes == 0 || error != SocketError.Success) { Disconnected(); return; }
                _received += bytes;
                if (_received < PacketSize) continue;
                _received = 0;
                if (BinaryPrimitives.ReadUInt32LittleEndian(_incoming) != Protocol ||
                    !Handle((Op)BinaryPrimitives.ReadUInt32LittleEndian(_incoming.AsSpan(4)),
                        BinaryPrimitives.ReadUInt32LittleEndian(_incoming.AsSpan(8)), now))
                {
                    if (Host && !_authenticated) Reject();
                    else Fail("对战数据无效，请使用相同版本");
                    return;
                }
                if (_peer == null || Phase is Phase.Error or Phase.Result) return;
                _lastRead = now;
                if (_finished && _otherFinished) break;
            }
            bool paired = _authenticated || Phase == Phase.Pending;
            if (now - _lastRead > (paired ? 10 : 5)) { Disconnected(); return; }
            if (!paired) return;
            if (now - _lastPing >= 1) { _lastPing = now; if (!Send(Op.Heartbeat)) return; }
            if (Phase != Phase.Running) return;
            if (!_finished && (now >= _start + Duration || Local!.Lost))
            {
                _finished = true;
                if (!Send(Op.Done)) return;
            }
            if (_finished && _otherFinished && _pending == 0)
            {
                int comparison = Local!.Current.Score.CompareTo(Rival!.Current.Score);
                Complete(comparison == 0 ? "平局" : comparison > 0 ? "你赢了！" : "对手获胜");
            }
            else if (now > _start + Duration + 3) Fail("对手未完成结算，比赛已中断");
        }
        catch (SocketException) { Disconnected(); }
    }

    private bool Handle(Op op, uint value, double now)
    {
        if (!_authenticated)
        {
            if (Phase == Phase.Pending && op == Op.Heartbeat) return value == 0;
            if (Host)
            {
                if (Phase != Phase.Waiting) return false;
                if (op == Op.Hello && value == Code) { Welcome(); return true; }
                if (op == Op.Request && value == RoomNumber)
                {
                    Phase = Phase.Pending;
                    _expires = now + 20;
                    Send(Op.Pending, RoomNumber);
                    return true;
                }
                if (Send(Op.Denied)) Reject();
                return true;
            }
            if (op == Op.Denied) { Fail(Code != 0 ? "房间码不正确，请核对后重试" : "房间已更新，请重新选择"); return true; }
            if (op == Op.Declined) { Fail("本次加入申请未获同意"); return true; }
            if (op == Op.Pending && Phase == Phase.Connecting && RoomNumber != 0 && value == RoomNumber)
            {
                Phase = Phase.Pending;
                _expires = now + 20;
                return true;
            }
            if (op != Op.Ready || value is < 1000 or > 9999 ||
                RoomNumber != 0 && (Phase != Phase.Pending || value != RoomNumber)) return false;
            RoomNumber = value;
            _authenticated = true;
            Phase = Phase.Ready;
            return true;
        }
        if (op == Op.Heartbeat) return value == 0;
        if (op == Op.Start && !Host && Phase == Phase.Ready && value != 0) { Start(value); return true; }
        if (Phase is not (Phase.Running or Phase.Countdown)) return false;
        if (op == Op.Resign) { Complete("对手认输，你赢了！"); return true; }
        if (_otherFinished || now < _start - .5 || now > _start + Duration + 1.5) return false;
        if (op == Op.Done && (Rival!.Lost || now >= _start + Duration - 1.5))
        {
            _otherFinished = true;
            return true;
        }
        // Small burst allowance for coalesced packets. Reject commands impossible at game speed.
        if (Rival!.Current.Moves >= (long)(Math.Max(0, now - _start) * 9) + 6 || Rival.Lost) return false;
        RivalLast = Apply(Rival, op, value);
        _rivalChanged = now;
        return RivalLast != null;
    }

    private bool Send(Op op, uint value = 0)
    {
        if (_peer == null || _pending + PacketSize > _outgoing.Length) { Fail("网络拥堵，请重新连接"); return false; }
        var frame = _outgoing.AsSpan(_pending, PacketSize);
        BinaryPrimitives.WriteUInt32LittleEndian(frame, Protocol);
        BinaryPrimitives.WriteUInt32LittleEndian(frame[4..], (uint)op);
        BinaryPrimitives.WriteUInt32LittleEndian(frame[8..], value);
        _pending += PacketSize;
        try { Flush(); return true; }
        catch (SocketException) { Disconnected(); return false; }
    }

    private void Flush()
    {
        if (_pending == 0) return;
        int sent = _peer!.Send(_outgoing.AsSpan(0, _pending), SocketFlags.None, out var error);
        if (error == SocketError.WouldBlock) return;
        if (error != SocketError.Success || sent == 0) throw new SocketException((int)error);
        _pending -= sent;
        _outgoing.AsSpan(sent, _pending).CopyTo(_outgoing);
    }

    private void WaitForNext()
    {
        _peer?.Dispose();
        _peer = null;
        _authenticated = false;
        PeerAddress = "";
        Phase = Phase.Waiting;
        _received = _pending = 0;
    }

    private void Reject()
    {
        WaitForNext();
        if (++_failed >= 5) Fail("尝试次数过多，请重新创建房间");
    }

    private void Disconnected()
    {
        if (Host && Phase is Phase.Pending or Phase.Ready) WaitForNext();
        else if (Host && !_authenticated) Reject();
        else if (Phase is Phase.Pending or Phase.Ready) Fail("房主已关闭房间或连接中断");
        else if (_authenticated) Fail("对手连接中断，本局不计胜负");
        else Fail(RoomNumber != 0 ? "连接失败，房间可能已满或已关闭" : "连接失败，请检查地址和防火墙");
    }

    private void Complete(string title)
    {
        Message = title;
        Phase = Phase.Result;
    }

    private void Fail(string reason)
    {
        Message = reason;
        Phase = Phase.Error;
        Dispose();
    }

    internal void Resign()
    {
        if (Phase is Phase.Countdown or Phase.Running && Send(Op.Resign)) Complete("已认输");
    }

    public void Dispose()
    {
        _listener?.Stop();
        _peer?.Dispose();
        _peer = null;
        if (_connecting != null)
        {
            _ = _connecting.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            _connecting = null;
        }
    }
}
