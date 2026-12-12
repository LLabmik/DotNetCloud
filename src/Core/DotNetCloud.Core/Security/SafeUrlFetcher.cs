using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Security;

/// <summary>
/// SSRF-safe HTTP fetcher shared by features that download a user-supplied URL
/// (chat link previews, bookmark previews, and any future caller).
/// </summary>
/// <remarks>
/// <para>
/// Validates the scheme, blocks private/internal addresses, re-validates the DNS answer at
/// connect time (which defeats DNS rebinding), follows redirects only after re-validating each
/// hop, caps the response size and never trusts the declared <c>Content-Length</c>.
/// </para>
/// <para>
/// Behaviour is configurable per caller because the same class serves an inline chat path
/// (tight timeouts, small cap) and a background bookmark sweep (looser timeouts). Keep one
/// implementation: the previous two copies drifted apart and one of them lost address checks.
/// </para>
/// </remarks>
public sealed class SafeUrlFetcher
{
    /// <summary>Default TCP connect timeout.</summary>
    public static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Default overall request timeout.</summary>
    public static readonly TimeSpan DefaultOverallTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Default maximum response body size (1 MiB).</summary>
    public const int DefaultMaxResponseSizeBytes = 1024 * 1024;

    /// <summary>Default user agent.</summary>
    public const string DefaultUserAgent = "DotNetCloud-LinkPreview/1.0";

    private const int MaxRedirects = 5;
    private const int ReadBufferSize = 81920;

    private static readonly string[] AllowedContentTypes = ["text/html", "application/xhtml+xml"];

    private readonly ILogger<SafeUrlFetcher> _logger;
    private readonly HttpClient _httpClient;
    private readonly int _maxResponseSizeBytes;
    private readonly string _userAgent;

    /// <summary>
    /// Initializes a new instance of the <see cref="SafeUrlFetcher"/> class.
    /// </summary>
    /// <param name="logger">Logger.</param>
    /// <param name="connectTimeout">TCP connect timeout. Defaults to <see cref="DefaultConnectTimeout"/>.</param>
    /// <param name="overallTimeout">Overall request timeout. Defaults to <see cref="DefaultOverallTimeout"/>.</param>
    /// <param name="maxResponseSizeBytes">Response body cap. Defaults to <see cref="DefaultMaxResponseSizeBytes"/>.</param>
    /// <param name="userAgent">User agent sent on every request.</param>
    public SafeUrlFetcher(
        ILogger<SafeUrlFetcher> logger,
        TimeSpan? connectTimeout = null,
        TimeSpan? overallTimeout = null,
        int? maxResponseSizeBytes = null,
        string? userAgent = null)
    {
        _logger = logger;
        _maxResponseSizeBytes = maxResponseSizeBytes ?? DefaultMaxResponseSizeBytes;
        _userAgent = string.IsNullOrWhiteSpace(userAgent) ? DefaultUserAgent : userAgent;

        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectTimeout = connectTimeout ?? DefaultConnectTimeout,
            ConnectCallback = ValidateAndConnectAsync,
        };

