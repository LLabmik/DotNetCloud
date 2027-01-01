using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Claims;
using DotNetCloud.Core;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.ShareLinks;
using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.Core.Server.ModuleLoading;
using DotNetCloud.Core.Server.Quotas;
using DotNetCloud.Core.Server.Supervisor;
using DotNetCloud.Core.Data.Entities.Identity;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yarp.ReverseProxy.Forwarder;

namespace DotNetCloud.Core.Server.Proxy;

/// <summary>
/// The module UI plane: reverse-proxies <c>/apps/{moduleId}/**</c> to the module's own host process
/// so a non-required module can ship its own UI without a single line of core code.
/// </summary>
/// <remarks>
/// <para>
/// Routing is deliberately constrained to <b>reverse-DNS</b> module ids (they must contain a dot).
/// The shell's first-party pages live at <c>/apps/files</c>, <c>/apps/chat</c>, … and a
/// <c>{moduleId}/{**catchAll}</c> pattern with an empty catch-all would otherwise swallow them.
/// </para>
/// <para>
/// The proxy is a security boundary, not a convenience: it strips the browser's credentials before
/// forwarding (the module never sees the user's core session), strips the module's ability to set
/// cookies on the core origin, and replaces the module's framing/CSP headers with the core's own.
/// </para>
/// </remarks>
internal static class ModuleAppProxy
{
    /// <summary>The route constraint key registered for module ids.</summary>
    internal const string ModuleIdConstraint = "dncmoduleid";

    /// <summary>Maximum response body size accepted from a module UI, in bytes.</summary>
    /// <remarks>
    /// This is a guard for ordinary UI/API traffic (JSON, HTML, a runaway generator). Media and
    /// archive downloads are exempt: a single FLAC track is routinely larger than 32 MiB, and the
    /// cap made the player fail with "Failed to fetch" mid-stream.
    /// </remarks>
    internal const long MaxResponseBytes = 32L * 1024 * 1024;

    /// <summary>Ceiling for media and archive responses streamed through a module UI.</summary>
    internal const long MaxMediaResponseBytes = 4L * 1024 * 1024 * 1024;

    /// <summary>
    /// Resolves the response cap for a body of the given content type.
    /// </summary>
    /// <param name="contentType">The response content type the module returned.</param>
    /// <returns>The byte ceiling for this response.</returns>
    internal static long ResolveResponseCap(string? contentType) =>
        IsMediaContentType(contentType) ? MaxMediaResponseBytes : MaxResponseBytes;

    /// <summary>
    /// Determines whether the request is a long-lived tunnel rather than an ordinary HTTP request.
    /// </summary>
    /// <param name="context">The request context.</param>
    /// <returns>
    /// <see langword="true"/> for HTTP/1.1 WebSocket upgrades and HTTP/2 extended CONNECT tunnels.
    /// </returns>
    /// <remarks>
    /// Tunnel responses have no HTTP body stream to cap. Wrapping <c>Response.Body</c> for a
    /// successful CONNECT makes Kestrel throw when the tunnel ends, and YARP already copies the
    /// tunnel through the connection features.
    /// </remarks>
    internal static bool IsTunnelRequest(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (HttpMethods.IsConnect(context.Request.Method)
            || context.Features.Get<IHttpExtendedConnectFeature>()?.IsExtendedConnect == true)
        {
            return true;
        }

        return context.WebSockets.IsWebSocketRequest
            || context.Features.Get<IHttpUpgradeFeature>()?.IsUpgradableRequest == true;
    }

