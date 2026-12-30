using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Toy3D.Assets;

namespace Toy3D.Scenes;

/// <summary>A Windows user owns the client identity. A lobby binds each name to the first certificate it sees.</summary>
public static class MatchAccount
{
    private const string ClientAuth = "1.3.6.1.5.5.7.3.2";
    private static readonly byte[] Purpose = "Toy3D.MatchAccount.v1"u8.ToArray();
    internal static bool ValidName(string name) => name.Length is >= 3 and <= 24 &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static void CheckPath(string path)
    {
        if (!path.EndsWith(".toyaccount", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected a .toyaccount file.");
    }

    public static void Create(string name, string path)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Accounts require Windows DPAPI.");
        CheckPath(path);
        if (!ValidName(name)) throw new ArgumentException("Use 3-24 ASCII letters, digits or underscores.");
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new(ClientAuth) }, true));
        var now = DateTimeOffset.UtcNow;
        using var client = request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(3));
        byte[] data = client.Export(X509ContentType.Pkcs12);
        try
        {
            var encrypted = ProtectedData.Protect(data, Purpose, DataProtectionScope.CurrentUser);
            using var output = Multiplayer.SessionIdentity.CreatePrivateFile(path);
            output.Write(encrypted);
        }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    internal static X509Certificate2 Open(string path)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Accounts require Windows DPAPI.");
        CheckPath(path);
        try
        {
            byte[] data = ProtectedData.Unprotect(ProjectPaths.ReadBytes(path, 16384), Purpose, DataProtectionScope.CurrentUser);
            try { return X509CertificateLoader.LoadPkcs12(data, null, X509KeyStorageFlags.UserKeySet); }
            finally { CryptographicOperations.ZeroMemory(data); }
        }
        catch (CryptographicException) { throw new InvalidDataException("Cannot open this account under the current Windows user."); }
    }

    // TLS verifies possession of the private key. No external CA vouches for the display name.
    // A different certificate with the same CN cannot use an existing registration.
    internal static bool Accept(object sender, X509Certificate? peer, X509Chain? chain, SslPolicyErrors errors)
    {
        if (peer is not X509Certificate2 cert || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != 0 ||
            chain == null || chain.ChainElements.Count != 1 ||
            chain.ChainStatus.Any(s => s.Status != X509ChainStatusFlags.UntrustedRoot) ||
            !cert.IssuerName.RawData.AsSpan().SequenceEqual(cert.SubjectName.RawData) ||
            cert.NotBefore.ToUniversalTime() > DateTime.UtcNow || cert.NotAfter.ToUniversalTime() < DateTime.UtcNow)
            return false;
        return cert.Subject.StartsWith("CN=", StringComparison.Ordinal) && ValidName(cert.Subject[3..]) &&
            cert.Extensions.OfType<X509BasicConstraintsExtension>().Any(e => !e.CertificateAuthority) &&
            cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any(e => e.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == ClientAuth)) &&
            cert.Extensions.OfType<X509KeyUsageExtension>().Any(e => e.KeyUsages == X509KeyUsageFlags.DigitalSignature);
    }
}
