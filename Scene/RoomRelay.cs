using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Toy3D.Scenes;

/// <summary>Matches outbound game connections by room. No game credentials or destination addresses are accepted.</summary>
public sealed class RoomRelay : IDisposable
{
    private const int Capacity = 128;
    private const int HeaderSize = 5 + 32;
    private static ReadOnlySpan<byte> Version => "T3R1"u8;
    private static readonly byte[] Ready = [1];
    private readonly CancellationTokenSource _stop = new();
    private readonly TcpListener _listener;
    private readonly Task _loop;
    private readonly List<Request> _waiting = [];
    private long _matches;
    private int _connected;
    private bool _disposed;

    private sealed record Request(string Room, bool Host, Socket Socket, NetworkStream Stream)
    {
        public readonly TaskCompletionSource<NetworkStream> Partner = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public IPEndPoint Endpoint => (IPEndPoint)_listener.LocalEndpoint;
    public int Waiting { get { lock (_waiting) return _waiting.Count; } }
    public int Connections => Volatile.Read(ref _connected);
    public long Matches => Interlocked.Read(ref _matches);
    public Task Completion => _loop;

    public RoomRelay(IPEndPoint endpoint)
    {
        _listener = new(endpoint);
        _listener.Start(32);
        _loop = Accept(_stop.Token);
    }

    private async Task Accept(CancellationToken stop)
    {
        var active = new List<Task>(Capacity);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(stop).ConfigureAwait(false);
                active.RemoveAll(static t => t.IsCompletedSuccessfully);
                if (active.Count >= Capacity) { client.Dispose(); continue; }
                active.Add(Handle(client, stop));
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            _listener.Stop();
            _stop.Cancel();
            await Task.WhenAll(active).ConfigureAwait(false);
        }
    }

    private async Task Handle(TcpClient client, CancellationToken stop)
    {
        Interlocked.Increment(ref _connected);
        using (client)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop))
        try
        {
            client.NoDelay = true;
            var stream = client.GetStream();
            timeout.CancelAfter(5000);
            var header = new byte[HeaderSize];
            await stream.ReadExactlyAsync(header, timeout.Token).ConfigureAwait(false);
            if (!header.AsSpan(0, 4).SequenceEqual(Version) || header[4] > 1 ||
                !header.AsSpan(5).ContainsAnyExcept((byte)0)) return;
            var request = new Request(Convert.ToHexString(header.AsSpan(5)), header[4] == 1, client.Client, stream);
            timeout.CancelAfter(Timeout.Infinite);
            var source = await Match(request, stop).ConfigureAwait(false);
            if (source == null) return;

            // Each handler is the sole writer to its own socket, including the ready byte.
            timeout.CancelAfter(5000);
            await stream.WriteAsync(Ready, timeout.Token).ConfigureAwait(false);
            await RelayRecords(source, stream, timeout).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
        finally { Interlocked.Decrement(ref _connected); }
    }

    private async Task<NetworkStream?> Match(Request request, CancellationToken stop)
    {
        lock (_waiting)
        {
            int same = 0;
            foreach (var other in _waiting)
            {
                if (other.Room != request.Room || other.Socket.Poll(0, SelectMode.SelectRead)) continue;
                if (other.Host == request.Host) { same++; continue; }
                _waiting.Remove(other);
                Interlocked.Increment(ref _matches);
                other.Partner.SetResult(request.Stream);
                return other.Stream;
            }
            if (same >= (request.Host ? 1 : 8)) return null;
            _waiting.Add(request);
        }
        try
        {
            long start = Stopwatch.GetTimestamp();
            while (true)
            {
                var matched = request.Partner.Task;
                await Task.WhenAny(matched, Task.Delay(250, stop)).ConfigureAwait(false);
                lock (_waiting)
                {
                    if (matched.IsCompletedSuccessfully) return matched.Result;
                    if (stop.IsCancellationRequested || Stopwatch.GetElapsedTime(start).TotalSeconds >= (request.Host ? 60 : 5) ||
                        request.Socket.Poll(0, SelectMode.SelectRead))
                    {
                        _waiting.Remove(request);
                        return null;
                    }
                }
            }
        }
        finally { lock (_waiting) _waiting.Remove(request); }
    }

    private static async Task RelayRecords(NetworkStream source, NetworkStream destination, CancellationTokenSource timeout)
    {
        // TLS record envelope only. The game peers authenticate the session and decrypt the payload.
        byte[] buffer = new byte[5 + 18432];
        bool first = true;
        while (true)
        {
            timeout.CancelAfter(15000);
            await source.ReadExactlyAsync(buffer.AsMemory(0, 5), timeout.Token).ConfigureAwait(false);
            int size = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(3));
            if (first && buffer[0] != 22 || buffer[0] is < 20 or > 23 || buffer[1] != 3 ||
                buffer[2] > 3 || size > buffer.Length - 5) return;
            first = false;
            await source.ReadExactlyAsync(buffer.AsMemory(5, size), timeout.Token).ConfigureAwait(false);
            await destination.WriteAsync(buffer.AsMemory(0, size + 5), timeout.Token).ConfigureAwait(false);
        }
    }

    internal static async Task<Socket> Register(IPEndPoint endpoint, byte[] room, bool host, CancellationToken stop)
    {
        var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        try
        {
            timeout.CancelAfter(5000);
            await socket.ConnectAsync(endpoint, timeout.Token).ConfigureAwait(false);
            using var stream = new NetworkStream(socket, ownsSocket: false);
            var header = new byte[HeaderSize];
            Version.CopyTo(header);
            header[4] = host ? (byte)1 : (byte)0;
            room.CopyTo(header, 5);
            await stream.WriteAsync(header, timeout.Token).ConfigureAwait(false);
            timeout.CancelAfter(host ? 65000 : 6000);
            await stream.ReadExactlyAsync(header.AsMemory(0, 1), timeout.Token).ConfigureAwait(false);
            if (header[0] != Ready[0]) throw new IOException("Unexpected game relay response.");
            return socket;
        }
        catch { socket.Dispose(); throw; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        try { _loop.GetAwaiter().GetResult(); }
        finally { _stop.Dispose(); }
    }
}