        _httpClient = new HttpClient(handler)
        {
            Timeout = overallTimeout ?? DefaultOverallTimeout,
        };
    }

    /// <summary>
    /// Fetches a URL safely, returning the HTML content and metadata.
    /// </summary>
    /// <param name="uri">Absolute http(s) URL. It is expected to be user-supplied.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A result describing success, the body stream, or the block reason.</returns>
    public async Task<SafeFetchResult> FetchAsync(Uri uri, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(uri);

        if (!IsAllowedScheme(uri))
        {
            _logger.LogWarning("Blocked URL with disallowed scheme: {Uri}", LogSanitizer.Sanitize(uri.ToString()));
            return SafeFetchResult.Failure($"Scheme '{uri.Scheme}' is not allowed.");
        }

        if (IsBlockedIp(uri.Host))
        {
            _logger.LogWarning("Blocked private/internal IP for host: {Host}", LogSanitizer.Sanitize(uri.Host));
            return SafeFetchResult.Failure("Private/internal IP addresses are not allowed.", uri.Host);
        }

        var currentUri = uri;
        var redirectCount = 0;

        while (redirectCount <= MaxRedirects)
        {
            ct.ThrowIfCancellationRequested();

            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            request.Headers.UserAgent.ParseAdd(_userAgent);

            HttpResponseMessage response;
            try
            {
                response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (TaskCanceledException)
            {
                return SafeFetchResult.Failure("Request timed out.");
            }
            catch (HttpRequestException ex)
            {
                _logger.LogWarning(ex, "HTTP request failed for {Uri}", LogSanitizer.Sanitize(currentUri.ToString()));
                return SafeFetchResult.Failure($"Request failed: {ex.Message}");
            }

            using (response)
            {
                // Redirects: re-validate every hop against the same rules.
                var statusCode = (int)response.StatusCode;
                if (statusCode is >= 300 and < 400)
                {
                    var location = response.Headers.Location;
                    if (location is null)
                    {
                        return SafeFetchResult.Failure("Redirect location missing.");
                    }

                    if (!location.IsAbsoluteUri)
                    {
                        location = new Uri(currentUri, location);
                    }

                    if (!IsAllowedScheme(location))
                    {
                        _logger.LogWarning("Blocked redirect to disallowed scheme: {Uri}", LogSanitizer.Sanitize(location.ToString()));
                        return SafeFetchResult.Failure($"Redirect scheme '{location.Scheme}' not allowed.");
                    }

                    if (IsBlockedIp(location.Host))
                    {
                        _logger.LogWarning("Blocked redirect to private IP: {Host}", LogSanitizer.Sanitize(location.Host));
                        return SafeFetchResult.Failure("Redirect to private IP blocked.", location.Host);
                    }

                    currentUri = location;
                    redirectCount++;
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    return SafeFetchResult.Failure($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}.");
                }

                var contentType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
                if (!AllowedContentTypes.Any(allowed => contentType.StartsWith(allowed, StringComparison.OrdinalIgnoreCase)))
                {
                    return SafeFetchResult.Failure($"Content-Type '{contentType}' not allowed.");
                }

                try
                {
                    var contentBytes = await ReadBodyAsync(response, ct);
                    if (contentBytes is null)
                    {
                        return SafeFetchResult.Failure($"Response too large (cap {_maxResponseSizeBytes:N0} bytes).");
                    }

                    return new SafeFetchResult
                    {
                        Success = true,
                        Content = new MemoryStream(contentBytes),
                        ContentType = contentType,
                        ContentLength = response.Content.Headers.ContentLength,
                        FinalUri = currentUri.ToString(),
                        ETag = response.Headers.ETag?.Tag,
                        LastModified = response.Content.Headers.LastModified?.ToString("R"),
                    };
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to read response body for {Uri}", LogSanitizer.Sanitize(currentUri.ToString()));
                    return SafeFetchResult.Failure("Response could not be read.");
                }
            }
        }

        return SafeFetchResult.Failure($"Too many redirects (max {MaxRedirects}).");
    }

    /// <summary>
    /// Reads the response body while enforcing the size cap, so a declared length or a lying
    /// server cannot make the process buffer an unbounded body. Returns <see langword="null"/>
    /// when the cap is exceeded.
    /// </summary>
    private async Task<byte[]?> ReadBodyAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[ReadBufferSize];

        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > _maxResponseSizeBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static bool IsAllowedScheme(Uri uri) =>
        uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
        || uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase);

    /// <summary>Returns true when the host is an IP literal on a private/internal range.</summary>
    /// <param name="host">Host name or IP literal from a URL.</param>
    /// <returns><see langword="true"/> when the literal address must be blocked.</returns>
    public static bool IsBlockedIp(string host)
    {
        if (!IPAddress.TryParse(host, out var ip))
        {
            // Hostname: allow here — DNS is resolved and validated again at connect time.
            return false;
        }

        return IsPrivateOrSpecialIp(ip);
    }

    /// <summary>Returns true when the IP is loopback, private, link-local, CGNAT, or otherwise internal.</summary>
    /// <param name="ip">Address to test.</param>
    /// <returns><see langword="true"/> when the address must be blocked.</returns>
    public static bool IsPrivateOrSpecialIp(IPAddress ip)
    {
        ArgumentNullException.ThrowIfNull(ip);

        if (IPAddress.IsLoopback(ip))
        {
            return true;
        }

        // Unspecified addresses (0.0.0.0 / ::) mean "this host" to the OS.
        if (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
        {
            return true;
        }

        var bytes = ip.GetAddressBytes();

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            // 10.0.0.0/8
            if (bytes[0] == 10)
            {
                return true;
            }

            // 172.16.0.0/12
            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
            {
                return true;
            }

            // 192.168.0.0/16
            if (bytes[0] == 192 && bytes[1] == 168)
            {
                return true;
            }

            // 169.254.0.0/16 (link-local)
            if (bytes[0] == 169 && bytes[1] == 254)
            {
                return true;
            }

            // 100.64.0.0/10 (CGNAT)
            if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127)
            {
                return true;
            }

            // 0.0.0.0/8 (special use). Connecting to 0.0.0.0 reaches the local host on Linux.
            if (bytes[0] == 0)
            {
                return true;
            }
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || ip.IsIPv6Teredo)
            {
                return true;
            }

            // fc00::/7 — IPv6 unique-local addresses, the equivalent of 10/8 and 192.168/16.
            if ((bytes[0] & 0xFE) == 0xFC)
            {
                return true;
            }

            // IPv4-mapped IPv6 (::ffff:10.0.0.1) must be judged as the IPv4 address it carries.
            if (ip.IsIPv4MappedToIPv6)
            {
                return IsPrivateOrSpecialIp(ip.MapToIPv4());
            }
        }

        return false;
    }

    private static async ValueTask<Stream> ValidateAndConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var host = context.InitialRequestMessage?.RequestUri?.Host ?? context.DnsEndPoint.Host;

        // Re-validate DNS at connect time (mitigates DNS rebinding) and then connect to one of the
        // validated addresses. Passing the host to ConnectAsync would resolve the name a second
        // time, so attacker-controlled DNS could answer the validation query publicly and the
        // connection query with an internal address.
        var addresses = await Dns.GetHostAddressesAsync(host, ct);
        if (addresses.Length == 0)
        {
            throw new HttpRequestException($"Blocked connection: '{host}' did not resolve.");
        }

        foreach (var address in addresses)
        {
            if (IsPrivateOrSpecialIp(address))
            {
                throw new HttpRequestException($"Blocked connection to private IP: {address}");
            }
        }

        var port = context.DnsEndPoint.Port;
        Exception? lastError = null;

        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException)
            {
                socket.Dispose();
                lastError = ex;

                if (ct.IsCancellationRequested)
                {
                    break;
                }
            }
        }

        throw new HttpRequestException($"Could not connect to '{host}'.", lastError);
    }
}

