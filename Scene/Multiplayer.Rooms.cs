using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Toy3D.Scenes;

public sealed partial class Multiplayer
{
    private readonly RoomHost? _room;
    public bool Relayed => _identity?.Relay != null || PartnerName != null;
    public static Multiplayer HostRoom(SceneWorld world, IPEndPoint relay, string invite) => new(world, relay, true, invite, true);
    public static Multiplayer JoinRoom(SceneWorld world, string invite) => new(world, null, false, invite, true);

    // A host keeps an outbound registration while its simulation continues. A successful match
    // hands that socket to the usual server-side TLS peer. Other players use fresh connections.
    private sealed class RoomHost : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly IPEndPoint _relay;
        private readonly byte[] _id;
        private Task<Socket>? _next;
        private long _retry;

        public RoomHost(SessionIdentity identity)
        {
            _relay = identity.Relay!;
            _id = identity.Room;
            _next = Register();
        }

        private Task<Socket> Register() => RoomRelay.Register(_relay, _id, true, _stop.Token);

        public Socket? Poll()
        {
            if (_next == null && Stopwatch.GetTimestamp() >= _retry) _next = Register();
            if (_next is not { IsCompleted: true } done) return null;
            _next = null;
            if (done.IsCompletedSuccessfully)
            {
                _next = Register();
                return done.Result;
            }
            _ = done.Exception;
            _retry = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
            return null;
        }

        public void Dispose()
        {
            _stop.Cancel();
            try { _next?.GetAwaiter().GetResult().Dispose(); }
            catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException) { }
            finally { _stop.Dispose(); }
        }
    }
}
