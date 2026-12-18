// Licensed under the Apache License, Version 2.0.

using System.Net;
using System.Net.Sockets;
using DotNetCloud.Core.Errors;

namespace DotNetCloud.Modules.Email.Data.Services;

/// <summary>
/// Validates user-supplied IMAP/SMTP endpoints before the module opens an outbound connection.
/// Without this an authenticated user can make the server process connect to loopback, link-local
/// (cloud metadata) or private hosts and use the stored error text as a port scanner.
/// </summary>
internal static class EmailEndpointValidator
{
    /// <summary>
    /// Set this module configuration value to <c>1</c> to allow private/loopback endpoints, which
    /// is useful when the mail server runs on the same LAN as DotNetCloud. The supervisor forwards
    /// <c>Email__*</c> environment variables to the module.
    /// </summary>
    internal const string AllowPrivateEndpointsVariable = "Email__AllowPrivateEndpoints";

    /// <summary>
    /// Validates the IMAP and SMTP endpoints in <paramref name="credentials"/>.
    /// </summary>
    /// <exception cref="ValidationException">An endpoint is missing, out of range or not public.</exception>
    public static async Task ValidateAsync(ImapSmtpCredentials credentials, CancellationToken ct = default)
    {
        await ValidateEndpointAsync(credentials.ImapHost, credentials.ImapPort, "IMAP", ct);
        await ValidateEndpointAsync(credentials.SmtpHost, credentials.SmtpPort, "SMTP", ct);
    }

    private static async Task ValidateEndpointAsync(string host, int port, string label, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(host))
            throw Invalid($"{label} host is required.");

        if (port is < 1 or > 65535)
            throw Invalid($"{label} port must be between 1 and 65535.");

        IPAddress[] addresses;
        if (IPAddress.TryParse(host, out var literal))
        {
            addresses = [literal];
        }
        else
        {
            try
            {
                addresses = await Dns.GetHostAddressesAsync(host, ct);
            }
            catch (SocketException)
            {
                throw Invalid($"{label} host could not be resolved.");
            }
        }

        if (addresses.Length == 0)
            throw Invalid($"{label} host could not be resolved.");

        foreach (var address in addresses)
            EnsureAllowed(address, label);
    }

    private static void EnsureAllowed(IPAddress address, string label)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (AllowPrivateEndpoints)
            return;

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();

            // 0.0.0.0/8, loopback, link-local (includes 169.254.169.254), CGNAT and multicast.
            if (bytes[0] == 0
                || bytes[0] == 127
                || (bytes[0] == 169 && bytes[1] == 254)
                || (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127)
                || bytes[0] is >= 224 and <= 239
                || IsPrivate(bytes[0], bytes[1]))
            {
                throw Invalid($"{label} host must be a public address.");
            }
        }
        else if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (IPAddress.IsLoopback(address)
                || address.IsIPv6LinkLocal
                || address.IsIPv6SiteLocal
                || address.IsIPv6Multicast
                || (address.GetAddressBytes()[0] & 0xFE) == 0xFC) // fc00::/7 unique-local
            {
                throw Invalid($"{label} host must be a public address.");
            }
        }
    }

    private static bool IsPrivate(byte first, byte second) =>
        first == 10
        || (first == 172 && second >= 16 && second <= 31)
        || (first == 192 && second == 168);

    private static bool AllowPrivateEndpoints =>
        string.Equals(Environment.GetEnvironmentVariable(AllowPrivateEndpointsVariable), "1", StringComparison.Ordinal);

    private static ValidationException Invalid(string message) =>
        new(ErrorCodes.ModuleInvalidRequest, message);
}
