using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Toy3D.Assets;
using Identity = Toy3D.Scenes.Multiplayer.SessionIdentity;

namespace Toy3D.Scenes;

/// <summary>A self-hosted two-player queue. This server terminates both TLS connections.</summary>
public sealed class MatchLobby : IDisposable
{
    private const int Capacity = 128, MaxAccounts = 10000;
    internal const int RequestSize = 36 + 24, ReplySize = 1 + 24;
    internal static ReadOnlySpan<byte> Protocol => "T3Q1"u8;
    internal sealed record DirectoryEntry(int Version, string Address, byte[] Certificate);

    private sealed record Participant(string Name, string Queue, Socket Socket, SslStream Stream)
    {
        public readonly TaskCompletionSource<Participant> Partner = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Host;
    }

    private readonly string _directory;
    private readonly HashSet<string> _online = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Participant> _waiting = [];
    private readonly CancellationTokenSource _shutdown = new();
    private readonly TcpListener _listener;
    private readonly X509Certificate2 _certificate;
    private readonly SslStreamCertificateContext _context;
    private long _matches;
    private int _profiles;
    private bool _disposed;

    public IPEndPoint Endpoint => (IPEndPoint)_listener.LocalEndpoint;
    public int Waiting { get { lock (_waiting) return _waiting.Count; } }
    public int Online { get { lock (_waiting) return _online.Count; } }
    public long Matches => Interlocked.Read(ref _matches);
    public Task Completion { get; }

