using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Starfall;

internal readonly record struct Listing(IPAddress Address, uint Number);

// Short-lived LAN announcements. The public room number is independent of the private entry code.
internal sealed class RoomDirectory : IDisposable
{
    internal const int Port = 47837;
    private const uint Available = 0x324C4653, Withdrawn = 0x32584653;
    private const int Limit = 24;
    private readonly Socket _socket;
    private readonly List<(Listing Room, long Seen)> _entries = [];
    private readonly Listing? _host;
    private long _next;
    private bool _disposed;
    internal bool Online { get; private set; } = true;
    internal int Count => _entries.Count;
    internal Listing this[int i] => _entries[i].Room;

    internal RoomDirectory(Listing? host = null)
    {
        _host = host;
        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { Blocking = false };
        try
        {
            if (host is { } listing)
            {
                _socket.EnableBroadcast = true;
                _socket.Ttl = 1;
                _socket.Bind(new IPEndPoint(listing.Address, 0));
            }
            else
            {
                _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _socket.Bind(new IPEndPoint(IPAddress.Any, Port));
            }
        }
        catch { _socket.Dispose(); throw; }
    }

    internal void Pump()
    {
        long now = Environment.TickCount64;
        if (_host != null)
        {
            if (now < _next) return;
            _next = now + 1000;
            Announce(Available);
            return;
        }
        for (int i = _entries.Count - 1; i >= 0; i--)
            if (now - _entries[i].Seen > 3600) _entries.RemoveAt(i);

        Span<byte> packet = stackalloc byte[9];
        try
        {
            for (int i = 0; i < 32 && _socket.Poll(0, SelectMode.SelectRead); i++)
            {
                EndPoint source = new IPEndPoint(IPAddress.Any, 0);
                int length = _socket.ReceiveFrom(packet, SocketFlags.None, ref source);
                if (length == 8 && source is IPEndPoint sender) Observe(sender.Address, packet[..length], now);
            }
            Online = true;
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.WouldBlock or SocketError.MessageSize) { }
        catch (SocketException) { Online = false; }
    }

    private void Observe(IPAddress address, ReadOnlySpan<byte> packet, long now)
    {
        if (!Duel.Private(address)) return;
        uint header = BinaryPrimitives.ReadUInt32LittleEndian(packet);
        uint id = BinaryPrimitives.ReadUInt32LittleEndian(packet[4..]);
        if (header is not (Available or Withdrawn) || id is < 1000 or > 9999) return;
        var listing = new Listing(address, id);
        int index = _entries.FindIndex(item => item.Room.Address.Equals(address));
        if (header == Withdrawn)
        {
            if (index >= 0 && _entries[index].Room == listing) _entries.RemoveAt(index);
        }
        else if (index >= 0) _entries[index] = (listing, now);
        else if (_entries.Count < Limit) _entries.Add((listing, now));
    }

    private void Announce(uint header)
    {
        if (_host is not { } listing) return;
        Span<byte> packet = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(packet, header);
        BinaryPrimitives.WriteUInt32LittleEndian(packet[4..], listing.Number);
        try
        {
            if (!IPAddress.IsLoopback(listing.Address))
                _socket.SendTo(packet, new IPEndPoint(IPAddress.Broadcast, Port));
            Online = true;
        }
        catch (SocketException) { Online = false; }
        // Same-PC delivery is independent of LAN broadcast support and local listeners.
        try { _socket.SendTo(packet, new IPEndPoint(listing.Address, Port)); }
        catch (SocketException) { if (IPAddress.IsLoopback(listing.Address)) Online = false; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_host != null) Announce(Withdrawn);
        _socket.Dispose();
    }
}
