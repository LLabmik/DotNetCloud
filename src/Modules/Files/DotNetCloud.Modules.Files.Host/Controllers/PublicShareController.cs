using DotNetCloud.Core.Authorization;
using DotNetCloud.Modules.Files.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;

namespace DotNetCloud.Modules.Files.Host.Controllers;

/// <summary>
/// Handles anonymous access to public link shares.
/// </summary>
[AllowAnonymous]
[Route("api/v1/files/public/shares")]
public class PublicShareController : FilesControllerBase
{
    private const string TransferCookiePrefix = "dnc_public_transfer_";
    private static readonly TimeSpan TransferLifetime = TimeSpan.FromHours(12);

    private readonly IShareService _shareService;
    private readonly IFileService _fileService;
    private readonly IDownloadService _downloadService;
    private readonly IMemoryCache _transferCache;

    /// <summary>
    /// Initializes a new instance of the <see cref="PublicShareController"/> class.
    /// </summary>
    public PublicShareController(
        IShareService shareService,
        IFileService fileService,
        IDownloadService downloadService,
        IMemoryCache transferCache)
    {
        _shareService = shareService;
        _fileService = fileService;
        _downloadService = downloadService;
        _transferCache = transferCache;
    }

    /// <summary>
    /// Resolves a public link token to its share metadata.
    /// Returns 404 if the token is invalid, expired, or the download limit is reached.
    /// Returns 401 if a password is required but not supplied or incorrect.
    /// </summary>
    /// <param name="token">The URL-safe link token.</param>
    /// <param name="password">Optional password for password-protected links.</param>
    [HttpGet("{token}")]
    public Task<IActionResult> ResolveAsync(string token, [FromQuery] string? password) => ExecuteAsync(async () =>
    {
        var share = await _shareService.ResolvePublicLinkAsync(token, password);

        if (share is null)
            return NotFound(ErrorEnvelope("SHARE_NOT_FOUND", "Public link not found, expired, or download limit reached."));

        return Ok(Envelope(share));
    });

    /// <summary>
    /// Downloads the file associated with a public link token.
    /// Returns 404 if the token is invalid, expired, or the download limit is reached.
    /// </summary>
    /// <param name="token">The URL-safe link token.</param>
    /// <param name="password">Optional password for password-protected links.</param>
    [HttpGet("{token}/download")]
    public Task<IActionResult> DownloadAsync(string token, [FromQuery] string? password) =>
        DownloadCoreAsync(token, password);

    /// <summary>
    /// Downloads a password-protected public link without putting the password in the URL.
    /// Browsers submit the password as a form field, so it never reaches access logs, history or
    /// the <c>Referer</c> header.
    /// </summary>
    /// <param name="token">The URL-safe link token.</param>
    /// <param name="password">Password for password-protected links, submitted in the form body.</param>
    [HttpPost("{token}/download")]
    public Task<IActionResult> DownloadWithPasswordAsync(string token, [FromForm] string? password) =>
        DownloadCoreAsync(token, password);

    private Task<IActionResult> DownloadCoreAsync(string token, string? password) => ExecuteAsync(async () =>
    {
        var share = await _shareService.ResolvePublicLinkAsync(token, password);

        if (share is null)
            return NotFound(ErrorEnvelope("SHARE_NOT_FOUND", "Public link not found, expired, or download limit reached."));

        var systemCaller = CallerContext.CreateSystemContext();
        var node = await _fileService.GetNodeAsync(share.FileNodeId, systemCaller);
        if (node is null)
            return NotFound(ErrorEnvelope("FILE_NOT_FOUND", "The shared file no longer exists."));

        // A ranged request (download resume, video seek) normally continues a transfer that is
        // already counted. "Normally" must be proven: a client that sends "Range: bytes=1-" used to
        // skip the counter forever, so a one-download link was unlimited. The first counted request
        // issues a random, server-side transfer id in a cookie; only a request presenting a valid
        // id is treated as a continuation.
        var cookieName = TransferCookiePrefix + share.Id.ToString("N");
        var transferId = Request.Cookies[cookieName];
        var hasContinuation = !string.IsNullOrEmpty(transferId)
            && _transferCache.TryGetValue(TransferCacheKey(share.Id, transferId), out _);

        var startsNewTransfer = StartsNewTransfer(Request);
        var counted = startsNewTransfer || !hasContinuation;

        if (counted && !await _shareService.TryIncrementDownloadCountAsync(share.Id))
            return NotFound(ErrorEnvelope("SHARE_NOT_FOUND", "Public link not found, expired, or download limit reached."));

        if (counted)
        {
            var newTransferId = Guid.NewGuid().ToString("N");
            _transferCache.Set(TransferCacheKey(share.Id, newTransferId), true, TransferLifetime);
            Response.Cookies.Append(cookieName, newTransferId, new CookieOptions
            {
                HttpOnly = true,
                Secure = Request.IsHttps,
                SameSite = SameSiteMode.Lax,
                Path = $"/api/v1/files/public/shares/{token}",
                MaxAge = TransferLifetime,
                IsEssential = true,
            });
        }

        var stream = await _downloadService.DownloadCurrentAsync(share.FileNodeId, systemCaller);
        var mime = string.IsNullOrWhiteSpace(node.MimeType) ? "application/octet-stream" : node.MimeType;
        return File(stream, mime, node.Name, enableRangeProcessing: true);
    });

    /// <summary>
    /// True when the request begins a transfer rather than continuing one: no <c>Range</c> header,
    /// or a range that starts at byte 0 (how browsers open a media stream or resume a download).
    /// </summary>
    private static bool StartsNewTransfer(HttpRequest request)
    {
        if (!request.Headers.TryGetValue("Range", out var range))
            return true;

        return range.ToString().StartsWith("bytes=0-", StringComparison.OrdinalIgnoreCase);
    }

    private static string TransferCacheKey(Guid shareId, string transferId) =>
        $"public-share-transfer:{shareId:N}:{transferId}";
}
