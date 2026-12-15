namespace DotNetCloud.Core.Modules.ShareLinks;

/// <summary>Scopes a module share link can grant.</summary>
public static class ModuleShareScopes
{
    /// <summary>Read-only viewer access. The only scope currently issued.</summary>
    public const string Viewer = "viewer";
}

/// <summary>
/// Validation outcome for an opaque module share token.
/// </summary>
public enum ModuleShareLinkValidationStatus
{
    /// <summary>The token is valid and active.</summary>
    Valid,

    /// <summary>The token is malformed or unknown.</summary>
    Invalid,

    /// <summary>The token has expired.</summary>
    Expired,

    /// <summary>The token has been revoked.</summary>
    Revoked,
}

/// <summary>Claims represented by a validated module share token.</summary>
public sealed record ModuleShareLinkClaims
{
    /// <summary>The share id recorded in the database and claim set.</summary>
    public required Guid ShareId { get; init; }

    /// <summary>The module that owns the referenced resource.</summary>
    public required string ModuleId { get; init; }

    /// <summary>The module's resource identifier (for example a board id).</summary>
    public required string ResourceId { get; init; }

    /// <summary>Read-only scope; currently <see cref="ModuleShareScopes.Viewer"/>.</summary>
    public required string Scope { get; init; }

    /// <summary>When the link was issued (UTC).</summary>
    public required DateTime IssuedAtUtc { get; init; }

    /// <summary>Optional expiry (UTC).</summary>
    public DateTime? ExpiresAtUtc { get; init; }

    /// <summary>The link's rotation counter at validation time.</summary>
    public int Rotation { get; init; }
}

/// <summary>Result of validating an opaque token.</summary>
public sealed record ModuleShareLinkValidationResult
{
    /// <summary>The validation status.</summary>
    public required ModuleShareLinkValidationStatus Status { get; init; }

    /// <summary>The claims when <see cref="Status"/> is valid.</summary>
    public ModuleShareLinkClaims? Claims { get; init; }

    /// <summary>Gets a value indicating whether the token is active.</summary>
    public bool IsValid => Status == ModuleShareLinkValidationStatus.Valid && Claims is not null;
}

/// <summary>A newly created or rotated share link. The raw token is returned once.</summary>
public sealed record ModuleShareLinkCreated
{
    /// <summary>The stable share id.</summary>
    public required Guid ShareId { get; init; }

    /// <summary>The owning module id.</summary>
    public required string ModuleId { get; init; }

    /// <summary>The module resource id.</summary>
    public required string ResourceId { get; init; }

    /// <summary>The granted scope.</summary>
    public required string Scope { get; init; }

    /// <summary>The opaque raw token; only its hash is stored.</summary>
    public required string Token { get; init; }

    /// <summary>Site-relative public URL under the core origin (<c>/s/{token}</c>).</summary>
    public required string RelativeUrl { get; init; }

    /// <summary>Issued time (UTC).</summary>
    public required DateTime IssuedAtUtc { get; init; }

    /// <summary>Optional expiry (UTC).</summary>
    public DateTime? ExpiresAtUtc { get; init; }
}

/// <summary>
/// A validated viewer session ready for the core <c>/s/{token}</c> page to frame.
/// </summary>
public sealed record ModuleShareViewerSession
{
    /// <summary>The validated token claims.</summary>
    public required ModuleShareLinkClaims Claims { get; init; }

    /// <summary>Human-readable module name.</summary>
    public required string ModuleName { get; init; }

    /// <summary>
    /// Site-relative module proxy URL including the short-lived anonymous share frame ticket.
    /// </summary>
    public required string FrameUrl { get; init; }

    /// <summary>Optional document title.</summary>
    public string? Title { get; init; }
}

/// <summary>
/// Core-issued, revocable read-only public share links for module-owned resources.
/// </summary>
/// <remarks>
/// The model deliberately separates <em>management</em> (module calls under a verified user
/// assertion) from <em>viewing</em> (anonymous <c>/s/{token}</c> requests that get a signed,
/// non-user assertion and no capability grants).
/// </remarks>
public interface IModuleShareLinkService
{
    /// <summary>Creates a new read-only share link for a module resource.</summary>
    /// <param name="moduleId">The authenticated module id.</param>
    /// <param name="resourceId">The module resource id (for example a board id).</param>
    /// <param name="createdByUserId">The acting user.</param>
    /// <param name="expiresAt">Optional bounded expiry.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The created link, including the raw token shown once.</returns>
    Task<ModuleShareLinkCreated> CreateAsync(
        string moduleId,
        string resourceId,
        Guid createdByUserId,
        DateTimeOffset? expiresAt = null,
        CancellationToken cancellationToken = default);

    /// <summary>Validates an opaque token and returns its status and claims.</summary>
    /// <param name="rawToken">The token from the public URL.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The validation result.</returns>
    Task<ModuleShareLinkValidationResult> ValidateAsync(
        string? rawToken,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Validates a token and builds the framed viewer session for the <c>/s/{token}</c> page.
    /// </summary>
    /// <param name="rawToken">The token from the public URL.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The viewer session, or <see langword="null"/> when the link is not usable.</returns>
    Task<ModuleShareViewerSession?> CreateViewerSessionAsync(
        string? rawToken,
        CancellationToken cancellationToken = default);

    /// <summary>Revokes a share link owned by the module and created by the acting user.</summary>
    /// <param name="shareId">The share id.</param>
    /// <param name="moduleId">The authenticated module id.</param>
    /// <param name="actingUserId">The acting user.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the link was found and revoked.</returns>
    Task<bool> RevokeAsync(
        Guid shareId,
        string moduleId,
        Guid actingUserId,
        CancellationToken cancellationToken = default);

    /// <summary>Rotates the token of a share link, invalidating the previous token.</summary>
    /// <param name="shareId">The share id.</param>
    /// <param name="moduleId">The authenticated module id.</param>
    /// <param name="actingUserId">The acting user.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The new token, or <see langword="null"/> when not found/owned.</returns>
    Task<ModuleShareLinkCreated?> RotateAsync(
        Guid shareId,
        string moduleId,
        Guid actingUserId,
        CancellationToken cancellationToken = default);

    /// <summary>Revokes every active link created by a user (account erasure).</summary>
    /// <param name="userId">The user being erased.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>How many links were revoked.</returns>
    Task<int> RevokeAllForUserAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Revokes every active link owned by a module (uninstall).</summary>
    /// <param name="moduleId">The module id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>How many links were revoked.</returns>
    Task<int> RevokeAllForModuleAsync(string moduleId, CancellationToken cancellationToken = default);
}
