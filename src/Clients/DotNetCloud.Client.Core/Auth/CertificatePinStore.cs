using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DotNetCloud.Client.Core.Auth;

/// <summary>
/// Remembers the public key of a self-hosted server that presented a self-signed certificate, so a
/// later connection with a different certificate is refused.
/// </summary>
/// <remarks>
/// Self-hosted LAN installs use self-signed certificates by default, so the client cannot simply
/// reject them. Trust is pinned on first use: the key is stored per host, and every later
/// connection must present the same key. Without the pin, a hijacked DNS answer could present any
/// certificate and receive the bearer and refresh tokens.
/// </remarks>
internal static class CertificatePinStore
{
    private static readonly string PinDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "DotNetCloud",
        "tls-pins");

    /// <summary>
    /// Returns true when <paramref name="certificate"/> is the key already pinned for
    /// <paramref name="host"/>, or when this is the first accepted connection to the host (the key
    /// is then pinned).
    /// </summary>
    /// <param name="host">The host the connection is for.</param>
    /// <param name="certificate">The certificate the server presented.</param>
    public static bool IsTrusted(string host, X509Certificate? certificate)
    {
        if (certificate is null || string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var spkiHash = ComputeSpkiHash(certificate);
        var path = GetPinPath(host);

        try
        {
            if (File.Exists(path))
            {
                var pinned = File.ReadAllText(path).Trim();
                return string.Equals(pinned, spkiHash, StringComparison.OrdinalIgnoreCase);
            }

            Directory.CreateDirectory(PinDirectory);
            File.WriteAllText(path, spkiHash);

            // An existing pin file with different content cannot appear between the check and the
            // write in a meaningful way for this threat model (same user's profile).
            return true;
        }
        catch (IOException)
        {
            // If the store cannot be written, do not trust: failing closed is the safe choice.
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string GetPinPath(string host)
    {
        var safe = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(host)));
        return Path.Combine(PinDirectory, $"{safe}.pin");
    }

    private static string ComputeSpkiHash(X509Certificate certificate)
    {
        var cert2 = certificate as X509Certificate2
            ?? X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());

        try
        {
            var spki = cert2.GetPublicKey();
            return Convert.ToBase64String(SHA256.HashData(spki));
        }
        finally
        {
            if (!ReferenceEquals(cert2, certificate))
            {
                cert2.Dispose();
            }
        }
    }
}
