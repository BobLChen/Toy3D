using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Numerics;
using System.Security.Cryptography;
using Toy3D.Core.Geometry;
using Toy3D.Core.Reflection;

namespace Toy3D.Scenes;

/// <summary>Replicate the object's local transform. Positive slots grant movement input to one remote player each.</summary>
[EngineType("NetworkTransform")]
public sealed class NetworkTransform : Component
{
    [EngineProperty(Minimum = 0, Maximum = 32)] public int PlayerSlot { get; set; }
    [EngineProperty(Minimum = 0, Maximum = 1, Step = 0.01)] public float SmoothingSeconds { get; set; } = 0.08f;
    [EngineProperty] public bool PredictMovement { get; set; } = true;
    public uint SpawnId { get; internal set; }
    internal Transform3 Target;
    internal bool TargetActive;
    internal ushort Collector;
}

/// <summary>Lifetime application traffic in bytes, including message headers and partial
/// transfers. Socket and TLS overhead are excluded. Pending writes count connections.</summary>
public readonly record struct NetworkStatistics(bool Server, bool Secure, int Connections, int Spawned,
    long SentBytes, long ReceivedBytes, long PacketBufferBytes, int PendingWrites, long Snapshots,
    long EncodedSnapshots, long DeferredSnapshots, int PendingCommands, long ReplayedCommands);

/// <summary>LAN, invited or matched session. Server simulates, clients submit bounded controls only.</summary>
public sealed partial class Multiplayer : IDisposable
{
    // Commands have a fixed size. Snapshots carry a bounded list after the fixed scene state.
    // Never queue more than one pending write per peer.
    private sealed class Peer(Multiplayer session, Socket socket, int input, int output,
        SessionIdentity? identity, SslStream? match = null) : IDisposable
    {
        private readonly SecureLink? _secure = match != null ? new(match) : identity == null ? null : new(socket, identity);
        public bool Authenticated => _secure?.Active != false;
        private byte[] _receive = new byte[input];
        private byte[] _send = output == CommandSize ? new byte[CommandSize] : [];
        private readonly int _minimum = input, _capacity = output;
        private int _read, _expected = input;
        private long _last = Stopwatch.GetTimestamp();
        private ReadOnlyMemory<byte> _pending;
        public int Slot;
        public ulong Command;
        public long Origin;
        public Vector2 Movement;
        public bool Jump, Sprint;
        public bool Ready;
        public bool First = true;
        public bool Dead;
        public Span<byte> CommandPacket => _send;
        public int BufferBytes => _receive.Length + _send.Length;
        public bool Pending => !_pending.IsEmpty && !Dead;

        public bool CanWrite
        {
            get { Flush(); return _pending.IsEmpty && !Dead; }
        }

        public void SendCommand()
        {
            _pending = _send;
            Flush();
        }

        public void SendSnapshot(ReadOnlyMemory<byte> packet)
        {
            // A socket borrows the broadcast only during Send. TLS may retain the
            // original memory asynchronously, so give it a private copy up front.
            _pending = _secure == null ? packet : Preserve(packet);
            Flush();
            if (_secure == null && !_pending.IsEmpty)
                _pending = Dead ? default : Preserve(_pending);
        }

        private ReadOnlyMemory<byte> Preserve(ReadOnlyMemory<byte> data)
        {
            if (_send.Length == 0) _send = new byte[_capacity];
            data.Span.CopyTo(_send);
            return _send.AsMemory(0, data.Length);
        }

        private void Flush()
        {
            if (_pending.IsEmpty || Dead) return;
            try
            {
                int n = _secure == null ? socket.Send(_pending.Span, SocketFlags.None) : _secure.Write(_pending);
                if (n < 0) return;
                if (n == 0) Dead = true;
                session._sentBytes += n;
                _pending = n == _pending.Length ? default : _pending[n..];
            }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.WouldBlock) { }
            catch (Exception e) when (e is SocketException or IOException) { Dead = true; }
        }

