using System.Security.Cryptography;
using System.Text;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Modules;
using DotNetCloud.Core.Errors;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.ShareLinks;
using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.Core.Modules.Ui;
using DotNetCloud.Core.Server.ModuleLoading;
using DotNetCloud.Core.Server.Proxy;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Server.Services;

/// <summary>
/// Issues, validates, rotates and revokes opaque read-only module share links.
/// </summary>
internal sealed class ModuleShareLinkService : IModuleShareLinkService
{
    internal const int TokenBytes = 32;
    internal const int MaxResourceIdLength = 200;
    internal static readonly TimeSpan MaxLifetime = TimeSpan.FromDays(365);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IModuleManifestRegistry _manifests;
    private readonly ModuleFrameTicketService _frameTickets;
    private readonly ModuleShareLinkRateLimiter _rateLimiter;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ModuleShareLinkService> _logger;
    private readonly IHttpContextAccessor? _httpContextAccessor;

    /// <summary>Initializes a new instance of the <see cref="ModuleShareLinkService"/> class.</summary>
    public ModuleShareLinkService(
        IServiceScopeFactory scopeFactory,
        IModuleManifestRegistry manifests,
        ModuleFrameTicketService frameTickets,
        ModuleShareLinkRateLimiter rateLimiter,
        TimeProvider timeProvider,
        ILogger<ModuleShareLinkService> logger,
        IHttpContextAccessor? httpContextAccessor = null)
    {
        _scopeFactory = scopeFactory;
        _manifests = manifests;
        _frameTickets = frameTickets;
        _rateLimiter = rateLimiter;
        _timeProvider = timeProvider;
        _logger = logger;
        _httpContextAccessor = httpContextAccessor;
    }

    /// <inheritdoc />
    public async Task<ModuleShareLinkCreated> CreateAsync(
        string moduleId,
        string resourceId,
        Guid createdByUserId,
        DateTimeOffset? expiresAt = null,
        CancellationToken cancellationToken = default)
    {
        var safeModuleId = ValidateModuleId(moduleId);
        var safeResourceId = ValidateResourceId(resourceId);

        if (createdByUserId == Guid.Empty)
        {
            throw new ValidationException("createdByUserId", "A share link needs an acting user.");
        }

        var now = _timeProvider.GetUtcNow();
        DateTime? expiresUtc = null;
        if (expiresAt.HasValue)
        {
            if (expiresAt.Value <= now)
            {
                throw new ValidationException("expiresAt", "Share link expiry must be in the future.");
            }

            if (expiresAt.Value - now > MaxLifetime)
            {
                throw new ValidationException("expiresAt", "Share link expiry may not exceed 365 days.");
            }

            expiresUtc = expiresAt.Value.UtcDateTime;
        }

        var rawToken = GenerateToken();
        var link = new ModuleShareLink
        {
            Id = Guid.CreateVersion7(),
            TokenHash = HashToken(rawToken),
            ModuleId = safeModuleId,
            ResourceId = safeResourceId,
            Scope = ModuleShareScopes.Viewer,
            CreatedByUserId = createdByUserId,
            IssuedAtUtc = now.UtcDateTime,
            ExpiresAtUtc = expiresUtc,
            Rotation = 0,
        };

        using (var scope = _scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
            db.ModuleShareLinks.Add(link);
            await db.SaveChangesAsync(cancellationToken);

            await AuditAsync(
                scope,
                createdByUserId,
                AuditAction.Share,
                link.Id,
                $"Created read-only anonymous share link for module {safeModuleId}.",
                cancellationToken);
        }

        _logger.LogInformation(
            "Anonymous share link {ShareId} created for module {ModuleId}",
            link.Id,
            LogSanitizer.Sanitize(safeModuleId));

        return ToCreated(link, rawToken);
    }

