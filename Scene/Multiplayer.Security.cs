using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using Toy3D.Assets;

namespace Toy3D.Scenes;

public sealed partial class Multiplayer
{
    // The invitation contains a public certificate and a bearer ticket, never the hosting key.
    internal sealed class SessionIdentity : IDisposable
    {
        private const string Name = "session.toy3d.invalid";
        internal const SslProtocols Protocols = SslProtocols.Tls12 | SslProtocols.Tls13;
        private sealed record Invitation(int Version, byte[] Certificate, byte[] Ticket,
            [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Relay = null);
        public IPEndPoint? Relay { get; private init; }
        public byte[] Room => SHA256.HashData(_certificate.RawDataMemory.Span);
        private readonly X509Certificate2 _certificate;
        private readonly byte[] _ticket;
        private readonly SslStreamCertificateContext? _context;

        private SessionIdentity(X509Certificate2 certificate, byte[] ticket, bool host)
        {
            _certificate = certificate;
            _ticket = ticket;
            if (host) _context = SslStreamCertificateContext.Create(certificate, null, offline: true);
        }

        internal static X509Certificate2 CreateCertificate()
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest($"CN={Name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName(Name);
            request.CertificateExtensions.Add(names.Build());
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection
            {
                new("1.3.6.1.5.5.7.3.1"),
            }, true));
            var now = DateTimeOffset.UtcNow;
            var cert = request.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(24));
            if (!OperatingSystem.IsWindows()) return cert;
            // Windows Schannel needs a key container. Import into a temporary user container,
            // without PersistKeySet and without changing any machine or user trust store.
            using (cert)
            {
                byte[] pkcs12 = cert.Export(X509ContentType.Pkcs12);
                try { return X509CertificateLoader.LoadPkcs12(pkcs12, null, X509KeyStorageFlags.UserKeySet); }
                finally { CryptographicOperations.ZeroMemory(pkcs12); }
            }
        }

        public static SessionIdentity Open(string path, bool host, bool room = false, IPEndPoint? relay = null)
        {
            if (!path.EndsWith(".toyinvite", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("An invitation file must end in .toyinvite.");
            if (host)
            {
                if (room && !ValidRelay(relay)) throw new ArgumentException("Choose a reachable game relay IP:port.");
                var certificate = CreateCertificate();
                byte[] ticket = RandomNumberGenerator.GetBytes(32);
                try
                {
                    var identity = new SessionIdentity(certificate, ticket, true) { Relay = relay };
                    using var output = CreatePrivateFile(path);
                    JsonSerializer.Serialize(output, new Invitation(room ? 2 : 1, certificate.RawData, ticket, relay?.ToString()));
                    return identity;
                }
                catch
                {
                    CryptographicOperations.ZeroMemory(ticket);
                    certificate.Dispose();
                    throw;
                }
            }
            var bytes = ProjectPaths.ReadBytes(path, 8192);
            try
            {
                var data = JsonSerializer.Deserialize<Invitation>(bytes, ProjectPaths.Json);
                if (data is not { Ticket.Length: 32, Certificate.Length: > 0 and <= 4096 } ||
                    data.Version != (room ? 2 : 1) || !room && data.Relay != null)
                    throw new InvalidDataException("Invalid invitation or incorrect connection mode.");
                if (room && (data.Relay == null || !IPEndPoint.TryParse(data.Relay, out relay) ||
                    !ValidRelay(relay) || data.Relay != relay.ToString()))
                    throw new InvalidDataException("Invalid game relay address.");
                var certificate = X509CertificateLoader.LoadCertificate(data.Certificate);
                if (certificate.NotAfter.ToUniversalTime() < DateTime.UtcNow || certificate.NotBefore.ToUniversalTime() > DateTime.UtcNow)
                {
                    certificate.Dispose();
                    throw new InvalidDataException("Invitation is outside its validity period.");
                }
                return new(certificate, data.Ticket, false) { Relay = relay };
            }
            catch (Exception ex) when (ex is JsonException or CryptographicException)
            {
                throw new InvalidDataException("Invalid invitation.");
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }

        internal static bool ValidRelay(IPEndPoint? endpoint)
        {
            if (endpoint == null || endpoint.Port == 0) return false;
            var ip = endpoint.Address;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            return ip.AddressFamily == AddressFamily.InterNetwork ? ip.GetAddressBytes()[0] is > 0 and < 224 :
                !ip.Equals(IPAddress.IPv6Any) && !ip.IsIPv6Multicast;
        }

        internal static FileStream CreatePrivateFile(string path)
        {
            if (!OperatingSystem.IsWindows()) return new(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
            using var current = WindowsIdentity.GetCurrent();
            var owner = current.User ?? throw new IOException("Cannot identify the user for a private file.");
            var access = new FileSecurity();
            access.SetAccessRuleProtection(true, false);
            access.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl, AccessControlType.Allow));
            return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096, FileOptions.None, access);
        }

        internal static SslClientAuthenticationOptions ClientOptions(X509Certificate2 certificate) => new SslClientAuthenticationOptions
        {
            TargetHost = Name, EnabledSslProtocols = Protocols, AllowTlsResume = false, AllowRenegotiation = false,
            CertificateChainPolicy = new X509ChainPolicy
            {
                TrustMode = X509ChainTrustMode.CustomRootTrust,
                CustomTrustStore = { certificate },
                RevocationMode = X509RevocationMode.NoCheck, DisableCertificateDownloads = true,
                ApplicationPolicy = { new("1.3.6.1.5.5.7.3.1") },
            },
            RemoteCertificateValidationCallback = (_, peer, _, errors) => errors == SslPolicyErrors.None &&
                peer is X509Certificate2 cert && cert.RawDataMemory.Span.SequenceEqual(certificate.RawDataMemory.Span),
        };

        public async Task<bool> Authenticate(SslStream stream)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var token = timeout.Token;
            try
            {
                if (_context != null)
                {
                    await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificateContext = _context, EnabledSslProtocols = Protocols,
                        AllowRenegotiation = false, AllowTlsResume = false,
                    }, token).ConfigureAwait(false);
                    byte[] proof = new byte[32];
                    try
                    {
                        await stream.ReadExactlyAsync(proof, token).ConfigureAwait(false);
                        return CryptographicOperations.FixedTimeEquals(proof, _ticket);
                    }
                    finally { CryptographicOperations.ZeroMemory(proof); }
                }

                // Trust exactly this private session. Keep platform name, lifetime and usage checks.
                await stream.AuthenticateAsClientAsync(ClientOptions(_certificate), token).ConfigureAwait(false);
                await stream.WriteAsync(_ticket, token).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is IOException or AuthenticationException or OperationCanceledException or
                SocketException or ObjectDisposedException or CryptographicException)
            {
                return false;
            }
        }

        public void Dispose()
        {
            CryptographicOperations.ZeroMemory(_ticket);
            _certificate.Dispose();
        }
    }

    /// <summary>One read and one write may be in flight. A TLS record can span multiple game packets.</summary>
    private sealed class SecureLink : IDisposable
    {
        private readonly SslStream _stream;
        private readonly Task<bool> _handshake;
        private Task<int>? _read;
        private Task? _write;
        public bool Active => _handshake.IsCompletedSuccessfully && _handshake.Result;
        public bool Rejected => _handshake.IsCompleted && !Active;

        public SecureLink(SslStream authenticated)
        {
            _stream = authenticated;
            _handshake = Task.FromResult(true);
        }

        public SecureLink(Socket socket, SessionIdentity identity)
        {
            _stream = new SslStream(new NetworkStream(socket, ownsSocket: true));
            _handshake = identity.Authenticate(_stream);
        }

        public int? Read(Memory<byte> memory)
        {
            _read ??= _stream.ReadAsync(memory).AsTask();
            if (!_read.IsCompleted) return null;
            int count = _read.IsCompletedSuccessfully ? _read.Result : 0;
            _ = _read.Exception;
            _read = null;
            return count;
        }

        public int Write(ReadOnlyMemory<byte> memory)
        {
            _write ??= _stream.WriteAsync(memory).AsTask();
            if (!_write.IsCompleted) return -1;
            int count = _write.IsCompletedSuccessfully ? memory.Length : 0;
            _ = _write.Exception;
            _write = null;
            return count;
        }

        public void Dispose()
        {
            _stream.Dispose();
            Observe(_handshake);
            if (_read != null) Observe(_read);
            if (_write != null) Observe(_write);

            static void Observe(Task operation)
            {
                if (operation.IsCompleted) _ = operation.Exception;
                else _ = operation.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
    }
}
