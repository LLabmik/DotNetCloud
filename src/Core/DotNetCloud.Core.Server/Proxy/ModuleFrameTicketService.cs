using System.Globalization;
using System.Text.Json;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.ShareLinks;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;

namespace DotNetCloud.Core.Server.Proxy;

/// <summary>
/// The validated payload of a short-lived anonymous-share frame ticket.
/// </summary>
internal sealed record ModuleShareFrameTicket(
    Guid ShareId,
    string ModuleId,
    string ResourceId,
    string Scope,
    DateTimeOffset ExpiresAt,
    int Rotation);

/// <summary>
/// Mints and verifies the ticket a sandboxed module UI uses to reach the core proxy
/// (see <see cref="IModuleFrameTickets"/> for why a session cookie cannot work there).
/// </summary>
/// <remarks>
/// Payload is <c>{userId}|{moduleId}|{expiresUnixSeconds}</c>, protected with the core key ring. The
/// module id is part of the protected payload <b>and</b> is re-checked against the route, so a ticket
/// minted for one module cannot be replayed against another module's proxy path.
/// </remarks>
internal sealed class ModuleFrameTicketService : IModuleFrameTickets
{
    /// <summary>DataProtection purpose for frame tickets.</summary>
    internal const string Purpose = "DotNetCloud.ModuleUi.FrameTicket";

    /// <summary>DataProtection purpose for anonymous-share frame tickets.</summary>
    internal const string ShareTicketPurpose = "DotNetCloud.ModuleShare.FrameTicket";

    /// <summary>How long an anonymous-share frame ticket stays valid.</summary>
    internal static readonly TimeSpan ShareTicketLifetime = TimeSpan.FromMinutes(15);

    /// <summary>How long a mobile direct-editing ticket stays valid.</summary>
    internal static readonly TimeSpan DirectEditingLifetime = TimeSpan.FromMinutes(15);

    /// <summary>Default ticket scope (normal interactive module UI).</summary>
    internal const string DefaultScope = DotNetCloud.Core.Modules.Ui.ModuleFrameScopes.Ui;

    /// <summary>Read-only ticket scope used by embedded viewers.</summary>
    internal const string ReadScope = DotNetCloud.Core.Modules.Ui.ModuleFrameScopes.Read;

    /// <summary>How long a freshly issued ticket is valid.</summary>
    /// <remarks>
    /// One hour keeps a working session usable while bounding how long a URL that leaked into
    /// browser history or a proxy log remains a credential. Adoption also re-checks that the user
    /// is still active, so disabling an account takes effect within a minute even if the ticket has
    /// not expired. <c>Modules:Ui:FrameTicketMinutes</c> overrides it.
    /// </remarks>
    internal static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    /// <summary>
    /// How close to expiry a cached ticket may get before a new one is minted.
    /// </summary>
    /// <remarks>
    /// A ticket is a credential, but it is also embedded in an iframe's <c>src</c>. Minting a fresh
    /// string per call made that <c>src</c> change on every render - and a re-created component
    /// re-mints even when its own state is cached - so the browser restarted the frame navigation and
    /// aborted the in-flight load (<c>ERR_ABORTED</c>) before a cold WebAssembly bundle could boot.
    /// Re-using a ticket while it has time left keeps the frame URL stable.
    /// </remarks>
    private static readonly TimeSpan ReuseWindow = TimeSpan.FromMinutes(5);

    private readonly IDataProtector _protector;
    private readonly IDataProtector _shareProtector;
    private readonly TimeProvider _time;
    private readonly TimeSpan _lifetime;
    private readonly object _cacheGate = new();
    private readonly Dictionary<string, (string Ticket, DateTimeOffset ExpiresAt)> _issued = new(StringComparer.Ordinal);

    /// <summary>Initializes a new instance of the <see cref="ModuleFrameTicketService"/> class.</summary>
    /// <param name="protectionProvider">The core DataProtection provider.</param>
    /// <param name="time">Clock (injected so expiry is testable).</param>
    /// <param name="configuration">Optional configuration; reads <c>Modules:Ui:FrameTicketMinutes</c>.</param>
    public ModuleFrameTicketService(
        IDataProtectionProvider protectionProvider,
        TimeProvider time,
        IConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(protectionProvider);
        ArgumentNullException.ThrowIfNull(time);

        _shareProtector = protectionProvider.CreateProtector(ShareTicketPurpose);
        _protector = protectionProvider.CreateProtector(Purpose);
        _time = time;
        _lifetime = ReadLifetime(configuration);
    }