    /// <inheritdoc />
    public async Task<ModuleShareLinkValidationResult> ValidateAsync(
        string? rawToken,
        CancellationToken cancellationToken = default)
    {
        if (!IsWellFormedToken(rawToken))
        {
            return new ModuleShareLinkValidationResult { Status = ModuleShareLinkValidationStatus.Invalid };
        }

        var hash = HashToken(rawToken!);
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var link = await db.ModuleShareLinks
            .AsNoTracking()
            .FirstOrDefaultAsync(row => row.TokenHash == hash, cancellationToken);

        if (link is null)
        {
            return new ModuleShareLinkValidationResult { Status = ModuleShareLinkValidationStatus.Invalid };
        }

        if (link.RevokedAtUtc is not null)
        {
            return new ModuleShareLinkValidationResult { Status = ModuleShareLinkValidationStatus.Revoked };
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        if (link.ExpiresAtUtc.HasValue && link.ExpiresAtUtc.Value <= now)
        {
            return new ModuleShareLinkValidationResult { Status = ModuleShareLinkValidationStatus.Expired };
        }

        if (!string.Equals(link.Scope, ModuleShareScopes.Viewer, StringComparison.Ordinal))
        {
            return new ModuleShareLinkValidationResult { Status = ModuleShareLinkValidationStatus.Invalid };
        }

        return new ModuleShareLinkValidationResult
        {
            Status = ModuleShareLinkValidationStatus.Valid,
            Claims = ToClaims(link),
        };
    }

    /// <inheritdoc />
    public async Task<ModuleShareViewerSession?> CreateViewerSessionAsync(
        string? rawToken,
        CancellationToken cancellationToken = default)
    {
        var clientKey = ResolveClientKey();

        // Pre-validation: cap token resolution attempts per client before any database lookup so
        // anonymous traffic cannot drive unbounded ModuleShareLinks queries.
        if (!_rateLimiter.TryAcquire($"share-resolve:{clientKey}"))
        {
            return null;
        }

        var validation = await ValidateAsync(rawToken, cancellationToken);
        if (!validation.IsValid || validation.Claims is null)
        {
            return null;
        }

        var claims = validation.Claims;
        if (RequiredModules.IsRequired(claims.ModuleId))
        {
            return null;
        }

        // Viewer bucket is partitioned per client as well as per share so one flooding viewer
        // cannot exhaust the share's allowance for everyone else.
        if (!_rateLimiter.TryAcquire($"share:{claims.ShareId:N}:{clientKey}"))
        {
            _logger.LogWarning(
                "Anonymous share link {ShareId} exceeded its public rate limit",
                claims.ShareId);
            return null;
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var status = await db.InstalledModules
            .AsNoTracking()
            .Where(module => module.ModuleId == claims.ModuleId)
            .Select(module => module.Status)
            .FirstOrDefaultAsync(cancellationToken);

        if (!string.Equals(status, "Enabled", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var manifest = _manifests.GetManifest(claims.ModuleId);
        if (manifest?.Ui is null || !string.Equals(manifest.Ui.Type, "iframe", StringComparison.Ordinal))
        {
            return null;
        }

        var path = ResolveViewerPath(manifest, claims.ResourceId);
        if (path is null)
        {
            return null;
        }

        var ticket = _frameTickets.IssueShare(
            claims.ShareId,
            claims.ModuleId,
            claims.ResourceId,
            claims.Scope,
            claims.ExpiresAtUtc.HasValue
                ? new DateTimeOffset(DateTime.SpecifyKind(claims.ExpiresAtUtc.Value, DateTimeKind.Utc))
                : null,
            claims.Rotation);

        var url = ModuleAppUrls.EntryUrl(claims.ModuleId, path);
        if (url.Length == 0)
        {
            return null;
        }

        var separator = url.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        var frameUrl = $"{url}{separator}dncTicket={Uri.EscapeDataString(ticket)}";

        return new ModuleShareViewerSession
        {
            Claims = claims,
            ModuleName = string.IsNullOrWhiteSpace(manifest.Name) ? claims.ModuleId : manifest.Name,
            FrameUrl = frameUrl,
            Title = null,
        };
    }

    /// <inheritdoc />
    public async Task<bool> RevokeAsync(
        Guid shareId,
        string moduleId,
        Guid actingUserId,
        CancellationToken cancellationToken = default)
    {
        if (shareId == Guid.Empty || actingUserId == Guid.Empty)
        {
            return false;
        }

        var safeModuleId = ValidateModuleId(moduleId);

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var link = await db.ModuleShareLinks
            .FirstOrDefaultAsync(
                row => row.Id == shareId
                       && row.ModuleId == safeModuleId
                       && row.CreatedByUserId == actingUserId,
                cancellationToken);

        if (link is null)
        {
            return false;
        }

        if (link.RevokedAtUtc is null)
        {
            link.RevokedAtUtc = _timeProvider.GetUtcNow().UtcDateTime;
            link.RevokedByUserId = actingUserId;
            await db.SaveChangesAsync(cancellationToken);
            await AuditAsync(
                scope,
                actingUserId,
                AuditAction.Unshare,
                link.Id,
                $"Revoked anonymous share link for module {safeModuleId}.",
                cancellationToken);
        }

        return true;
    }

    /// <inheritdoc />
    public async Task<ModuleShareLinkCreated?> RotateAsync(
        Guid shareId,
        string moduleId,
        Guid actingUserId,
        CancellationToken cancellationToken = default)
    {
        if (shareId == Guid.Empty || actingUserId == Guid.Empty)
        {
            return null;
        }

        var safeModuleId = ValidateModuleId(moduleId);

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var link = await db.ModuleShareLinks
            .FirstOrDefaultAsync(
                row => row.Id == shareId
                       && row.ModuleId == safeModuleId
                       && row.CreatedByUserId == actingUserId,
                cancellationToken);

        if (link is null || link.RevokedAtUtc is not null)
        {
            return null;
        }

        var now = _timeProvider.GetUtcNow();
        if (link.ExpiresAtUtc.HasValue && link.ExpiresAtUtc.Value <= now.UtcDateTime)
        {
            return null;
        }

        var rawToken = GenerateToken();
        link.TokenHash = HashToken(rawToken);
        link.Rotation++;
        link.IssuedAtUtc = now.UtcDateTime;
        await db.SaveChangesAsync(cancellationToken);

        await AuditAsync(
            scope,
            actingUserId,
            AuditAction.Update,
            link.Id,
            $"Rotated anonymous share link token for module {safeModuleId}.",
            cancellationToken);

        return ToCreated(link, rawToken);
    }

    /// <inheritdoc />
    public async Task<int> RevokeAllForUserAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty)
        {
            return 0;
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var links = await db.ModuleShareLinks
            .Where(row => row.CreatedByUserId == userId && row.RevokedAtUtc == null)
            .ToListAsync(cancellationToken);

        foreach (var link in links)
        {
            link.RevokedAtUtc = now;
            link.RevokedByUserId = userId;
        }

        if (links.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return links.Count;
    }

    /// <inheritdoc />
    public async Task<int> RevokeAllForModuleAsync(string moduleId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(moduleId))
        {
            return 0;
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var links = await db.ModuleShareLinks
            .Where(row => row.ModuleId == moduleId && row.RevokedAtUtc == null)
            .ToListAsync(cancellationToken);

        foreach (var link in links)
        {
            link.RevokedAtUtc = now;
        }

        if (links.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return links.Count;
    }

    internal static string GenerateToken()
    {
        Span<byte> bytes = stackalloc byte[TokenBytes];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    internal static string HashToken(string rawToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken))).ToLowerInvariant();

    private static bool IsWellFormedToken(string? rawToken)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return false;
        }

        var token = rawToken.Trim();
        if (token.Length is < 40 or > 64)
        {
            return false;
        }

        foreach (var ch in token)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_'))
            {
                return false;
            }
        }

        return true;
    }

    private static string ValidateModuleId(string moduleId)
    {
        if (string.IsNullOrWhiteSpace(moduleId) || moduleId.Length > 200
            || moduleId.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch)))
        {
            throw new ValidationException("moduleId", "moduleId must be a valid module identifier.");
        }

