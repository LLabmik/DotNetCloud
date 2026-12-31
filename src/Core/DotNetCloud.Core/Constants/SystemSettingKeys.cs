namespace DotNetCloud.Core.Constants;

/// <summary>
/// Contains well-known system setting keys used across the platform.
/// Each setting is stored as a key-value pair scoped by module (see the SystemSetting entity
/// in the Data project for the store implementation).
/// </summary>
public static class SystemSettingKeys
{
    /// <summary>
    /// The module identifier for core DotNetCloud platform settings.
    /// </summary>
    public const string CoreModule = "dotnetcloud.core";

    // ──────────────────────────────────────────────
    //  Closed System Mode Settings
    // ──────────────────────────────────────────────

    /// <summary>
    /// Setting key for closed system mode. When <c>"true"</c>, self-registration
    /// is disabled and only administrators can create accounts.
    /// </summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <see cref="bool"/> serialized as <c>"true"</c> or <c>"false"</c><br/>
    /// <b>Default:</b> <c>"false"</c> (open registration allowed)<br/>
    /// <b>Effect:</b> When enabled, <c>/auth/register</c> displays a disabled message,
    /// and admin-created users are forced to change their password on first login.
    /// </remarks>
    public const string ClosedSystemEnabled = "ClosedSystemEnabled";

    /// <summary>
    /// Default value for <see cref="ClosedSystemEnabled"/> when the setting is not present.
    /// </summary>
    public const string ClosedSystemEnabledDefault = "false";

    // ──────────────────────────────────────────────
    //  Demo Mode Settings
    // ──────────────────────────────────────────────

    /// <summary>
    /// Setting key for demo/trial mode. When <c>"true"</c>, self-registered accounts
    /// are created as trial accounts with 10 MB storage, no email sending, and
    /// auto-deletion after 5 days. Admin-created accounts are exempt.
    /// </summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <see cref="bool"/> serialized as <c>"true"</c> or <c>"false"</c><br/>
    /// <b>Default:</b> <c>"false"</c> (demo mode disabled)<br/>
    /// <b>Mutual exclusion:</b> Cannot be enabled simultaneously with
    /// <see cref="ClosedSystemEnabled"/>.
    /// </remarks>
    public const string DemoModeEnabled = "DemoModeEnabled";

    /// <summary>
    /// Default value for <see cref="DemoModeEnabled"/> when the setting is not present.
    /// </summary>
    public const string DemoModeEnabledDefault = "false";

    /// <summary>
    /// Setting key for the maximum number of enabled, unexpired demo accounts allowed at the
    /// same time. When the limit is reached, self-registration of a new demo account is refused
    /// with a friendly message until one of the existing demo accounts expires.
    /// </summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <c>int</c> serialized as a decimal string, clamped 1–10000<br/>
    /// <b>Default:</b> <c>"50"</c><br/>
    /// <b>Effect:</b> Editable on the <c>/admin/settings</c> page. Takes effect immediately for
    /// the next demo registration (no restart needed).
    /// </remarks>
    public const string DemoMaxActiveAccounts = "DemoMaxActiveAccounts";

    /// <summary>
    /// Default value for <see cref="DemoMaxActiveAccounts"/> when the setting is not present.
    /// </summary>
    public const string DemoMaxActiveAccountsDefault = "50";

    /// <summary>
    /// Lowest allowed value for <see cref="DemoMaxActiveAccounts"/> (values below are clamped up).
    /// </summary>
    public const int DemoMaxActiveAccountsMin = 1;

    /// <summary>
    /// Highest allowed value for <see cref="DemoMaxActiveAccounts"/> (values above are clamped down).
    /// </summary>
    public const int DemoMaxActiveAccountsMax = 10_000;

    // ──────────────────────────────────────────────
    //  Admin MFA Settings
    // ──────────────────────────────────────────────

    /// <summary>
    /// Setting key for requiring MFA on admin accounts. When <c>"true"</c>, all users
    /// with the Administrator role are required to set up multi-factor authentication
    /// (TOTP) before they can access the system. Users who haven't set up MFA yet
    /// are redirected to <c>/auth/mfa-setup</c> after login.
    /// </summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <see cref="bool"/> serialized as <c>"true"</c> or <c>"false"</c><br/>
    /// <b>Default:</b> <c>"false"</c> (MFA not required for admins)<br/>
    /// <b>Effect:</b> When enabled, existing and future admin users are prompted to
    /// set up TOTP on next login. Set during initial <c>dotnetcloud setup</c> when the
    /// user answers Yes to the TOTP MFA prompt.
    /// </remarks>
    public const string AdminMfaRequired = "AdminMfaRequired";

    /// <summary>
    /// Default value for <see cref="AdminMfaRequired"/> when the setting is not present.
    /// </summary>
    public const string AdminMfaRequiredDefault = "false";

    /// <summary>
    /// Setting key for requiring MFA on every account. When <c>"true"</c>, all users
    /// (not just administrators) must set up multi-factor authentication (TOTP) before
    /// they can access the system. Users who haven't set up MFA yet are redirected to
    /// <c>/auth/mfa-setup</c> after login and on any subsequent page request.
    /// </summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <see cref="bool"/> serialized as <c>"true"</c> or <c>"false"</c><br/>
    /// <b>Default:</b> <c>"false"</c> (MFA optional for non-administrators)<br/>
    /// <b>Effect:</b> Enforced by <c>MfaSetupRequiredMiddleware</c> for browser traffic and by
    /// the login handlers for both form and API authentication. Toggled by an administrator on
    /// the <c>/admin/settings</c> page. Takes effect within about 30 seconds (the setting is
    /// cached in the request pipeline).
    /// </remarks>
    public const string MfaRequiredForAllUsers = "MfaRequiredForAllUsers";

