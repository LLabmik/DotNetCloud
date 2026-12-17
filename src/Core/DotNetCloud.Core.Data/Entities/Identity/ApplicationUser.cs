using Microsoft.AspNetCore.Identity;

namespace DotNetCloud.Core.Data.Entities.Identity;

/// <summary>
/// Represents a user in the DotNetCloud system.
/// Extends ASP.NET Core Identity's IdentityUser with application-specific properties.
/// Uses Guid as the primary key type.
/// </summary>
public class ApplicationUser : IdentityUser<Guid>
{
    /// <summary>
    /// Gets or sets the display name for the user.
    /// This is the user-friendly name shown in the UI.
    /// </summary>
    public required string DisplayName { get; set; }

    /// <summary>
    /// Gets or sets the URL to the user's avatar image.
    /// </summary>
    public string? AvatarUrl { get; set; }

    /// <summary>
    /// Gets or sets the user's preferred locale/language code (e.g., "en-US", "fr-FR").
    /// Default is "en-US".
    /// </summary>
    public string Locale { get; set; } = "en-US";

    /// <summary>
    /// Gets or sets the user's timezone identifier (e.g., "America/New_York", "Europe/Paris").
    /// Default is "UTC".
    /// </summary>
    public string Timezone { get; set; } = "UTC";

    /// <summary>
    /// Gets or sets when the user account was created.
    /// </summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Gets or sets the last time the user logged in.
    /// Null if the user has never logged in.
    /// </summary>
    public DateTime? LastLoginAt { get; set; }

    /// <summary>
    /// Gets or sets the last time the user was active (connected or reported activity).
    /// Null if the user has never been seen. Persisted so last-seen survives restarts.
    /// </summary>
    public DateTime? LastSeenAt { get; set; }

    /// <summary>
    /// Gets or sets whether the user account is active.
    /// Inactive users cannot log in.
    /// </summary>
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Gets or sets whether the user must change their password on next login.
    /// Used in closed system mode where admins create accounts with an initial password.
    /// Default is <c>false</c>.
    /// </summary>
    public bool PasswordChangeRequired { get; set; } = false;

    /// <summary>
    /// Gets or sets whether this user is a demo/trial account.
    /// Demo users have restricted storage (750 MB), no email sending, and are
    /// auto-deleted after 5 days. Only set for self-registered users when
    /// <c>DemoModeEnabled</c> system setting is <c>"true"</c>.
    /// Default is <c>false</c>.
    /// </summary>
    public bool IsDemoUser { get; set; } = false;

    /// <summary>
    /// Gets or sets whether the user still needs to complete MFA setup.
    /// Set to <c>true</c> by the admin seeder when the admin user was
    /// created with MFA enabled during CLI setup. The web UI checks this flag
    /// after login and redirects to <c>/auth/mfa-setup</c> until MFA is configured.
    /// Cleared after MFA is successfully set up.
    /// </summary>
    public bool MfaSetupRequired { get; set; } = false;
}
