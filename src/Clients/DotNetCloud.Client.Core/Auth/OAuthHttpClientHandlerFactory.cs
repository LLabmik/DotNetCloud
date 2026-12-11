using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace DotNetCloud.Client.Core.Auth;

/// <summary>
/// Builds HTTP handlers for OAuth flows.
/// </summary>
public static class OAuthHttpClientHandlerFactory
{
    /// <summary>
    /// Creates a pooled <see cref="SocketsHttpHandler"/> tuned for high-throughput scenarios
    /// (16 connections per server, 10 min pool lifetime, HTTP/2, keepalive). The handler
    /// allows self-signed certs for local/private hosts via <see cref="CreatePermissiveSslOptions"/>.
    /// </summary>
    public static SocketsHttpHandler CreatePooledHandler()
    {
        return new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            MaxConnectionsPerServer = 16,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            EnableMultipleHttp2Connections = true,
            KeepAlivePingDelay = TimeSpan.FromSeconds(30),
            SslOptions = CreatePermissiveSslOptions(),
        };
    }

    /// <summary>
    /// Creates <see cref="SslClientAuthenticationOptions"/> that enforce strict TLS for public
    /// hosts. Only names that are unambiguously local (loopback, a private IP literal, a
    /// single-label name, or a .local/.lan/.home/.internal/.test name) may use a self-signed
    /// certificate, and only with the key pinned on first use. A public-looking name whose DNS
    /// answer happens to be private is no longer trusted: that was the hijacked-DNS path.
    /// </summary>
    public static SslClientAuthenticationOptions CreatePermissiveSslOptions()
    {
        var sslOptions = new SslClientAuthenticationOptions();
        sslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
        {
            if (errors == SslPolicyErrors.None)
                return true;

            // SocketsHttpHandler sets TargetHost before the callback fires.
            var host = sslOptions.TargetHost;
            if (string.IsNullOrWhiteSpace(host))
                return false;

            // Unambiguous local names only. Anything with a public DNS name must have a valid
            // certificate — resolving to a private address is not enough (an attacker's DNS can
            // point a public name at a box they control).
            if (!IsLocalOrPrivateHost(host))
                return false;

            // A self-signed certificate is accepted for that host, but must stay the same one.
            return CertificatePinStore.IsTrusted(host, certificate);
        };
        return sslOptions;
    }

    /// <summary>
    /// Creates a handler that keeps strict TLS by default, but allows invalid certs
    /// for local/self-hosted targets commonly used during LAN deployments.
    /// </summary>
    public static HttpMessageHandler CreateHandler() => CreatePooledHandler();

    private static bool IsLocalOrPrivateHost(string host)
    {
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IPAddress.TryParse(host, out var ip))
        {
            return IsLoopbackOrPrivate(ip);
        }

        // Single-label hosts are typically local network names (for example: mint22).
        if (!host.Contains('.'))
        {
            return true;
        }

        if (host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".home", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".test", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // A name with a public suffix must present a valid certificate even if its DNS answer is
        // private: checking the answer here let a hijacked DNS server impersonate the cloud.
        return false;
    }

    private static bool IsLoopbackOrPrivate(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip))
        {
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return ip.IsIPv6LinkLocal || IsUniqueLocalIpv6(ip);
        }

        return IsPrivateIpv4(ip);
    }

    private static bool IsPrivateIpv4(IPAddress ip)
    {
        if (ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return false;
        }

        var bytes = ip.GetAddressBytes();
        return bytes[0] == 10
            || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
            || (bytes[0] == 192 && bytes[1] == 168);
    }

    private static bool IsUniqueLocalIpv6(IPAddress ip)
    {
        var bytes = ip.GetAddressBytes();
        return bytes.Length == 16 && (bytes[0] & 0xFE) == 0xFC;
    }
}
