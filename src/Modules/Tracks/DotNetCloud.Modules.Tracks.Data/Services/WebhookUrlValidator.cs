using System.Net;
using System.Net.Sockets;

namespace DotNetCloud.Modules.Tracks.Data.Services;

/// <summary>
/// SSRF guard for webhook target URLs.
/// </summary>
/// <remarks>
/// A webhook URL is supplied by a product owner and then POSTed to by the module host, so an
/// unvalidated value turns the server into a proxy into the private network (cloud metadata at
/// 169.254.169.254, local admin ports, LAN services). The URL is checked when it is saved and the
/// DNS answer is checked again at connect time, which also defeats DNS rebinding.
/// </remarks>
internal static class WebhookUrlValidator
{
    /// <summary>
    /// Returns a human-readable error when <paramref name="url"/> must not be used, otherwise
    /// <see langword="null"/>.
    /// </summary>
    /// <param name="url">The URL to validate.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<string?> ValidateAsync(string? url, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return "Webhook URL must be an absolute URL.";
        }

        if (!uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return "Webhook URL must use http or https.";
        }

        if (IsBlockedHost(uri.Host)
            || await ResolvesToBlockedAddressAsync(uri.Host, cancellationToken))
        {
            return "Webhook URL must not point at a loopback, private, or internal address.";
        }

        return null;
    }

    /// <summary>
    /// <see cref="SocketsHttpHandler.ConnectCallback"/> that validates every DNS answer before a
    /// socket is opened.
    /// </summary>
    /// <param name="context">The connection context.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async ValueTask<Stream> ConnectAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        var host = context.InitialRequestMessage?.RequestUri?.Host ?? context.DnsEndPoint.Host;

        var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken);
        if (addresses.Length == 0)
        {
            throw new HttpRequestException($"Blocked connection: '{host}' did not resolve.");
        }

        foreach (var address in addresses)
        {
            if (IsPrivateOrSpecial(address))
            {
                throw new HttpRequestException($"Blocked connection to private address: {address}");
            }
        }

        var addressFamily = context.DnsEndPoint.AddressFamily;
        if (addressFamily == AddressFamily.Unspecified)
        {
            addressFamily = addresses[0].AddressFamily;
        }

        var socket = new Socket(addressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(context.DnsEndPoint, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static bool IsBlockedHost(string host)
    {
        return IPAddress.TryParse(host, out var ip) && IsPrivateOrSpecial(ip);
    }

    private static async Task<bool> ResolvesToBlockedAddressAsync(string host, CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(host, out var literal))
        {
            return IsPrivateOrSpecial(literal);
        }

        IPAddress[] addresses;
        try
        {
            addresses = await Dns.GetHostAddressesAsync(host, cancellationToken);
        }
        catch (SocketException)
        {
            return true;
        }

        return addresses.Length == 0 || addresses.Any(IsPrivateOrSpecial);
    }

    private static bool IsPrivateOrSpecial(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip))
        {
            return true;
        }

        var bytes = ip.GetAddressBytes();

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            return bytes[0] == 10
                || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
                || (bytes[0] == 192 && bytes[1] == 168)
                || (bytes[0] == 169 && bytes[1] == 254)
                || (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127)
                || bytes[0] == 0;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal)
            {
                return true;
            }

            if (ip.IsIPv4MappedToIPv6)
            {
                return IsPrivateOrSpecial(ip.MapToIPv4());
            }

            // fc00::/7 unique local
            return (bytes[0] & 0xFE) == 0xFC;
        }

        return false;
    }
}
