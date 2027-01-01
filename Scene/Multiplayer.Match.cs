using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Toy3D.Assets;

namespace Toy3D.Scenes;

public sealed partial class Multiplayer
{
    private bool _queueHost;
    public string? AccountName { get; private set; }
    public string? PartnerName { get; private set; }
    public bool MatchEnded { get; private set; }

    /// <summary>Call before starting the simulation. Keep the world unchanged while waiting in the queue.</summary>
    public static async Task<Multiplayer> QueueAsync(SceneWorld world, string lobby, string account,
        string playlist = "default", AssetManager? assets = null, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (!MatchAccount.ValidName(playlist)) throw new ArgumentException("Invalid playlist. Use 3-24 ASCII letters, digits or underscores.");
        if (!lobby.EndsWith(".toylobby", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Expected .toylobby.");
        var game = new Multiplayer(world);
        var header = new byte[MatchLobby.RequestSize];
        MatchLobby.Protocol.CopyTo(header);
        game.Schema(assets, out _).CopyTo(header, 4);
        Encoding.ASCII.GetBytes(playlist, header.AsSpan(36));
        MatchLobby.DirectoryEntry? entry;
        try { entry = JsonSerializer.Deserialize<MatchLobby.DirectoryEntry>(ProjectPaths.ReadBytes(lobby, 8192), ProjectPaths.Json); }
        catch (JsonException) { throw new InvalidDataException("Malformed lobby file."); }
        if (entry is not { Version: 1, Certificate.Length: > 0 and <= 4096 } ||
            !IPEndPoint.TryParse(entry.Address, out var endpoint) || !SessionIdentity.ValidRelay(endpoint) ||
            endpoint.ToString() != entry.Address) throw new InvalidDataException("Invalid lobby endpoint or certificate.");

        using var certificate = X509CertificateLoader.LoadCertificate(entry.Certificate);
        using var client = MatchAccount.Open(account);
        var options = SessionIdentity.ClientOptions(certificate);
        options.ClientCertificateContext = SslStreamCertificateContext.Create(client, null, offline: true);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        SslStream? stream = null;
        try
        {
            timeout.CancelAfter(5000);
            await socket.ConnectAsync(endpoint, timeout.Token).ConfigureAwait(false);
            stream = new SslStream(new NetworkStream(socket, ownsSocket: true));
            await stream.AuthenticateAsClientAsync(options, timeout.Token).ConfigureAwait(false);
            if (!stream.IsMutuallyAuthenticated) throw new AuthenticationException("Lobby did not authenticate the account.");
            await stream.WriteAsync(header, timeout.Token).ConfigureAwait(false);
            timeout.CancelAfter(65000);
            byte[] reply = new byte[MatchLobby.ReplySize];
            try { await stream.ReadExactlyAsync(reply, timeout.Token).ConfigureAwait(false); }
            catch (EndOfStreamException) { throw new IOException("Queue expired or lobby disconnected."); }
            if (reply[0] == 0) throw new UnauthorizedAccessException("Account already online, registered to another player or lobby full.");
            string partner = Encoding.Latin1.GetString(reply.AsSpan(1).TrimEnd((byte)0));
            if (reply[0] is not (1 or 2) || !MatchAccount.ValidName(partner))
                throw new InvalidDataException("Invalid match response.");
            game.AccountName = client.Subject[3..];
            game.PartnerName = partner;
            game._queueHost = reply[0] == 1;
            game.Endpoint = endpoint;
            game._peers.Add(game.Server
                ? new(game, socket, CommandSize, game._snapshotSize + MaxSpawnBytes, null, stream)
                : new(game, socket, game._snapshotSize, CommandSize, null, stream));
            return game;
        }
        catch
        {
            stream?.Dispose();
            socket.Dispose();
            throw;
        }
    }
}