/// <summary>
/// Result of a safe URL fetch operation.
/// </summary>
public sealed record SafeFetchResult
{
    /// <summary>Whether the fetch succeeded.</summary>
    public bool Success { get; init; }

    /// <summary>HTML content stream when successful.</summary>
    public Stream? Content { get; init; }

    /// <summary>Response Content-Type when successful.</summary>
    public string? ContentType { get; init; }

    /// <summary>Declared response length, when the server sent one.</summary>
    public long? ContentLength { get; init; }

    /// <summary>Final URI after redirects when successful.</summary>
    public string? FinalUri { get; init; }

    /// <summary>Human-readable failure reason.</summary>
    public string? ErrorReason { get; init; }

    /// <summary>Blocked IP address, when the failure was an SSRF block.</summary>
    public string? BlockedIp { get; init; }

    /// <summary>HTTP ETag header, when present.</summary>
    public string? ETag { get; init; }

    /// <summary>HTTP Last-Modified header, when present.</summary>
    public string? LastModified { get; init; }

    /// <summary>Creates a failure result.</summary>
    /// <param name="reason">Human-readable reason.</param>
    /// <param name="blockedIp">Blocked address, when the failure was an SSRF block.</param>
    /// <returns>A failure result.</returns>
    public static SafeFetchResult Failure(string reason, string? blockedIp = null) =>
        new() { Success = false, ErrorReason = reason, BlockedIp = blockedIp };
}
