namespace DotNetCloud.Core.Data.Entities.Modules;

/// <summary>
/// A core-issued, revocable read-only public share link for a resource owned by a module.
/// </summary>
/// <remarks>
/// <para>
/// The raw token is shown once to the module/user and never stored: only its SHA-256 hash is kept,
/// so a database read cannot mint a working link. Tokens are 256 bits from a cryptographic RNG,
/// optional expiry is bounded, and revoking, rotating or erasing the creator invalidates the token
/// immediately.
/// </para>
/// <para>
/// There is deliberately no foreign key to <see cref="InstalledModule"/>: uninstalling a module must
/// not leave a live link behind, so the uninstall path revokes links explicitly while retaining the
/// audit rows. There is no foreign key to the user either (same SQL Server cascade-path constraint
/// as <see cref="ModuleUserConsent"/>); erasure revokes links for the creator.
/// </para>
/// </remarks>
public class ModuleShareLink
{
    /// <summary>Primary key and <c>shareId</c> claim.</summary>
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>Lower-case SHA-256 hex hash of the opaque token.</summary>
    public string TokenHash { get; set; } = string.Empty;

    /// <summary>Owning module id.</summary>
    public string ModuleId { get; set; } = string.Empty;

    /// <summary>The module's resource identifier (for example a board id).</summary>
    public string ResourceId { get; set; } = string.Empty;

    /// <summary>Read-only scope; currently always <c>viewer</c>.</summary>
    public string Scope { get; set; } = "viewer";

    /// <summary>The user who created the share link.</summary>
    public Guid CreatedByUserId { get; set; }

    /// <summary>When the link was issued (UTC).</summary>
    public DateTime IssuedAtUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Optional expiry (UTC); <see langword="null"/> means no expiry.</summary>
    public DateTime? ExpiresAtUtc { get; set; }

    /// <summary>When the link was revoked (UTC), or <see langword="null"/> while active.</summary>
    public DateTime? RevokedAtUtc { get; set; }

    /// <summary>The user who revoked the link, when known.</summary>
    public Guid? RevokedByUserId { get; set; }

    /// <summary>Incremented each time the token is rotated; old tokens no longer match.</summary>
    public int Rotation { get; set; }

    /// <summary>Determines whether the link can be used at the given instant.</summary>
    /// <param name="utcNow">Current UTC time.</param>
    /// <returns><see langword="true"/> when not revoked and not expired.</returns>
    public bool IsActiveAt(DateTime utcNow) =>
        RevokedAtUtc is null && (ExpiresAtUtc is null || ExpiresAtUtc > utcNow);
}