        public void Pump(Action<Peer, ReadOnlySpan<byte>> process)
        {
            if (Stopwatch.GetElapsedTime(_last).TotalSeconds > 10) Dead = true;
            if (!Authenticated) { Dead |= _secure!.Rejected; return; }
            Flush();
            try
            {
                for (int i = 0; !Dead && i < 16 && (_secure != null || socket.Poll(0, SelectMode.SelectRead)); i++)
                {
                    int? n = _secure == null ? socket.Receive(_receive.AsSpan(_read, _expected - _read), SocketFlags.None) :
                        _secure.Read(_receive.AsMemory(_read, _expected - _read));
                    if (n == null) break;
                    if (n == 0) { Dead = true; break; }
                    session._receivedBytes += n.Value;
                    _read += n.Value;
                    if (_read < _expected) break;
                    if (_minimum != CommandSize && _expected == _minimum)
                    {
                        int count = _receive[Header + 1];
                        if (count > MaxSpawned) { Dead = true; break; }
                        _expected += count * SpawnStride;
                        if (_expected > _receive.Length) Array.Resize(ref _receive, _minimum + MaxSpawnBytes);
                        if (_read < _expected) continue;
                    }
                    _last = Stopwatch.GetTimestamp();
                    process(this, _receive.AsSpan(0, _expected));
                    _read = 0;
                    _expected = _minimum;
                }
            }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.WouldBlock) { }
            catch (Exception e) when (e is SocketException or IOException) { Dead = true; }
        }

        public void Dispose()
        {
            socket.Dispose();
            _secure?.Dispose();
        }
    }

    private const int Header = 32, CommandSize = Header + 17, SnapshotHeader = Header + 14, Stride = 43;
    private readonly SceneWorld _world;
    private readonly NetworkTransform[] _items;
    private readonly Dictionary<GameObject, ushort> _ids = [];
    private readonly byte[] _layout;
    private byte[] _schema = [];
    private readonly List<Peer> _peers = [];
    private readonly Dictionary<int, CharacterMotor> _controls = [];
    private readonly Action<Peer, ReadOnlySpan<byte>> _process;
    private readonly int _snapshotSize;
    private byte[] _broadcast = [];
    private long _sentBytes, _receivedBytes;
    private readonly Socket? _listener;
    private readonly SessionIdentity? _identity;
    public bool Secure => _identity != null || PartnerName != null;
    private double _next;
    private bool _disposed;
    public bool Server => _listener != null || _room != null || _queueHost || _simulation;
    public int LocalSlot { get; private set; }
    public int Connections => _peers.Count(p => p.Ready && !p.Dead);
    public IPEndPoint Endpoint { get; private set; } = null!;
    /// <summary>Packets submitted to individual peers on the server, or applied on a client.</summary>
    public long Snapshots { get; private set; }
    /// <summary>World payloads encoded on the server, once per update with writable recipients.</summary>
    public long EncodedSnapshots { get; private set; }

    /// <summary>Managed packet capacity in bytes, excluding sockets, TLS and simulation state.</summary>
    public long PacketBufferBytes => Statistics.PacketBufferBytes;

    /// <summary>Sample on the simulation thread. No peer identifiers or invitation data are included.</summary>
    public NetworkStatistics Statistics
    {
        get
        {
            long bytes = _broadcast.Length;
            int connected = 0, pending = 0;
            foreach (var peer in _peers)
            {
                bytes += peer.BufferBytes;
                if (peer.Ready && !peer.Dead) connected++;
                if (peer.Pending) pending++;
            }
            return new(Server, Secure, connected, SpawnedCount, _sentBytes, _receivedBytes, bytes, pending,
                Snapshots, EncodedSnapshots, DeferredSnapshots, PendingCommands, ReplayedCommands);
        }
    }

    public static Multiplayer Host(SceneWorld world, IPEndPoint endpoint) => Host(world, endpoint, null);
    public static Multiplayer Connect(SceneWorld world, IPEndPoint endpoint) => Connect(world, endpoint, null);
    public static Multiplayer Host(SceneWorld world, IPEndPoint endpoint, string? invite) => new(world, endpoint, true, invite);
    public static Multiplayer Connect(SceneWorld world, IPEndPoint endpoint, string? invite) => new(world, endpoint, false, invite);

    private Multiplayer(SceneWorld world)
    {
        _world = world;
        _items = world.Nodes.Select(n => n.Get<NetworkTransform>()).OfType<NetworkTransform>()
            .Where(n => n.Enabled).OrderBy(n => n.Id).ToArray();
        if (_items.Length is 0 or > 1024) throw new InvalidDataException("Expected 1–1024 network transforms.");
        _snapshotSize = SnapshotHeader + Stride * _items.Length;
        using var layout = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        layout.AppendData("Toy3D/4"u8);
        layout.AppendData(world.Settings.Id.ToByteArray());
        foreach (var item in _items)
        {
            if (item.PlayerSlot is < 0 or > 32 || !(item.SmoothingSeconds is >= 0 and <= 1))
                throw new InvalidDataException("Invalid network transform.");
            if (item.PlayerSlot > 0 && (item.Node.Get<CharacterMotor>() is not { } motor || !_controls.TryAdd(item.PlayerSlot, motor)))
                throw new InvalidDataException("Player slots must have distinct character motors.");
            layout.AppendData(item.Id.ToByteArray());
            layout.AppendData([(byte)item.PlayerSlot, (byte)(item.Node.Get<Collectible>() != null ? 1 : 0)]);
            _ids.Add(item.Node, (ushort)(_ids.Count + 1));
        }
        if (_controls.Count == 0) throw new InvalidDataException("Assign at least one remote player slot.");
        _layout = layout.GetHashAndReset();
        _process = (peer, data) =>
        {
            if (Server) ReceiveCommand(peer, data);
            else ReceiveSnapshot(peer, data);
        };
    }

    private Multiplayer(SceneWorld world, IPEndPoint? endpoint, bool host, string? invite, bool room = false) : this(world)
    {
        Socket? socket = null;
        try
        {
            if (room)
            {
                ArgumentNullException.ThrowIfNull(invite);
                _identity = SessionIdentity.Open(invite, host, true, endpoint);
                Endpoint = _identity.Relay!;
                if (host) _room = new(_identity);
                else
                {
                    try { socket = RoomRelay.Register(Endpoint, _identity.Room, false, default).GetAwaiter().GetResult(); }
                    catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
                    {
                        throw new IOException("Could not reach a host. Check the relay and room invitation.", ex);
                    }
                    _peers.Add(new(this, socket, _snapshotSize, CommandSize, _identity));
                }
                return;
            }
            ArgumentNullException.ThrowIfNull(endpoint);
            socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            if (host)
            {
                socket.Bind(endpoint);
                socket.Listen(16);
                socket.Blocking = false;
                _listener = socket;
                Endpoint = (IPEndPoint)socket.LocalEndPoint!;
                if (invite != null) _identity = SessionIdentity.Open(invite, true);
            }
            else
            {
                if (invite != null) _identity = SessionIdentity.Open(invite, false);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                socket.ConnectAsync(endpoint, timeout.Token).AsTask().GetAwaiter().GetResult();
                socket.Blocking = Secure;
                _peers.Add(new(this, socket, _snapshotSize, CommandSize, _identity));
                Endpoint = endpoint;
            }
        }
        catch { socket?.Dispose(); _identity?.Dispose(); throw; }
    }

    private int FreeSlot() => _controls.Keys.Order().FirstOrDefault(id => !_peers.Exists(p => p.Slot == id));

    internal void BeforeStep()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_simulation) return;
        if (Server)
        {
            for (int i = 0; i < 4; i++)
            {
                var socket = _listener?.Poll(0, SelectMode.SelectRead) == true ? _listener.Accept() : _room?.Poll();
                if (socket == null) break;
                int slot = Secure ? 0 : FreeSlot();
                if (Secure ? _peers.Count(p => p.Slot == 0) >= 8 : slot == 0) { socket.Dispose(); continue; }
                try
                {
                    socket.NoDelay = true;
                    socket.Blocking = Secure;
                    _peers.Add(new(this, socket, CommandSize, _snapshotSize + MaxSpawnBytes, _identity) { Slot = slot });
                }
                catch (Exception ex) when (ex is IOException or SocketException) { socket.Dispose(); }
            }
            foreach (var motor in _controls.Values) motor.RemoteInput = (default, false, false);
        }
        for (int i = _peers.Count - 1; i >= 0; i--)
        {
            var peer = _peers[i];
            peer.Pump(_process);
            if (peer.Dead)
            {
                _peers.RemoveAt(i);
                peer.Dispose();
                if (PartnerName != null) { MatchEnded = true; return; }
                if (!Server) throw new IOException(Secure ? "Secure connection closed. Check the invitation, scene and available slots." :
                    "Server disconnected, timed out or uses a different scene.");
                continue;
            }
            if (!peer.Authenticated || Server && peer.Slot == 0) continue;
            if (Server)
            {
                _controls[peer.Slot].RemoteInput = (peer.Movement, peer.Jump, peer.Sprint);
                peer.Jump = false;
            }
            else
            {
                var input = _world.Input;
                peer.Jump |= input.Pressed("Jump");
                if (!peer.CanWrite) continue;
                var packet = peer.CommandPacket;
                _schema.CopyTo(packet);
                Write(packet[Header..], input.Movement.X);
                Write(packet[(Header + 4)..], input.Movement.Y);
                bool sprint = input.Held("Sprint");
                BinaryPrimitives.WriteUInt64LittleEndian(packet[(Header + 8)..], ++_command);
                packet[^1] = (byte)((peer.Jump ? 1 : 0) | (sprint ? 2 : 0));
                Remember(new(_command, input.Movement, peer.Jump, sprint));
                peer.Jump = false;
                peer.SendCommand();
            }
        }
    }

    private void ReceiveCommand(Peer peer, ReadOnlySpan<byte> packet)
    {
        var input = new Vector2(Read(packet[Header..]), Read(packet[(Header + 4)..]));
        ulong command = BinaryPrimitives.ReadUInt64LittleEndian(packet[(Header + 8)..]);
        if (!_schema.AsSpan().SequenceEqual(packet[..Header]) || !(input.LengthSquared() <= 1.001f) || packet[^1] > 3 ||
            command == 0 || command != peer.Command + 1)
        {
            peer.Dead = true;
            return;
        }
        // Only the first valid command can claim a pending TLS connection's slot.
        if (peer.Slot == 0 && (peer.Slot = FreeSlot()) == 0) { peer.Dead = true; return; }
        peer.Ready = true;
        peer.Command = command;
        _record?.Invoke(peer, new(command, input, (packet[^1] & 1) != 0, (packet[^1] & 2) != 0));
        peer.Movement = input;
        peer.Jump |= (packet[^1] & 1) != 0;
        peer.Sprint = (packet[^1] & 2) != 0;
    }

    internal void Synchronize(double seconds, Multiplayer? source = null)
    {
        if (_simulation) return;
        if (Server)
        {
            if ((_next -= seconds) > 1e-9) return;
            _next += 1.0 / 20;
            source ??= this;
            source.Prune();
            int length = _snapshotSize + source._spawned.Count * SpawnStride;
            bool encoded = false;
            foreach (var peer in _peers)
            {
                if (!peer.Ready || !peer.CanWrite) continue;
                if (!encoded)
                {
                    if (_broadcast.Length < length)
                        _broadcast = new byte[length == _snapshotSize ? length : _snapshotSize + MaxSpawnBytes];
                    _schema.CopyTo(_broadcast.AsSpan());
                    _broadcast[Header + 1] = (byte)source._spawned.Count;
                    source.WriteSnapshot(_broadcast.AsSpan(SnapshotHeader, length - SnapshotHeader));
                    EncodedSnapshots++;
                    encoded = true;
                }
                _broadcast[Header] = (byte)peer.Slot;
                BinaryPrimitives.WriteUInt64LittleEndian(_broadcast.AsSpan(Header + 2), peer.Command);
                Write(_broadcast.AsSpan(Header + 10), source._controls[peer.Slot].VerticalSpeed);
                peer.SendSnapshot(_broadcast.AsMemory(0, length));
                Snapshots++;
            }
        }
        else if (Snapshots != 0)
        {
            var motor = _controls[LocalSlot];
            var local = motor.Node.Get<NetworkTransform>()!;
            bool predict = local.PredictMovement && motor.Enabled && motor.Node.ActiveInHierarchy;
            foreach (var item in _items)
                if (!predict || item != local) Smooth(item, seconds);
            foreach (var spawn in _spawned.Values) Smooth(spawn.Transform, seconds);
            _world.Physics.RefreshQueries(_world.Settings.Gravity);
            if (predict) Predict(motor, local, (float)seconds);
            else _reconcile = true;
        }
    }

    private void WriteSnapshot(Span<byte> data)
    {
        foreach (var item in _items)
        {
            if (!item.IsAlive) throw new InvalidOperationException("Fixed network objects must stay in the scene.");
            WriteTransform(data, item);
            data = data[Stride..];
        }
        WriteSpawns(data);
    }

    private static void Smooth(NetworkTransform item, double seconds)
    {
        var node = item.Node;
        var transform = node.Transform;
        var pose = transform.Local;
        var next = item.Target;
        var motor = node.Get<CharacterMotor>();
        // Check the live pose, not just packet arrival. Local edits and unfinished
        // smoothing must converge even on ticks between network updates.
        if (pose.Position == next.Position && pose.Scale == next.Scale &&
            (pose.Rotation == next.Rotation || pose.Rotation == -next.Rotation))
        {
            if (motor != null) motor.Velocity = Vector3.Zero;
            return;
        }
        var before = motor == null ? default : node.World.Translation;
        if (item.SmoothingSeconds <= 0)
        {
            // ReadTransform already checked and normalized the pose. Keep the nearest quaternion sign.
            transform.Position = next.Position;
            transform.Rotation = Quaternion.Dot(pose.Rotation, next.Rotation) < 0 ? -next.Rotation : next.Rotation;
            transform.Scale = next.Scale;
        }
        else
        {
            float t = 1 - MathF.Exp(-(float)seconds / item.SmoothingSeconds);
            transform.Local = new(Vector3.Lerp(pose.Position, next.Position, t),
                Quaternion.Slerp(pose.Rotation, next.Rotation, t), next.Scale);
        }
        if (motor != null) motor.Velocity = (node.World.Translation - before) / (float)seconds;
    }

    private void WriteTransform(Span<byte> data, NetworkTransform item)
    {
        var pose = item.Node.Transform.Local;
        Write(data, pose.Position.X); Write(data[4..], pose.Position.Y); Write(data[8..], pose.Position.Z);
        Write(data[12..], pose.Rotation.X); Write(data[16..], pose.Rotation.Y);
        Write(data[20..], pose.Rotation.Z); Write(data[24..], pose.Rotation.W);
        Write(data[28..], pose.Scale.X); Write(data[32..], pose.Scale.Y); Write(data[36..], pose.Scale.Z);
        data[40] = item.Node.Active ? (byte)1 : (byte)0;
        ushort collector = 0;
        if (!item.Node.Active && item.Node.Get<Collectible>()?.Collector is { } player)
            _ids.TryGetValue(player, out collector);
        BinaryPrimitives.WriteUInt16LittleEndian(data[41..], collector);
    }

    private readonly record struct State(Transform3 Pose, bool Active, ushort Collector);
    private State[]? _pendingStates;

    private static bool ValidPose(Vector3 position, Quaternion rotation, Vector3 scale) =>
        position.LengthSquared() <= 1e14f && rotation.LengthSquared() is > 0.9f and < 1.1f &&
        scale.LengthSquared() <= 1e12f && Math.Abs(scale.X * scale.Y * scale.Z) >= 1e-12f;

    private bool ReadTransform(ReadOnlySpan<byte> data, out State state)
    {
        var position = new Vector3(Read(data), Read(data[4..]), Read(data[8..]));
        var rotation = new Quaternion(Read(data[12..]), Read(data[16..]), Read(data[20..]), Read(data[24..]));
        var scale = new Vector3(Read(data[28..]), Read(data[32..]), Read(data[36..]));
        ushort collector = BinaryPrimitives.ReadUInt16LittleEndian(data[41..]);
        state = default;
        if (collector > _items.Length || data[40] > 1 || !ValidPose(position, rotation, scale)) return false;
        state = new(new(position, Quaternion.Normalize(rotation), scale), data[40] != 0, collector);
        return true;
    }

    private void Apply(NetworkTransform item, bool first)
    {
        if (first) item.Node.Transform.Local = item.Target;
        if (!first && item.Node.Active && !item.TargetActive && item.Collector != 0 &&
            item.Node.Get<Collectible>() != null && _items[item.Collector - 1].Node is { } collector &&
            collector.Get<CharacterMotor>() != null) Collectible.Feedback(collector);
        item.Node.Active = item.TargetActive;
    }

    private void ReceiveSnapshot(Peer peer, ReadOnlySpan<byte> packet)
    {
        if (!_schema.AsSpan().SequenceEqual(packet[..Header]) || !_controls.ContainsKey(packet[Header]))
        {
            peer.Dead = true;
            return;
        }
        ulong ack = BinaryPrimitives.ReadUInt64LittleEndian(packet[(Header + 2)..]);
        float speed = Read(packet[(Header + 10)..]);
        if (ack == 0 || ack < LastAcknowledged || ack > _command || !(Math.Abs(speed) <= 1e6f) ||
            !peer.First && LocalSlot != packet[Header]) { peer.Dead = true; return; }
        // Invalid or unavailable replica data must not change the targets used by prediction and smoothing.
        var data = packet[SnapshotHeader..];
        var states = _pendingStates ??= new State[_items.Length];
        for (int i = 0; i < states.Length; i++)
        {
            if (!ReadTransform(data, out states[i])) { peer.Dead = true; return; }
            data = data[Stride..];
        }
        switch (ReadSpawns(data))
        {
            case SpawnResult.Invalid: peer.Dead = true; return;
            case SpawnResult.Deferred: return;
        }
        _failedPrefab = null;
        ReplicaLoadError = null;
        for (int i = 0; i < states.Length; i++)
        {
            var item = _items[i];
            (item.Target, item.TargetActive, item.Collector) = states[i];
            Apply(item, peer.First);
        }
        LocalSlot = packet[Header];
        Acknowledge(ack, speed);
        peer.First = false;
        peer.Ready = true;
        Snapshots++;
    }

    private static void Write(Span<byte> bytes, float value) => BinaryPrimitives.WriteSingleLittleEndian(bytes, value);
    private static float Read(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadSingleLittleEndian(bytes);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var motor in _controls.Values) motor.RemoteInput = null;
        foreach (var peer in _peers) peer.Dispose();
        _peers.Clear();
        _pendingStates = null;
        _broadcast = [];
        _listener?.Dispose();
        _room?.Dispose();
        _identity?.Dispose();
        if (_world.Network == this) Stop();
    }
}