        return moduleId.Trim();
    }

    private static string ValidateResourceId(string resourceId)
    {
        if (string.IsNullOrWhiteSpace(resourceId))
        {
            throw new ValidationException("resourceId", "resourceId is required.");
        }

        var cleaned = resourceId.Trim();
        if (cleaned.Length > MaxResourceIdLength || cleaned.Any(char.IsControl))
        {
            throw new ValidationException(
                "resourceId",
                $"resourceId must be at most {MaxResourceIdLength} printable characters.");
        }

        return cleaned;
    }

    private static ModuleShareLinkClaims ToClaims(ModuleShareLink link) => new()
    {
        ShareId = link.Id,
        ModuleId = link.ModuleId,
        ResourceId = link.ResourceId,
        Scope = link.Scope,
        IssuedAtUtc = DateTime.SpecifyKind(link.IssuedAtUtc, DateTimeKind.Utc),
        ExpiresAtUtc = link.ExpiresAtUtc.HasValue
            ? DateTime.SpecifyKind(link.ExpiresAtUtc.Value, DateTimeKind.Utc)
            : null,
        Rotation = link.Rotation,
    };

    private static ModuleShareLinkCreated ToCreated(ModuleShareLink link, string rawToken) => new()
    {
        ShareId = link.Id,
        ModuleId = link.ModuleId,
        ResourceId = link.ResourceId,
        Scope = link.Scope,
        Token = rawToken,
        RelativeUrl = $"/s/{rawToken}",
        IssuedAtUtc = DateTime.SpecifyKind(link.IssuedAtUtc, DateTimeKind.Utc),
        ExpiresAtUtc = link.ExpiresAtUtc.HasValue
            ? DateTime.SpecifyKind(link.ExpiresAtUtc.Value, DateTimeKind.Utc)
            : null,
    };

    private string ResolveClientKey()
    {
        var address = _httpContextAccessor?.HttpContext?.Connection.RemoteIpAddress;
        return address is null ? "unknown" : address.ToString();
    }

    private static string? ResolveViewerPath(ModuleManifestData manifest, string resourceId)
    {
        ManifestEmbed? embed = null;
        if (manifest.Embeds.Count > 0)
        {
            embed = manifest.Embeds.FirstOrDefault(candidate =>
                        string.Equals(candidate.Id, "board", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(candidate.Id, "viewer", StringComparison.OrdinalIgnoreCase))
                    ?? manifest.Embeds[0];
        }

        if (embed is not null)
        {
            try
            {
                return ModuleTemplatePath.Expand(embed.Path, resourceId);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        var handler = manifest.FileHandlers.FirstOrDefault();
        if (handler is not null)
        {
            try
            {
                return ModuleTemplatePath.Expand(handler.OpenPath, resourceId);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        return ModuleAppUrls.NormalizeEntryPath(manifest.Ui?.EntryPath);
    }

    private static async Task AuditAsync(
        IServiceScope scope,
        Guid actingUserId,
        AuditAction action,
        Guid entityId,
        string description,
        CancellationToken cancellationToken)
    {
        var audit = scope.ServiceProvider.GetService<IAuditLogger>();
        if (audit is null)
        {
            return;
        }

        await audit.LogAsync(
            new AuditEntry
            {
                Caller = new CallerContext(actingUserId, Array.Empty<string>(), CallerType.User),
                ModuleId = "core",
                Action = action,
                EntityType = nameof(ModuleShareLink),
                EntityId = entityId,
                Description = description,
            },
            cancellationToken);
    }
}