    private static TimeSpan ReadLifetime(IConfiguration? configuration)
    {
        if (configuration?["Modules:Ui:FrameTicketMinutes"] is { Length: > 0 } raw
            && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var minutes)
            && minutes > 0)
        {
            return TimeSpan.FromMinutes(minutes);
        }

        return Lifetime;
    }

    /// <inheritdoc />
    public string Issue(Guid userId, string moduleId) =>
        IssueScoped(userId, moduleId, DefaultScope);

    /// <inheritdoc />
    public string IssueScoped(Guid userId, string moduleId, string scope)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        if (userId == Guid.Empty)
        {
            throw new ArgumentException("A frame ticket needs a user.", nameof(userId));
        }

        var normalizedScope = string.IsNullOrWhiteSpace(scope)
            ? DefaultScope
            : new string(scope.Trim().ToLowerInvariant().Where(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_').ToArray());
        if (normalizedScope.Length == 0 || normalizedScope.Length > 32)
        {
            normalizedScope = DefaultScope;
        }

        var now = _time.GetUtcNow();
        var key = $"{userId:N}|{moduleId}|{normalizedScope}";

        lock (_cacheGate)
        {
            if (_issued.TryGetValue(key, out var cached) && cached.ExpiresAt - now > ReuseWindow)
            {
                return cached.Ticket;
            }
        }

        var expiresAt = now.Add(_lifetime);
        var ticket = _protector.Protect(string.Create(
            CultureInfo.InvariantCulture,
            $"{userId:N}|{moduleId}|{expiresAt.ToUnixTimeSeconds()}|{normalizedScope}"));

        lock (_cacheGate)
        {
            // Bounded: drop anything that can no longer be handed out before adding.
            if (_issued.Count > 512)
            {
                foreach (var stale in _issued.Where(entry => entry.Value.ExpiresAt - now <= ReuseWindow).ToList())
                {
                    _issued.Remove(stale.Key);
                }
            }

            _issued[key] = (ticket, expiresAt);
        }

        return ticket;
    }

    /// <summary>
    /// Verifies a ticket for a module.
    /// </summary>
    /// <param name="ticket">The ticket to verify.</param>
    /// <param name="moduleId">The module the request is routed to.</param>
    /// <param name="userId">The user the ticket stands for, when valid.</param>
    /// <returns><see langword="true"/> when the ticket is genuine, unexpired and for this module.</returns>
    internal bool TryValidate(string? ticket, string moduleId, out Guid userId) =>
        TryValidate(ticket, moduleId, out userId, out _);

    /// <summary>
    /// Verifies a ticket for a module and returns its scope.
    /// </summary>
    /// <param name="ticket">The ticket to verify.</param>
    /// <param name="moduleId">The module the request is routed to.</param>
    /// <param name="userId">The user the ticket stands for, when valid.</param>
    /// <param name="scope">The ticket scope (<c>ui</c> or <c>read</c>).</param>
    /// <returns><see langword="true"/> when the ticket is genuine, unexpired and for this module.</returns>
    internal bool TryValidate(string? ticket, string moduleId, out Guid userId, out string scope)
    {
        userId = Guid.Empty;
        scope = DefaultScope;

        if (string.IsNullOrWhiteSpace(ticket) || string.IsNullOrWhiteSpace(moduleId))
        {
            return false;
        }

        string payload;
        try
        {
            payload = _protector.Unprotect(ticket);
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or FormatException)
        {
            return false;
        }

        var parts = payload.Split('|');
        if (parts.Length is not (3 or 4)
            || !Guid.TryParseExact(parts[0], "N", out var parsedUser)
            || !string.Equals(parts[1], moduleId, StringComparison.OrdinalIgnoreCase)
            || !long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var expires))
        {
            return false;
        }

        if (_time.GetUtcNow().ToUnixTimeSeconds() >= expires)
        {
            return false;
        }

        userId = parsedUser;
        if (parts.Length == 4 && !string.IsNullOrWhiteSpace(parts[3]))
        {
            scope = parts[3];
        }

        return true;
    }

    /// <summary>
    /// Mints a short-lived interactive ticket for the mobile direct-editing deep link.
    /// </summary>
    /// <param name="userId">The authenticated user opening the editor.</param>
    /// <param name="moduleId">The module whose editor is opened.</param>
    /// <returns>The ticket and its expiry.</returns>
    internal (string Ticket, DateTimeOffset ExpiresAt) IssueDirectEditing(Guid userId, string moduleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        if (userId == Guid.Empty)
        {
            throw new ArgumentException("A direct-editing ticket needs a user.", nameof(userId));
        }

        var now = _time.GetUtcNow();
        var expiresAt = now.Add(DirectEditingLifetime);
        var ticket = _protector.Protect(string.Create(
            CultureInfo.InvariantCulture,
            $"{userId:N}|{moduleId}|{expiresAt.ToUnixTimeSeconds()}|{DefaultScope}"));

        return (ticket, expiresAt);
    }

    /// <summary>
    /// Mints a short-lived frame ticket representing a read-only anonymous share view.
    /// </summary>
    /// <param name="shareId">The share id.</param>
    /// <param name="moduleId">The module the frame is routed to.</param>
    /// <param name="resourceId">The module resource id.</param>
    /// <param name="scope">Viewer scope.</param>
    /// <param name="shareExpiresAt">Optional share expiry, capped into the ticket lifetime.</param>
    /// <param name="rotation">The link's rotation counter when the ticket was minted.</param>
    /// <returns>The opaque ticket value.</returns>
    internal string IssueShare(
        Guid shareId,
        string moduleId,
        string resourceId,
        string scope,
        DateTimeOffset? shareExpiresAt = null,
        int rotation = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceId);

        if (shareId == Guid.Empty)
        {
            throw new ArgumentException("A share frame ticket needs a share id.", nameof(shareId));
        }

        var now = _time.GetUtcNow();
        var expiresAt = now.Add(ShareTicketLifetime);
        if (shareExpiresAt is { } shareExpiry && shareExpiry < expiresAt)
        {
            expiresAt = shareExpiry;
        }

        var payload = JsonSerializer.Serialize(new
        {
            sid = shareId,
            mid = moduleId,
            rid = resourceId,
            scp = scope,
            exp = expiresAt.ToUnixTimeSeconds(),
            rot = rotation,
        });

        return _shareProtector.Protect(payload);
    }

    /// <summary>
    /// Verifies an anonymous-share frame ticket for a module.
    /// </summary>
    /// <param name="ticket">The ticket value.</param>
    /// <param name="moduleId">The module the request is routed to.</param>
    /// <param name="shareTicket">The validated share payload.</param>
    /// <returns><see langword="true"/> when the ticket is genuine, unexpired and for this module.</returns>
    internal bool TryValidateShare(
        string? ticket,
        string moduleId,
        out ModuleShareFrameTicket? shareTicket)
    {
        shareTicket = null;

        if (string.IsNullOrWhiteSpace(ticket) || string.IsNullOrWhiteSpace(moduleId))
        {
            return false;
        }

        string payload;
        try
        {
            payload = _shareProtector.Unprotect(ticket);
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or FormatException)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (!root.TryGetProperty("sid", out var sidElement)
                || !sidElement.TryGetGuid(out var shareId)
                || !root.TryGetProperty("mid", out var midElement)
                || !string.Equals(midElement.GetString(), moduleId, StringComparison.OrdinalIgnoreCase)
                || !root.TryGetProperty("rid", out var ridElement)
                || ridElement.GetString() is not { Length: > 0 } resourceId
                || !root.TryGetProperty("scp", out var scopeElement)
                || scopeElement.GetString() is not { Length: > 0 } scope
                || !string.Equals(scope, ModuleShareScopes.Viewer, StringComparison.OrdinalIgnoreCase)
                || !root.TryGetProperty("exp", out var expElement)
                || !expElement.TryGetInt64(out var expiresUnix)
                || !root.TryGetProperty("rot", out var rotElement)
                || !rotElement.TryGetInt32(out var rotation)
                || rotation < 0)
            {
                return false;
            }

            var expiresAt = DateTimeOffset.FromUnixTimeSeconds(expiresUnix);
            if (_time.GetUtcNow() >= expiresAt)
            {
                return false;
            }

            shareTicket = new ModuleShareFrameTicket(shareId, moduleId, resourceId, scope, expiresAt, rotation);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