    /// <summary>
    /// Determines whether a content type is a media or archive stream that may legitimately be large.
    /// </summary>
    /// <param name="contentType">The response content type.</param>
    /// <returns><see langword="true"/> for audio, video, images and downloadable archives.</returns>
    internal static bool IsMediaContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return false;
        }

        var mediaType = contentType.Split(';')[0].Trim();

        return mediaType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)
            || mediaType.StartsWith("video/", StringComparison.OrdinalIgnoreCase)
            || mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mediaType, "application/zip", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mediaType, "application/octet-stream", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mediaType, "application/x-zip-compressed", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The assertion operation minted for UI-plane requests.</summary>
    internal const string UiOperation = "ui";

    /// <summary>The assertion operation minted for read-scoped embed UI requests.</summary>
    internal const string UiReadOperation = "ui-read";

    /// <summary>Claim carrying the frame ticket's scope on the adopted request principal.</summary>
    internal const string FrameTicketScopeClaim = "dnc-frame-scope";

    /// <summary>Authentication type for a principal adopted from an anonymous-share frame ticket.</summary>
    internal const string ShareTicketAuthType = "DncModuleShareFrameTicket";

    /// <summary>Claim carrying the share id on a share-ticket principal.</summary>
    internal const string ShareIdClaim = "dnc-share-id";

    /// <summary>Claim carrying the module resource id on a share-ticket principal.</summary>
    internal const string ShareResourceClaim = "dnc-share-resource";

    /// <summary>Claim carrying the viewer scope on a share-ticket principal.</summary>
    internal const string ShareScopeClaim = "dnc-share-scope";

    /// <summary>Request header carrying the frame ticket on the module's own API calls.</summary>
    internal const string FrameTicketHeader = "dnc-frame-ticket";

    /// <summary>Query parameter carrying the frame ticket on the frame's entry document.</summary>
    internal const string FrameTicketQuery = "dncTicket";

    /// <summary>
    /// File extensions served to a sandboxed frame without authentication.
    /// </summary>
    /// <remarks>
    /// A frame with an opaque origin cannot attach a credential to <c>&lt;script&gt;</c> or
    /// <c>&lt;link&gt;</c> loads, so its CSS/JS/fonts would otherwise 401 and the UI could never
    /// render. The audio extensions are here for the same reason: <c>Audio</c> and
    /// <c>&lt;audio&gt;</c> cannot carry the frame ticket header either, so a notification sound
    /// would 401 while the rest of the frame loads. These are the module's published static assets —
    /// they hold no user data, and every call that does (the module's own API) still requires the
    /// ticket or the session cookie. Anything not in this list is authenticated.
    /// </remarks>
    internal static readonly HashSet<string> AnonymousAssetExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".css", ".js", ".mjs", ".map", ".svg", ".png", ".jpg", ".jpeg", ".gif", ".webp",
        ".ico", ".avif", ".woff", ".woff2", ".ttf", ".otf", ".eot", ".wasm",
        ".mp3", ".wav", ".ogg", ".m4a",
    };

    /// <summary>
    /// Maps the module app proxy routes.
    /// </summary>
    /// <param name="app">The web application.</param>
    public static void MapModuleAppProxies(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var supervisor = app.Services.GetRequiredService<IProcessSupervisor>();
        var manifests = app.Services.GetRequiredService<IModuleManifestRegistry>();
        var forwarder = app.Services.GetRequiredService<IHttpForwarder>();
        var assertionKeyRing = app.Services.GetRequiredService<ModuleAssertionKeyRing>();
        var frameTickets = app.Services.GetRequiredService<ModuleFrameTicketService>();
        var shareRateLimiter = app.Services.GetRequiredService<Services.ModuleShareLinkRateLimiter>();
        var invokerCache = app.Services.GetRequiredService<ModuleHttpInvokerCache>();
        var rateLimiter = app.Services.GetRequiredService<ModuleRateLimiter>();
        var quotaCache = app.Services.GetRequiredService<ModuleQuotaCache>();
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("ModuleAppProxy");

        // One transformer per module: it mints the end-user assertion scoped to that module.
        var transformers = new ConcurrentDictionary<string, ModuleAppProxyTransformer>(StringComparer.OrdinalIgnoreCase);

        async Task HandleAsync(HttpContext context)
        {
            var moduleId = context.Request.RouteValues["moduleId"] as string;
            if (string.IsNullOrEmpty(moduleId) || !ModuleIdRouteConstraint.IsValidModuleId(moduleId))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            // CORS preflight (phase A5). The frame is sandboxed without allow-same-origin, so its
            // document has an opaque origin (serialized as "null") and every call it makes is
            // cross-origin; a
            // non-simple request (JSON POST, PUT, DELETE) is therefore preflighted. A preflight carries
            // no credentials by definition, so it must be answered before the authentication gate —
            // otherwise the browser sees 401 and never sends the real request.
            if (HttpMethods.IsOptions(context.Request.Method)
                && context.Request.Headers.ContainsKey("Access-Control-Request-Method"))
            {
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                ModuleAppResponsePolicy.ApplyPreflight(context.Response.Headers);
                return;
            }

            if (context.User?.Identity?.IsAuthenticated != true)
            {
                // An opaque-origin frame never sends the SameSite session cookie, so the frame
                // carries its own short-lived ticket: on the entry document as a query parameter,
                // and on its API calls as a header (the SDK bridge copies it from the URL).
                if (await TryAdoptFrameTicketAsync(context, moduleId, frameTickets))
                {
                    // Adopted: the transformer mints the user assertion from this principal.
                }
                else if (IsAnonymousStaticAsset(context.Request, moduleId))
                {
                    // The module's own CSS/JS/fonts: public bytes, forwarded without an assertion.
                    // The module's API still answers 401 without one.
                }
                else
                {
                    // 401 rather than a login redirect: this endpoint is loaded by an iframe, where a
                    // redirect to the sign-in page would be framed instead of navigating the user.
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }
            }

            // Read-only frames (read-scoped embed tickets and anonymous share viewers) may not
            // write: the proxy refuses every non-GET/HEAD request except a SignalR hub negotiate
            // POST, so the guarantee does not depend on the module checking the assertion
            // operation. Negotiate only issues connection info; the module must still reject
            // state-changing hub methods for these principals (the proxy cannot inspect frames).
            if (IsReadOnlyFramePrincipal(context.User)
                && !IsReadOnlyFrameMethod(context.Request.Method, context.Request.Path))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            // Anonymous share viewers get their own tighter per-share bucket. They carry no user
            // identity, so the share id is the only stable partition key.
            if (string.Equals(context.User?.Identity?.AuthenticationType, ShareTicketAuthType, StringComparison.Ordinal))
            {
                var shareId = context.User?.FindFirst(ShareIdClaim)?.Value ?? "unknown";
                if (!shareRateLimiter.TryAcquire($"share:{shareId}"))
                {
                    context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                    context.Response.Headers["Retry-After"] = "60";
                    return;
                }
            }

            // Only a module that declared an iframe UI may be served through the core origin.
            var manifest = manifests.GetManifest(moduleId);
            if (manifest?.Ui is null
                || !string.Equals(manifest.Ui.Type, "iframe", StringComparison.Ordinal)
                || RequiredModules.IsRequired(moduleId))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var moduleInfo = supervisor.GetModuleInfo(moduleId);
            if (moduleInfo?.GrpcEndpoint is null || moduleInfo.Status != ModuleProcessStatus.Running)
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }

            var quota = await quotaCache.GetAsync(moduleId, context.RequestAborted);
            var outcome = rateLimiter.TryAcquire(moduleId, ModuleRateLimitKind.Ui, quota.RequestsPerMinute ?? 0);
            if (outcome != RateLimitOutcome.Allowed)
            {
                if (outcome == RateLimitOutcome.LimitedFirstInWindow)
                {
                    logger.LogWarning(
                        "Module UI request rate limit reached for {ModuleId}", LogSanitizer.Sanitize(moduleId));
                }

                context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                context.Response.Headers["Retry-After"] = "60";
                return;
            }

            if (!TryStripAppBasePath(context.Request, moduleId))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            // The ticket is a credential: never forward it to the module, and never let it linger in
            // the address bar of the frame's document.
            RemoveFrameTicketFromQuery(context.Request);

            var (destinationPrefix, invoker) = invokerCache.Resolve(moduleId, moduleInfo.GrpcEndpoint);
            var transformer = transformers.GetOrAdd(moduleId, id => new ModuleAppProxyTransformer(id, assertionKeyRing));

            var originalBody = context.Response.Body;

            // Tunnels (WebSocket upgrades and HTTP/2 extended CONNECT) have no response body to cap.
            // Wrapping Response.Body for a successful CONNECT makes Kestrel throw when the tunnel ends.
            CappedResponseStream? capped = null;
            if (!IsTunnelRequest(context))
            {
                // The module's content type is only known once YARP has copied its headers, so the cap is
                // resolved on the first body write rather than here.
                capped = new CappedResponseStream(
                    originalBody,
                    () => ResolveResponseCap(context.Response.ContentType));
                context.Response.Body = capped;
            }

            try
            {
                var error = await forwarder.SendAsync(
                    context,
                    destinationPrefix,
                    invoker,
                    new ForwarderRequestConfig
                    {
                        ActivityTimeout = TimeSpan.FromMinutes(5),
                        Version = System.Net.HttpVersion.Version20,
                        VersionPolicy = System.Net.Http.HttpVersionPolicy.RequestVersionOrHigher,
                    },
                    transformer);

                if (error != ForwarderError.None && !context.Response.HasStarted)
                {
                    var errorFeature = context.GetForwarderErrorFeature();
                    logger.LogWarning(
                        errorFeature?.Exception,
                        "Module UI proxy failure for {Path} → {Module} ({Destination}): {Error}",
                        LogSanitizer.Sanitize(context.Request.Path.ToString()),
                        LogSanitizer.Sanitize(moduleId),
                        destinationPrefix,
                        error);

                    context.Response.StatusCode = StatusCodes.Status502BadGateway;
                }
            }
            finally
            {
                if (capped is not null)
                {
                    await capped.FlushAsync(context.RequestAborted);
                    await capped.DisposeAsync();
                    context.Response.Body = originalBody;
                }
            }
        }

        app.Map($"/apps/{{moduleId:{ModuleIdConstraint}}}/{{**catchAll}}", HandleAsync);
        app.Map($"/apps/{{moduleId:{ModuleIdConstraint}}}", HandleAsync);

        logger.LogInformation(
            "Module UI app proxy mapped at /apps/{Constraint}/** (reverse-DNS module ids only)",
            ModuleIdConstraint);
    }

    /// <summary>
    /// Adopts the frame ticket (header first, then query) as the request principal.
    /// </summary>
    /// <remarks>
    /// The resulting identity is core-attested: it is only produced from a ticket this process signed,
    /// bound to this exact module and still inside its few-minute lifetime. Downstream the transformer
    /// mints the ordinary module assertion from it, so a frame-authenticated call is indistinguishable
    /// from a cookie-authenticated one on the module side.
    /// </remarks>
    /// <param name="context">The request context.</param>
    /// <param name="moduleId">The module the request is routed to.</param>
    /// <param name="tickets">The ticket service.</param>
    /// <returns><see langword="true"/> when a valid ticket was adopted.</returns>
    internal static async Task<bool> TryAdoptFrameTicketAsync(
        HttpContext context, string moduleId, ModuleFrameTicketService tickets)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(tickets);

        var ticket = context.Request.Headers[FrameTicketHeader].ToString();
        if (string.IsNullOrEmpty(ticket)
            && context.Request.Query.TryGetValue(FrameTicketQuery, out var fromQuery))
        {
            ticket = fromQuery.ToString();
        }

        if (tickets.TryValidate(ticket, moduleId, out var userId, out var scope))
        {
            // A ticket is a bearer credential in a URL. Validating its signature and expiry is not
            // enough: an account disabled after the ticket was issued must not keep working for the
            // rest of its lifetime. Active state is cached for one minute to avoid a DB hit per call.
            if (!await IsFrameUserActiveAsync(context, userId))
            {
                return false;
            }

            context.User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                    new Claim("sub", userId.ToString()),
                    new Claim(FrameTicketScopeClaim, scope),
                ],
                authenticationType: "DncModuleFrameTicket"));

            return true;
        }

        if (tickets.TryValidateShare(ticket, moduleId, out var shareTicket) && shareTicket is not null)
        {
            // A signed, unexpired ticket is not enough: the link may have been revoked, rotated or
            // expired since the viewer page loaded. Re-check the link row so revocation takes effect
            // immediately instead of at the ticket's 15-minute expiry.
            if (!await IsShareActiveAsync(context, shareTicket))
            {
                return false;
            }

            // Anonymous share frame: no user identity, only a read-only viewer grant on one record.
            context.User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ShareIdClaim, shareTicket.ShareId.ToString()),
                    new Claim(ShareResourceClaim, shareTicket.ResourceId),
                    new Claim(ShareScopeClaim, shareTicket.Scope),
                ],
                authenticationType: ShareTicketAuthType));

            return true;
        }

        return false;
    }

    /// <summary>
    /// Determines whether a read-only frame principal (read-scoped ticket or anonymous share)
    /// may issue a request with the given HTTP method and path. Reads (GET/HEAD) are always
    /// allowed; POST is allowed only for a hub negotiate endpoint (a path ending in
    /// <c>/negotiate</c>), which returns connection information without mutating module state.
    /// </summary>
    /// <param name="method">The request method.</param>
    /// <param name="path">The request path.</param>
    /// <returns><see langword="true"/> for reads and hub negotiate POSTs.</returns>
    internal static bool IsReadOnlyFrameMethod(string method, PathString path = default) =>
        HttpMethods.IsGet(method)
        || HttpMethods.IsHead(method)
        || (HttpMethods.IsPost(method) && IsHubNegotiatePath(path));

    /// <summary>
    /// Determines whether a path targets a SignalR hub negotiate endpoint (ends in
    /// <c>/negotiate</c>, ignoring a trailing slash and case).
    /// </summary>
    /// <param name="path">The request path.</param>
    /// <returns><see langword="true"/> when the last path segment is <c>negotiate</c>.</returns>
    internal static bool IsHubNegotiatePath(PathString path)
    {
        if (!path.HasValue)
        {
            return false;
        }

        var value = path.Value!.TrimEnd('/');
        var lastSegment = value[(value.LastIndexOf('/') + 1)..];
        return string.Equals(lastSegment, "negotiate", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Determines whether the principal is a read-only frame (read-scoped embed or share viewer).
    /// </summary>
    /// <param name="user">The request principal.</param>
    /// <returns><see langword="true"/> when write methods must be refused.</returns>
    internal static bool IsReadOnlyFramePrincipal(ClaimsPrincipal? user)
    {
        if (user?.Identity?.IsAuthenticated != true)
        {
            return false;
        }

        if (string.Equals(user.Identity.AuthenticationType, ShareTicketAuthType, StringComparison.Ordinal))
        {
            return true;
        }

        var scope = user.FindFirst(FrameTicketScopeClaim)?.Value;
        return string.Equals(scope, ModuleFrameTicketService.ReadScope, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<bool> IsShareActiveAsync(HttpContext context, ModuleShareFrameTicket shareTicket)
    {
        var db = context.RequestServices.GetService<CoreDbContext>();
        if (db is null)
        {
            // Minimal host (tests, tooling): no data store to consult, trust the signed ticket.
            return true;
        }

        var now = (context.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System)
            .GetUtcNow().UtcDateTime;
        var row = await db.ModuleShareLinks
            .AsNoTracking()
            .Where(link => link.Id == shareTicket.ShareId)
            .Select(link => new
            {
                link.ModuleId,
                link.RevokedAtUtc,
                link.ExpiresAtUtc,
                link.Rotation,
                link.Scope,
            })
            .FirstOrDefaultAsync(context.RequestAborted);

        return row is not null
            && string.Equals(row.ModuleId, shareTicket.ModuleId, StringComparison.OrdinalIgnoreCase)
            && row.RevokedAtUtc is null
            && (row.ExpiresAtUtc is null || row.ExpiresAtUtc > now)
            && row.Rotation == shareTicket.Rotation
            && string.Equals(row.Scope, ModuleShareScopes.Viewer, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<bool> IsFrameUserActiveAsync(HttpContext context, Guid userId)
    {
        var cache = context.RequestServices.GetService<IMemoryCache>();
        var cacheKey = $"module-frame-active:{userId:N}";
        if (cache is not null && cache.TryGetValue(cacheKey, out bool cached))
        {
            return cached;
        }

        var userManager = context.RequestServices.GetService<UserManager<ApplicationUser>>();
        if (userManager is null)
        {
            // Minimal host (tests, tooling): no identity store to consult, trust the signed ticket.
            return true;
        }

        var user = await userManager.FindByIdAsync(userId.ToString());
        var active = user is { IsActive: true };

        cache?.Set(cacheKey, active, TimeSpan.FromMinutes(1));
        return active;
    }

    /// <summary>
    /// Determines whether a request is one of the module's own public static assets.
    /// </summary>
    /// <param name="request">The inbound request.</param>
    /// <param name="moduleId">The module id.</param>
    /// <returns><see langword="true"/> when the request may be forwarded without a user.</returns>
    internal static bool IsAnonymousStaticAsset(HttpRequest request, string moduleId)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method))
        {
            return false;
        }

        var path = request.Path.Value ?? string.Empty;
        var prefix = $"/apps/{moduleId}";
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var remainder = path[prefix.Length..];
        if (remainder.Length == 0 || remainder[0] != '/')
        {
            // The entry document (and anything not under the module root) needs a ticket.
            return false;
        }

        return AnonymousAssetExtensions.Contains(Path.GetExtension(remainder));
    }

    /// <summary>
    /// Drops the frame ticket from the query string before the request is forwarded.
    /// </summary>
    /// <param name="request">The inbound request.</param>
    internal static void RemoveFrameTicketFromQuery(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!request.Query.ContainsKey(FrameTicketQuery))
        {
            return;
        }

        var kept = request.Query
            .Where(pair => !string.Equals(pair.Key, FrameTicketQuery, StringComparison.OrdinalIgnoreCase))
            .SelectMany(pair => pair.Value.Select(value => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(value ?? string.Empty)}"))
            .ToArray();

        request.QueryString = kept.Length == 0
            ? QueryString.Empty
            : new QueryString("?" + string.Join("&", kept));
    }

    /// <summary>
    /// Moves <c>/apps/{moduleId}</c> from the request path into <see cref="HttpRequest.PathBase"/> so
    /// the forwarded request is module-rooted.
    /// </summary>
    /// <param name="request">The inbound request.</param>
    /// <param name="moduleId">The module id.</param>
    /// <returns><see langword="true"/> when the prefix was found and stripped.</returns>
    internal static bool TryStripAppBasePath(HttpRequest request, string moduleId)
    {
        ArgumentNullException.ThrowIfNull(request);

        var path = request.Path.Value ?? string.Empty;
        var prefix = $"/apps/{moduleId}";

        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var remainder = path[prefix.Length..];
        if (remainder.Length == 0)
        {
            remainder = "/";
        }
        else if (remainder[0] != '/')
        {
            // "/apps/dotnetcloud.filesx" must not be treated as "/apps/dotnetcloud.files".
            return false;
        }

        request.PathBase = new PathString(path[..prefix.Length]);
        request.Path = new PathString(remainder);
        return true;
    }
}

/// <summary>
/// Route constraint that only matches reverse-DNS module ids.
/// </summary>
/// <remarks>
/// Same shape as the manifest validator's id rule. Requiring at least one dot is what keeps
/// <c>/apps/files</c> (a first-party Blazor page) out of the module app proxy.
/// </remarks>
internal sealed partial class ModuleIdRouteConstraint : IRouteConstraint
{
    /// <inheritdoc />
    public bool Match(
        HttpContext? httpContext,
        IRouter? route,
        string routeKey,
        RouteValueDictionary values,
        RouteDirection routeDirection)
    {
        ArgumentNullException.ThrowIfNull(routeKey);
        ArgumentNullException.ThrowIfNull(values);

        return values.TryGetValue(routeKey, out var value)
            && value is string moduleId
            && IsValidModuleId(moduleId);
    }

    /// <summary>
    /// Validates a module id: lowercase reverse-DNS, at least one dot, no leading/trailing dashes.
    /// </summary>
    /// <param name="moduleId">The candidate id.</param>
    /// <returns><see langword="true"/> when the id is well formed.</returns>
    public static bool IsValidModuleId(string? moduleId) =>
        !string.IsNullOrEmpty(moduleId)
        && moduleId.Length <= 200
        && ModuleIdPattern().IsMatch(moduleId);

    [System.Text.RegularExpressions.GeneratedRegex(
        "^[a-z0-9](?:[a-z0-9-]*[a-z0-9])?(?:\\.[a-z0-9](?:[a-z0-9-]*[a-z0-9])?)+$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex ModuleIdPattern();
}

/// <summary>
/// Transformer for module UI requests: drops the browser's credentials, injects the core-signed
/// end-user assertion, and normalizes the module's response headers.
/// </summary>
/// <remarks>
/// The assertion is the same token type the REST API proxy mints — audience-bound to the module and
/// valid for 60 seconds — with the operation set to <c>ui</c> (or <c>ui-read</c> for a read-scoped
/// embed) so a module can tell UI-originated context apart from an API-proxied call. Anonymous
/// share frames instead receive a read-only <c>X-Dnc-Anonymous-Share</c> assertion and no user
/// assertion. No cookie ever reaches the module.
/// </remarks>
internal sealed class ModuleAppProxyTransformer : HttpTransformer
{
    /// <summary>Request headers that must never reach a module UI backend.</summary>
    internal static readonly string[] StrippedRequestHeaders =
    [
        "Cookie",
        "Cookie2",
        "Authorization",
        "Proxy-Authorization",
        ModuleIdentityMetadata.UserAssertionHeader,
        ModuleIdentityMetadata.AnonymousShareAssertionHeader,
        ModuleIdentityMetadata.ModuleIdHeader,
        ModuleIdentityMetadata.ModuleTokenHeader,
        "X-Forwarded-User",
        // Client-supplied forwarding headers are dropped before the core adds its own values,
        // otherwise the module sees two values and could trust the wrong one.
        "X-Forwarded-Proto",
        "X-Forwarded-Host",
        "X-Forwarded-For",
        // The frame ticket is a credential for the core proxy only; a module never sees it.
        ModuleAppProxy.FrameTicketHeader,
    ];

    private readonly string _moduleId;
    private readonly ModuleAssertionKeyRing _assertionKeyRing;

    /// <summary>
    /// Initializes a new instance of the <see cref="ModuleAppProxyTransformer"/> class.
    /// </summary>
    /// <param name="moduleId">The module the proxied request belongs to.</param>
    /// <param name="assertionKeyRing">The core's assertion signer.</param>
    public ModuleAppProxyTransformer(string moduleId, ModuleAssertionKeyRing assertionKeyRing)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        ArgumentNullException.ThrowIfNull(assertionKeyRing);

        _moduleId = moduleId;
        _assertionKeyRing = assertionKeyRing;
    }

    /// <inheritdoc />
    public override async ValueTask TransformRequestAsync(
        HttpContext httpContext,
        HttpRequestMessage proxyRequest,
        string destinationPrefix,
        CancellationToken cancellationToken)
    {
        await base.TransformRequestAsync(httpContext, proxyRequest, destinationPrefix, cancellationToken);

        // The browser's core session must not be replayed to the module. The module learns who the
        // user is only from the assertion below, and that assertion is bound to this module.
        foreach (var header in StrippedRequestHeaders)
        {
            proxyRequest.Headers.Remove(header);
        }

        proxyRequest.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");
        proxyRequest.Headers.TryAddWithoutValidation("X-Forwarded-Host", httpContext.Request.Host.Value);

        if (string.Equals(
                httpContext.User?.Identity?.AuthenticationType,
                ModuleAppProxy.ShareTicketAuthType,
                StringComparison.Ordinal))
        {
            var shareId = httpContext.User?.FindFirst(ModuleAppProxy.ShareIdClaim)?.Value;
            var resourceId = httpContext.User?.FindFirst(ModuleAppProxy.ShareResourceClaim)?.Value;
            var shareScope = httpContext.User?.FindFirst(ModuleAppProxy.ShareScopeClaim)?.Value;

            if (Guid.TryParse(shareId, out var parsedShareId)
                && parsedShareId != Guid.Empty
                && resourceId is { Length: > 0 }
                && shareScope is { Length: > 0 }
                && string.Equals(shareScope, ModuleShareScopes.Viewer, StringComparison.OrdinalIgnoreCase))
            {
                var anonymousAssertion = _assertionKeyRing.MintAnonymousShare(
                    parsedShareId,
                    _moduleId,
                    resourceId,
                    shareScope);
                proxyRequest.Headers.TryAddWithoutValidation(
                    ModuleIdentityMetadata.AnonymousShareAssertionHeader,
                    anonymousAssertion);
            }

            return;
        }

        var userId = httpContext.User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
            ?? httpContext.User?.FindFirst("sub")?.Value;

        if (Guid.TryParse(userId, out var parsedUserId) && parsedUserId != Guid.Empty)
        {
            var scope = httpContext.User?.FindFirst(ModuleAppProxy.FrameTicketScopeClaim)?.Value;
            var operation = string.Equals(scope, ModuleFrameTicketService.ReadScope, StringComparison.OrdinalIgnoreCase)
                ? ModuleAppProxy.UiReadOperation
                : ModuleAppProxy.UiOperation;
            var assertion = _assertionKeyRing.Mint(parsedUserId, _moduleId, operation);
            proxyRequest.Headers.TryAddWithoutValidation(
                ModuleIdentityMetadata.UserAssertionHeader, assertion);
        }
    }

    /// <inheritdoc />
    public override async ValueTask<bool> TransformResponseAsync(
        HttpContext httpContext,
        HttpResponseMessage? proxyResponse,
        CancellationToken cancellationToken)
    {
        // Applied BEFORE the base transform: the base implementation copies the response headers,
        // so editing proxyResponse.Headers afterwards changes nothing the browser ever sees (that
        // ordering is why a frame's API responses carried no Access-Control-Allow-Origin and the
        // module UI reported "Could not reach the module" while the module had already answered 200).
        // The core-wide security-header middleware writes X-Frame-Options and its own CSP before this
        // handler runs, and the base transform *adds* headers instead of replacing them, so those
        // values survived beside the module policy's own. X-Frame-Options: SAMEORIGIN is fatal for a
        // module frame: it is served without allow-same-origin, so its document has an opaque origin
        // and the browser aborts the navigation (ERR_ABORTED) - every module app and Home widget
        // stopped loading, showing "The app did not respond". The module policy owns these headers,
        // so drop the core's copies first.
        foreach (var name in ModuleAppResponsePolicy.StrippedResponseHeaders)
        {
            httpContext.Response.Headers.Remove(name);
        }

        if (proxyResponse is not null)
        {
            // Applied here rather than in OnStarting: the module's own Set-Cookie / CSP headers must
            // be gone before anything (including the core's security-header middleware) reads them.
            ModuleAppResponsePolicy.Apply(
                proxyResponse.Headers,
                proxyResponse.Content?.Headers.ContentType?.MediaType);
        }

        return await base.TransformResponseAsync(httpContext, proxyResponse, cancellationToken);
    }
}

/// <summary>
/// Response header policy for the module UI plane.
/// </summary>
/// <remarks>
/// A module must not be able to set cookies on the core origin (that would let it act as the user
/// on core endpoints), and it must not be able to relax the framing/CSP rules that keep its own
/// document inside the core's sandbox boundary. Everything framing-related is therefore replaced,
/// not merged.
/// </remarks>
internal static class ModuleAppResponsePolicy
{
    /// <summary>The CSP applied to every module UI response.</summary>
    /// <remarks>
    /// <para>
    /// <c>base-uri</c> cannot be <c>'none'</c> (or <c>'self'</c>) here. A frame is served without
    /// <c>allow-same-origin</c>, so its document has an opaque origin — which matches neither
    /// <c>'none'</c> nor <c>'self'</c> — and an opaque-origin document reports its base URL as
    /// <c>about:blank</c>. A Blazor WebAssembly app resolves its own bootstrap
    /// (<c>import("./dotnet.js")</c>) against that base URL, so blocking <c>&lt;base&gt;</c> leaves the
    /// app permanently on its "loading" markup. Allowing a base URL adds no capability: the frame is
    /// already sandboxed, the policy sets no <c>script-src</c>, and the module owns its whole document
    /// anyway.
    /// </para>
    /// </remarks>
    internal const string ContentSecurityPolicy =
        "frame-ancestors 'self'; base-uri *; object-src 'none'; form-action 'self'";

    /// <summary>
    /// The origin a sandboxed module frame reports. The frame is served without
    /// <c>allow-same-origin</c>, so the browser gives its document an opaque origin and serializes it
    /// as the string <c>null</c> in <c>Origin</c> and <c>Access-Control-Allow-Origin</c>.
    /// </summary>
    internal const string CrossOriginFrameOrigin = "null";

    /// <summary>Methods a module UI may use from its frame.</summary>
    internal const string PreflightAllowedMethods = "GET, POST, PUT, PATCH, DELETE, OPTIONS";

    /// <summary>Request headers a module UI may send from its frame.</summary>
    /// <remarks>
    /// The SignalR client adds <c>X-SignalR-User-Agent</c> and <c>X-Requested-With: XMLHttpRequest</c> to
    /// its negotiate request. Without both in this list the browser's preflight for a module-hosted hub
    /// is refused, and every framed module hub fails to connect before it starts.
    /// </remarks>
    internal const string PreflightAllowedHeaders =
        "Content-Type, Accept, " + ModuleAppProxy.FrameTicketHeader
        + ", X-SignalR-User-Agent, X-Requested-With";

    /// <summary>How long a browser may cache the preflight answer.</summary>
    internal const string PreflightMaxAgeSeconds = "600";

    /// <summary>Response headers the frame's JavaScript is allowed to read.</summary>
    /// <remarks>
    /// The frame's origin is opaque, so every call it makes is cross-origin and the browser exposes
    /// only the CORS-safelisted response headers unless the rest are named here. The module SDK reads
    /// the missing consent scopes from <c>consent-scopes</c> (and the stable failure code from
    /// <c>error-code</c>); without the exposure <c>headers.get()</c> returned null, the SDK fell back to
    /// <c>profile</c> — a scope the module had not declared — and the shell answered "Could not record
    /// the permission" to a consent request the user had already approved.
    /// </remarks>
    internal const string ExposedResponseHeaders = "error-code, consent-scopes";

    /// <summary>The <c>Referrer-Policy</c> applied to every module UI response.</summary>
    internal const string ReferrerPolicy = "no-referrer";

    /// <summary>Response headers removed from every module UI response.</summary>
    internal static readonly string[] StrippedResponseHeaders =
    [
        "Set-Cookie",
        "Set-Cookie2",
        "Server",
        "X-Powered-By",
        "X-AspNet-Version",
        "X-Frame-Options",
        "Content-Security-Policy",
        "Content-Security-Policy-Report-Only",
        "X-Content-Security-Policy",
    ];

    /// <summary>
    /// Applies the policy to a proxied response.
    /// </summary>
    /// <param name="headers">The module's response headers.</param>
    /// <param name="contentType">
    /// The response media type. Content headers live on <c>HttpContent.Headers</c>, so the caller
    /// passes it in explicitly.
    /// </param>
    public static void Apply(HttpResponseHeaders headers, string? contentType = null)
    {
        ArgumentNullException.ThrowIfNull(headers);

        foreach (var name in StrippedResponseHeaders)
        {
            headers.Remove(name);
        }

        headers.TryAddWithoutValidation("Content-Security-Policy", ContentSecurityPolicy);
        headers.TryAddWithoutValidation("X-Content-Type-Options", "nosniff");
        headers.TryAddWithoutValidation("Referrer-Policy", ReferrerPolicy);
        ApplyCors(headers);

        if (IsHtmlDocument(contentType))
        {
            // A module update replaces the markup behind the same URL; a cached document would
            // keep an old build mounted in every open frame.
            headers.CacheControl = new CacheControlHeaderValue
            {
                NoStore = true,
                NoCache = true,
                MustRevalidate = true,
            };
        }
    }

    private static bool IsHtmlDocument(string? contentType) =>
        contentType is not null
        && contentType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Allows the sandboxed frame to read its own module's API responses.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The frame is authenticated by the <c>dnc-frame-ticket</c> header (or the share assertion),
    /// never by a cookie, so credentialed CORS mode is neither needed nor advertised: combining
    /// <c>Access-Control-Allow-Origin: null</c> with <c>Access-Control-Allow-Credentials: true</c> is
    /// a documented CORS anti-pattern. Same-origin cookie requests are not CORS at all.
    /// </para>
    /// <para>
    /// A third-party page cannot exploit the <c>null</c> origin: its requests to the core origin
    /// are cross-site, carry no ticket or session cookie, and the proxy answers 401.
    /// </para>
    /// </remarks>
    public static void ApplyCors(HttpResponseHeaders headers)
    {
        ArgumentNullException.ThrowIfNull(headers);

        headers.Remove("Access-Control-Allow-Origin");
        headers.Remove("Access-Control-Allow-Credentials");
        headers.Remove("Access-Control-Expose-Headers");
        headers.TryAddWithoutValidation("Access-Control-Allow-Origin", CrossOriginFrameOrigin);
        headers.TryAddWithoutValidation("Access-Control-Expose-Headers", ExposedResponseHeaders);
    }

    /// <summary>
    /// Answers a CORS preflight for a module app route.
    /// </summary>
    /// <param name="headers">The preflight response headers.</param>
    public static void ApplyPreflight(HttpResponseHeaders headers)
    {
        ApplyCors(headers);

        headers.TryAddWithoutValidation("Access-Control-Allow-Methods", PreflightAllowedMethods);
        headers.TryAddWithoutValidation("Access-Control-Allow-Headers", PreflightAllowedHeaders);
        headers.TryAddWithoutValidation("Access-Control-Max-Age", PreflightMaxAgeSeconds);
    }

    /// <summary>
    /// Answers a CORS preflight for a module app route on the inbound response.
    /// </summary>
    /// <param name="headers">The ASP.NET Core response headers.</param>
    public static void ApplyPreflight(IHeaderDictionary headers)
    {
        ArgumentNullException.ThrowIfNull(headers);

        headers.Remove("Access-Control-Allow-Origin");
        headers.Remove("Access-Control-Allow-Credentials");
        headers["Access-Control-Allow-Origin"] = CrossOriginFrameOrigin;
        headers["Access-Control-Allow-Methods"] = PreflightAllowedMethods;
        headers["Access-Control-Allow-Headers"] = PreflightAllowedHeaders;
        headers["Access-Control-Max-Age"] = PreflightMaxAgeSeconds;
    }
}

/// <summary>
/// Wraps a response body and fails the write that would exceed a byte cap.
/// </summary>
/// <remarks>
/// Module UIs are plain HTTP apps, so a single unbounded response (a runaway generator, a huge
/// export) would otherwise be streamed straight through the core's memory budget. The cap itself is
/// resolved lazily, because it depends on the content type the module returned — a media or archive
/// response is allowed to be large.
/// </remarks>
internal sealed class CappedResponseStream : Stream
{
    private readonly Stream _inner;
    private readonly Func<long> _resolveMaxBytes;
    private long _maxBytes;
    private long _written;

    /// <summary>
    /// Initializes a new instance of the <see cref="CappedResponseStream"/> class.
    /// </summary>
    /// <param name="inner">The destination stream.</param>
    /// <param name="maxBytes">The maximum number of bytes written before the stream faults.</param>
    public CappedResponseStream(Stream inner, long maxBytes)
        : this(inner, () => maxBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="CappedResponseStream"/> class with a cap that is
    /// resolved on the first write.
    /// </summary>
    /// <param name="inner">The destination stream.</param>
    /// <param name="resolveMaxBytes">Resolves the cap once the response content type is known.</param>
    public CappedResponseStream(Stream inner, Func<long> resolveMaxBytes)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(resolveMaxBytes);

        _inner = inner;
        _resolveMaxBytes = resolveMaxBytes;
    }

    /// <summary>Gets the number of bytes written so far.</summary>
    public long BytesWritten => _written;

    /// <inheritdoc />
    public override bool CanRead => false;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override bool CanWrite => true;

    /// <inheritdoc />
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Position
    {
        get => _written;
        set => throw new NotSupportedException();
    }

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) =>
        WriteCore(buffer.AsSpan(offset, count));

    /// <inheritdoc />
    public override void Write(ReadOnlySpan<byte> buffer) => WriteCore(buffer);

    /// <inheritdoc />
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <inheritdoc />
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        EnsureCapacity(buffer.Length);
        return _inner.WriteAsync(buffer, cancellationToken);
    }

    /// <inheritdoc />
    public override void Flush() => _inner.Flush();

    /// <inheritdoc />
    public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    private void WriteCore(ReadOnlySpan<byte> buffer)
    {
        EnsureCapacity(buffer.Length);
        _inner.Write(buffer);
    }

    private void EnsureCapacity(int count)
    {
        if (_maxBytes == 0)
        {
            _maxBytes = _resolveMaxBytes();

            if (_maxBytes <= 0)
            {
                _maxBytes = MaxResponseCapFallback;
            }
        }

        if (_written + count > _maxBytes)
        {
            throw new IOException(
                $"Module UI response exceeded the {_maxBytes} byte limit.");
        }

        _written += count;
    }

    /// <summary>Cap used when the resolver returns a non-positive value.</summary>
    private const long MaxResponseCapFallback = ModuleAppProxy.MaxResponseBytes;
}