    /// <summary>
    /// Default value for <see cref="MfaRequiredForAllUsers"/> when the setting is not present.
    /// </summary>
    public const string MfaRequiredForAllUsersDefault = "false";

    // ──────────────────────────────────────────────
    //  Retention / Disposal Settings (SOC 2 C2 / P6)
    // ──────────────────────────────────────────────

    /// <summary>
    /// Setting key for the audit log retention window in days. Rows older than this
    /// window are purged daily by <c>AuditLogPurgeHostedService</c>.
    /// </summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <c>int</c> serialized as a decimal string<br/>
    /// <b>Default:</b> <c>"365"</c><br/>
    /// <b>Effect:</b> Controls how long the persisted audit trail (SOC 2 CC4) is kept.
    /// </remarks>
    public const string AuditLogRetentionDays = "AuditLogRetentionDays";

    /// <summary>
    /// Default value for <see cref="AuditLogRetentionDays"/>.
    /// </summary>
    public const string AuditLogRetentionDaysDefault = "365";

    /// <summary>
    /// Setting key for the soft-deleted user-data retention window in days. Soft-deleted
    /// records (trash) older than this window are candidates for permanent purge.
    /// </summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <c>int</c> serialized as a decimal string<br/>
    /// <b>Default:</b> <c>"30"</c><br/>
    /// <b>Effect:</b> Controls how long soft-deleted user data is kept before permanent
    /// disposal (SOC 2 C2 / P6).
    /// </remarks>
    public const string TrashRetentionDays = "TrashRetentionDays";

    /// <summary>
    /// Default value for <see cref="TrashRetentionDays"/>.
    /// </summary>
    public const string TrashRetentionDaysDefault = "30";

    // ──────────────────────────────────────────────
    //  OpenIddict Key Rotation (SOC 2 CC6 / C1)
    // ──────────────────────────────────────────────

    /// <summary>
    /// Setting key for the OpenIddict key-rotation pending-restart flag. When present,
    /// keys were rotated after the last server start and a restart is required to activate
    /// them. The value stores the rotation timestamp (<c>DateTime.UtcNow</c>, ISO 8601).
    /// Cleared automatically on the next server start.
    /// </summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <c>string</c> ISO-8601 UTC timestamp<br/>
    /// <b>Effect:</b> The admin UI shows a "restart to activate keys" banner while set.
    /// </remarks>
    public const string OidcKeysPendingRestart = "OidcKeysPendingRestart";

    // ──────────────────────────────────────────────
    //  Presence Settings
    // ──────────────────────────────────────────────

    /// <summary>
    /// Setting key for the presence idle threshold in minutes. A connected user with no real
    /// interaction for at least this long is shown as <c>Away</c> (yellow); any real interaction
    /// returns them to <c>Online</c> (green). Read at runtime by the presence activity monitor
    /// (≤30 s propagation, no restart).
    /// </summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <c>int</c> minutes, clamped 1–60<br/>
    /// <b>Default:</b> <c>"3"</c><br/>
    /// <b>Effect:</b> Controls how quickly a connected-but-inactive user's presence dot turns
    /// yellow for their peers.
    /// </remarks>
    public const string PresenceIdleTimeoutMinutes = "PresenceIdleTimeoutMinutes";

    /// <summary>
    /// Default value for <see cref="PresenceIdleTimeoutMinutes"/>.
    /// </summary>
    public const string PresenceIdleTimeoutMinutesDefault = "3";

    // ──────────────────────────────────────────────
    //  Module Store Settings
    // ──────────────────────────────────────────────

    /// <summary>
    /// The canonical, fixed URL of the official module store index.
    /// </summary>
    public const string ModuleStoreIndexUrlDefault = "https://modules.dotnetcloud.net/index/v1/index.json";

    /// <summary>
    /// Description stored with the fixed <see cref="ModuleStoreIndexUrl"/> setting.
    /// </summary>
    public const string ModuleStoreIndexUrlDescription =
        "Official module store index URL (fixed; cannot be modified or deleted)";

    /// <summary>
    /// Setting key for the module store index URL. The value is fixed to
    /// <see cref="ModuleStoreIndexUrlDefault"/>; administrators cannot edit or delete the row, and
    /// any previously stored value is ignored and migrated to the official URL.
    /// </summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <c>string</c> — the official absolute <c>https</c> URL<br/>
    /// <b>Default:</b> <see cref="ModuleStoreIndexUrlDefault"/><br/>
    /// <b>Effect:</b> The store client always uses the official signed index. Signing trust always
    /// comes from <c>Modules:Store:TrustedKeys</c> in server configuration, never from this value.
    /// </remarks>
    public const string ModuleStoreIndexUrl = "ModuleStoreIndexUrl";

    /// <summary>
    /// Whether the setting is fixed and must not be edited or deleted by administrators.
    /// </summary>
    /// <param name="module">The setting module.</param>
    /// <param name="key">The setting key.</param>
    /// <returns><see langword="true"/> when the setting is fixed.</returns>
    public static bool IsFixedSetting(string module, string key) =>
        string.Equals(module, CoreModule, StringComparison.Ordinal)
        && string.Equals(key, ModuleStoreIndexUrl, StringComparison.Ordinal);
}