    public MatchLobby(IPEndPoint endpoint, string lobby, string accounts)
    {
        if (!Identity.ValidRelay(new(endpoint.Address, 1))) throw new ArgumentException("Choose a reachable IP address.");
        if (!lobby.EndsWith(".toylobby", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Expected .toylobby.");
        _directory = Directory.CreateDirectory(accounts).FullName;
        _profiles = Directory.EnumerateFiles(_directory, "*.toyprofile").Take(MaxAccounts).Count();
        _listener = new(endpoint);
        _certificate = Identity.CreateCertificate();
        try
        {
            _context = SslStreamCertificateContext.Create(_certificate, null, offline: true);
            _listener.Start(32);
            using (var output = Identity.CreatePrivateFile(lobby))
                JsonSerializer.Serialize(output, new DirectoryEntry(1, Endpoint.ToString(), _certificate.RawData));
            Completion = Listen(_shutdown.Token);
        }
        catch { _listener.Stop(); _certificate.Dispose(); _shutdown.Dispose(); throw; }
    }

    private async Task Listen(CancellationToken stop)
    {
        var active = new List<Task>(Capacity);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var connection = await _listener.AcceptTcpClientAsync(stop).ConfigureAwait(false);
                active.RemoveAll(static task => task.IsCompletedSuccessfully);
                if (active.Count >= Capacity) { connection.Dispose(); continue; }
                active.Add(Serve(connection, stop));
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            _listener.Stop();
            _shutdown.Cancel();
            await Task.WhenAll(active).ConfigureAwait(false);
        }
    }

    private bool Login(string name, X509Certificate2 client)
    {
        string path = Path.Combine(_directory, "Player-" + name.ToUpperInvariant() + ".toyprofile");
        byte[] id = client.GetCertHash(HashAlgorithmName.SHA256);
        lock (_waiting)
        {
            if (_online.Contains(name)) return false;
            if (File.Exists(path))
            {
                if (!id.AsSpan().SequenceEqual(ProjectPaths.ReadBytes(path, 32))) return false;
            }
            else
            {
                if (_profiles >= MaxAccounts) return false;
                using var output = Identity.CreatePrivateFile(path);
                output.Write(id);
                ++_profiles;
            }
            return _online.Add(name);
        }
    }

    private async Task Serve(TcpClient connection, CancellationToken stop)
    {
        Participant? player = null;
        using (connection)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop))
        try
        {
            connection.NoDelay = true;
            using var stream = new SslStream(connection.GetStream());
            timeout.CancelAfter(5000);
            await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificateContext = _context, EnabledSslProtocols = Identity.Protocols,
                AllowTlsResume = false, AllowRenegotiation = false, ClientCertificateRequired = true,
                RemoteCertificateValidationCallback = MatchAccount.Accept,
                CertificateChainPolicy = new X509ChainPolicy
                {
                    RevocationMode = X509RevocationMode.NoCheck, DisableCertificateDownloads = true,
                    ApplicationPolicy = { new("1.3.6.1.5.5.7.3.2") },
                },
            }, timeout.Token).ConfigureAwait(false);
            if (!stream.IsMutuallyAuthenticated || stream.RemoteCertificate is not X509Certificate2 cert) return;
            string name = cert.Subject[3..];
            byte[] header = new byte[RequestSize];
            await stream.ReadExactlyAsync(header, timeout.Token).ConfigureAwait(false);
            if (!Protocol.SequenceEqual(header.AsSpan(0, 4)) ||
                !MatchAccount.ValidName(Encoding.Latin1.GetString(header.AsSpan(36).TrimEnd((byte)0)))) return;
            byte[] reply = new byte[ReplySize];
            if (!Login(name, cert))
            {
                await stream.WriteAsync(reply, timeout.Token).ConfigureAwait(false);
                return;
            }
            player = new Participant(name, Convert.ToHexString(header.AsSpan(4)), connection.Client, stream);
            timeout.CancelAfter(Timeout.Infinite);
            var partner = await Match(player, stop).ConfigureAwait(false);
            if (partner == null) return;

            // One writer per stream. Game packets follow our response even if the partner starts sending immediately.
            timeout.CancelAfter(5000);
            reply[0] = player.Host ? (byte)1 : (byte)2;
            Encoding.ASCII.GetBytes(partner.Name, reply.AsSpan(1));
            await stream.WriteAsync(reply, timeout.Token).ConfigureAwait(false);
            await Forward(partner.Stream, stream, timeout).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException or
            OperationCanceledException or ObjectDisposedException or CryptographicException or UnauthorizedAccessException or InvalidDataException) { }
        finally
        {
            if (player != null)
                lock (_waiting)
                {
                    _waiting.Remove(player);
                    _online.Remove(player.Name);
                }
        }
    }

    private async Task<Participant?> Match(Participant player, CancellationToken stop)
    {
        lock (_waiting)
        {
            var first = _waiting.Find(p => p.Queue == player.Queue && !p.Socket.Poll(0, SelectMode.SelectRead));
            if (first != null)
            {
                _waiting.Remove(first);
                first.Host = true;
                Interlocked.Increment(ref _matches);
                first.Partner.SetResult(player);
                return first;
            }
            _waiting.Add(player);
        }
        long start = Stopwatch.GetTimestamp();
        while (true)
        {
            var matched = player.Partner.Task;
            await Task.WhenAny(matched, Task.Delay(200, stop)).ConfigureAwait(false);
            lock (_waiting)
            {
                if (matched.IsCompletedSuccessfully) return matched.Result;
                if (stop.IsCancellationRequested || Stopwatch.GetElapsedTime(start).TotalSeconds >= 60 ||
                    player.Socket.Poll(0, SelectMode.SelectRead))
                {
                    _waiting.Remove(player);
                    return null;
                }
            }
        }
    }

    private static async Task Forward(SslStream source, SslStream destination, CancellationTokenSource timeout)
    {
        byte[] buffer = new byte[16384];
        long start = Stopwatch.GetTimestamp();
        int bytes = 0;
        while (true)
        {
            timeout.CancelAfter(15000);
            int count = await source.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
            if (count == 0) return;
            if (Stopwatch.GetElapsedTime(start).TotalSeconds >= 1) { bytes = 0; start = Stopwatch.GetTimestamp(); }
            if ((bytes += count) > 2 * 1024 * 1024) return;
            await destination.WriteAsync(buffer.AsMemory(0, count), timeout.Token).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _shutdown.Cancel();
        try { Completion.GetAwaiter().GetResult(); }
        finally { _certificate.Dispose(); _shutdown.Dispose(); }
    }
}
