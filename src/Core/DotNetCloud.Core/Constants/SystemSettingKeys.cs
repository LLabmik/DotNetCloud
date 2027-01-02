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

    // ──────────────────────────────────────────────
    //  Admin Email Notification Settings
    // ──────────────────────────────────────────────

    /// <summary>Setting key for the admin email notification master switch.</summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <c>bool</c> serialized as <c>"true"</c> or <c>"false"</c><br/>
    /// <b>Default:</b> <see cref="AdminEmailEnabledDefault"/> (off)<br/>
    /// <b>Effect:</b> When off, every administrator email event is a silent no-op.
    /// </remarks>
    public const string AdminEmailEnabled = "AdminEmail:Enabled";

    /// <summary>Default value for <see cref="AdminEmailEnabled"/>.</summary>
    public const string AdminEmailEnabledDefault = "false";

    /// <summary>Setting key for the SMTP hostname used for administrator notification emails.</summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <c>string</c> hostname (no scheme)<br/>
    /// <b>Default:</b> <c>""</c><br/>
    /// <b>Effect:</b> Required when <see cref="AdminEmailEnabled"/> is on.
    /// </remarks>
    public const string AdminEmailHost = "AdminEmail:Host";

    /// <summary>Default value for <see cref="AdminEmailHost"/>.</summary>
    public const string AdminEmailHostDefault = "";

    /// <summary>Setting key for the SMTP port used for administrator notification emails.</summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <c>int</c> serialized as a decimal string, 1–65535<br/>
    /// <b>Default:</b> <see cref="AdminEmailPortDefault"/><br/>
    /// <b>Effect:</b> Port passed to the SMTP client.
    /// </remarks>
    public const string AdminEmailPort = "AdminEmail:Port";

    /// <summary>Default value for <see cref="AdminEmailPort"/>.</summary>
    public const string AdminEmailPortDefault = "587";

    /// <summary>Lowest allowed value for <see cref="AdminEmailPort"/>.</summary>
    public const int AdminEmailPortMin = 1;

    /// <summary>Highest allowed value for <see cref="AdminEmailPort"/>.</summary>
    public const int AdminEmailPortMax = 65535;

    /// <summary>Setting key for the SMTP transport security mode.</summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <c>string</c> — <c>StartTls</c>, <c>SslOnConnect</c> or <c>None</c><br/>
    /// <b>Default:</b> <see cref="AdminEmailSecurityDefault"/><br/>
    /// <b>Effect:</b> Maps to the MailKit <c>SecureSocketOptions</c>. <c>None</c> is rejected
    /// while a username is configured (no plaintext credentials).
    /// </remarks>
    public const string AdminEmailSecurity = "AdminEmail:Security";

    /// <summary>Default value for <see cref="AdminEmailSecurity"/>.</summary>
    public const string AdminEmailSecurityDefault = "StartTls";

    /// <summary>SMTP security mode value: STARTTLS upgrade after connect (default).</summary>
    public const string AdminEmailSecurityStartTls = "StartTls";

    /// <summary>SMTP security mode value: implicit TLS on connect.</summary>
    public const string AdminEmailSecuritySslOnConnect = "SslOnConnect";

    /// <summary>SMTP security mode value: no transport encryption.</summary>
    public const string AdminEmailSecurityNone = "None";

    /// <summary>Setting key for the SMTP authentication username. Empty means no SMTP AUTH.</summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <c>string</c><br/>
    /// <b>Default:</b> <c>""</c><br/>
    /// <b>Effect:</b> When non-empty, the SMTP client authenticates with the username and
    /// the stored password.
    /// </remarks>
    public const string AdminEmailUsername = "AdminEmail:Username";

    /// <summary>Default value for <see cref="AdminEmailUsername"/>.</summary>
    public const string AdminEmailUsernameDefault = "";

    /// <summary>Setting key for the SMTP authentication password (encrypted at rest).</summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <c>string</c> — DataProtection ciphertext (<c>IModuleSettingCipher</c>)<br/>
    /// <b>Default:</b> <c>""</c> (no password)<br/>
    /// <b>Effect:</b> Write-only: never returned to the browser or logged, and the fixed-row
    /// guard rejects generic settings <c>PUT</c>/<c>DELETE</c> calls.
    /// </remarks>
    public const string AdminEmailPassword = "AdminEmail:Password";

    /// <summary>Default value for <see cref="AdminEmailPassword"/>.</summary>
    public const string AdminEmailPasswordDefault = "";

    /// <summary>Setting key for the From address of administrator notification emails.</summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <c>string</c> email address<br/>
    /// <b>Default:</b> <c>""</c><br/>
    /// <b>Effect:</b> Required when <see cref="AdminEmailEnabled"/> is on; also used as Reply-To.
    /// </remarks>
    public const string AdminEmailFromAddress = "AdminEmail:FromAddress";

    /// <summary>Default value for <see cref="AdminEmailFromAddress"/>.</summary>
    public const string AdminEmailFromAddressDefault = "";

    /// <summary>Setting key for the From display name of administrator notification emails.</summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <c>string</c><br/>
    /// <b>Default:</b> <see cref="AdminEmailFromNameDefault"/><br/>
    /// <b>Effect:</b> Display name on the From header.
    /// </remarks>
    public const string AdminEmailFromName = "AdminEmail:FromName";

    /// <summary>Default value for <see cref="AdminEmailFromName"/>.</summary>
    public const string AdminEmailFromNameDefault = "DotNetCloud";

    /// <summary>Setting key for the public base URL used in links inside administrator emails.</summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <c>string</c> absolute URL<br/>
    /// <b>Default:</b> <c>""</c> — falls back to <c>SmtpOptions.BaseUrl</c>, then links are omitted<br/>
    /// <b>Effect:</b> Prefix for the action links in administrator notification emails.
    /// </remarks>
    public const string AdminEmailBaseUrl = "AdminEmail:BaseUrl";

    /// <summary>Default value for <see cref="AdminEmailBaseUrl"/>.</summary>
    public const string AdminEmailBaseUrlDefault = "";

    /// <summary>Setting key for the security event group toggle.</summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <c>bool</c><br/>
    /// <b>Default:</b> <see cref="AdminEmailNotifyDefault"/><br/>
    /// <b>Effect:</b> Enables security &amp; access administrator emails.
    /// </remarks>
    public const string AdminEmailNotifySecurity = "AdminEmail:NotifySecurity";

    /// <summary>Setting key for the user lifecycle event group toggle.</summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <c>bool</c><br/>
    /// <b>Default:</b> <see cref="AdminEmailNotifyDefault"/><br/>
    /// <b>Effect:</b> Enables user lifecycle administrator emails (new user, user deleted).
    /// </remarks>
    public const string AdminEmailNotifyUsers = "AdminEmail:NotifyUsers";

    /// <summary>Setting key for the module / store event group toggle.</summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <c>bool</c><br/>
    /// <b>Default:</b> <see cref="AdminEmailNotifyDefault"/><br/>
    /// <b>Effect:</b> Enables module and store administrator emails.
    /// </remarks>
    public const string AdminEmailNotifyModules = "AdminEmail:NotifyModules";

    /// <summary>Setting key for the system event group toggle (backup, DB, restart, OIDC).</summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <c>bool</c><br/>
    /// <b>Default:</b> <see cref="AdminEmailNotifyDefault"/><br/>
    /// <b>Effect:</b> Enables system administrator emails.
    /// </remarks>
    public const string AdminEmailNotifySystem = "AdminEmail:NotifySystem";

    /// <summary>Default value for the <c>AdminEmail:Notify*</c> group toggles.</summary>
    public const string AdminEmailNotifyDefault = "true";

    /// <summary>Setting key for optional extra administrator email recipients.</summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <c>string</c> — comma-separated email addresses<br/>
    /// <b>Default:</b> <c>""</c><br/>
    /// <b>Effect:</b> Extra mailboxes that receive administrator notifications in addition to the
    /// Administrator accounts (deduped case-insensitively).
    /// </remarks>
    public const string AdminEmailExtraRecipients = "AdminEmail:ExtraRecipients";

    /// <summary>Default value for <see cref="AdminEmailExtraRecipients"/>.</summary>
    public const string AdminEmailExtraRecipientsDefault = "";

    /// <summary>Setting key for the SMTP provider's daily relay limit (rolling 24 hours, per mailbox).</summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <c>int</c> serialized as a decimal string, 0–100000 (0 = no limit)<br/>
    /// <b>Default:</b> <see cref="AdminEmailDailyRelayLimitDefault"/> (500)<br/>
    /// <b>Effect:</b> Caps the number of recipients emailed in any rolling 24-hour window. Every
    /// recipient counts as one relay; unused relays do not carry over.
    /// </remarks>
    public const string AdminEmailDailyRelayLimit = "AdminEmail:DailyRelayLimit";

    /// <summary>Default value for <see cref="AdminEmailDailyRelayLimit"/>.</summary>
    public const string AdminEmailDailyRelayLimitDefault = "500";

    /// <summary>Lowest allowed value for <see cref="AdminEmailDailyRelayLimit"/> (0 = no limit).</summary>
    public const int AdminEmailDailyRelayLimitMin = 0;

    /// <summary>Highest allowed value for <see cref="AdminEmailDailyRelayLimit"/>.</summary>
    public const int AdminEmailDailyRelayLimitMax = 100000;

    /// <summary>Setting key holding the internal rolling 24-hour relay usage timestamps.</summary>
    /// <remarks>
    /// <b>Module:</b> <see cref="CoreModule"/><br/>
    /// <b>Type:</b> <c>string</c> — JSON array of Unix timestamps (seconds, UTC)<br/>
    /// <b>Default:</b> <c>""</c><br/>
    /// <b>Effect:</b> Internal state written by the relay counter; never editable through the
    /// generic settings API and never shown on the settings page.
    /// </remarks>
    public const string AdminEmailRelayUsage = "AdminEmail:RelayUsage";

    /// <summary>Default value for <see cref="AdminEmailRelayUsage"/>.</summary>
    public const string AdminEmailRelayUsageDefault = "";

    /// <summary>
    /// Whether the setting is write-only and must never be returned by the generic settings API.
    /// </summary>
    /// <param name="module">The setting module.</param>
    /// <param name="key">The setting key.</param>
    /// <returns><see langword="true"/> when the setting value must be withheld.</returns>
    public static bool IsSecretSetting(string module, string key) =>
        string.Equals(module, CoreModule, StringComparison.Ordinal)
        && string.Equals(key, AdminEmailPassword, StringComparison.Ordinal);

    /// <summary>
    /// Whether the setting is internal state that the generic settings API must neither return
    /// nor let an administrator edit (the SMTP password and the relay-usage counter).
    /// </summary>
    /// <param name="module">The setting module.</param>
    /// <param name="key">The setting key.</param>
    /// <returns><see langword="true"/> when the setting is hidden from the generic settings API.</returns>
    public static bool IsHiddenSetting(string module, string key) =>
        IsSecretSetting(module, key)
        || (string.Equals(module, CoreModule, StringComparison.Ordinal)
            && string.Equals(key, AdminEmailRelayUsage, StringComparison.Ordinal));

    /// <summary>
    /// Whether the setting is fixed and must not be edited or deleted by administrators.
    /// </summary>
    /// <param name="module">The setting module.</param>
    /// <param name="key">The setting key.</param>
    /// <returns><see langword="true"/> when the setting is fixed.</returns>
    public static bool IsFixedSetting(string module, string key) =>
        IsHiddenSetting(module, key)
        || (string.Equals(module, CoreModule, StringComparison.Ordinal)
            && string.Equals(key, ModuleStoreIndexUrl, StringComparison.Ordinal));
}
