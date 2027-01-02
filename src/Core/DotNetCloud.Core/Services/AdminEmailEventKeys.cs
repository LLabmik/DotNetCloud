namespace DotNetCloud.Core.Services;

/// <summary>
/// Stable event keys used for administrator notification emails (dedupe, flood cap and audit).
/// </summary>
public static class AdminEmailEventKeys
{
    /// <summary>A new (non-demo) user account was registered.</summary>
    public const string UserCreated = "user.created";

    /// <summary>A user account was permanently deleted.</summary>
    public const string UserDeleted = "user.deleted";

    /// <summary>An administrator disabled a user account.</summary>
    public const string UserDisabled = "user.disabled";

    /// <summary>An administrator re-enabled a disabled user account.</summary>
    public const string UserEnabled = "user.enabled";

    /// <summary>An administrator reset a user's password.</summary>
    public const string UserPasswordReset = "user.password_reset";

    /// <summary>A user's system roles changed (Administrator granted or revoked).</summary>
    public const string UserRolesChanged = "user.roles_changed";

    /// <summary>A user disabled TOTP two-factor authentication.</summary>
    public const string MfaDisabled = "security.mfa_disabled";

    /// <summary>A user regenerated their MFA backup codes.</summary>
    public const string MfaBackupCodesRegenerated = "security.mfa_backup_codes_regenerated";

    /// <summary>Repeated failed sign-in attempts crossed the alert threshold.</summary>
    public const string LoginFailures = "security.login_failures";

    /// <summary>OpenIddict signing/encryption keys were rotated (manual or automatic).</summary>
    public const string OidcKeysRotated = "security.oidc_keys_rotated";

    /// <summary>A security-sensitive core policy setting changed (MFA policy, closed system, demo mode).</summary>
    public const string SecurityPolicyChanged = "security.policy_changed";

    /// <summary>A module package was installed.</summary>
    public const string ModuleInstalled = "module.installed";

    /// <summary>An installed module was upgraded to a new version.</summary>
    public const string ModuleUpgraded = "module.upgraded";

    /// <summary>A module package failed verification or was installed unverified.</summary>
    public const string ModuleVerificationFailed = "module.verification_failed";

    /// <summary>An installed module was uninstalled.</summary>
    public const string ModuleUninstalled = "module.uninstalled";

    /// <summary>An installed module was rolled back to a previous version.</summary>
    public const string ModuleRolledBack = "module.rolled_back";

    /// <summary>A module process crashed or entered the failed state.</summary>
    public const string ModuleCrashed = "module.crashed";

    /// <summary>An installed store module has a revocation (withdrawn/unlisted) warning.</summary>
    public const string ModuleRevocationWarning = "module.revocation_warning";

    /// <summary>A module was suspended for exceeding its measured quota.</summary>
    public const string ModuleQuotaExceeded = "system.module_quota_exceeded";

    /// <summary>A scheduled backup succeeded.</summary>
    public const string BackupSucceeded = "system.backup_succeeded";

    /// <summary>A scheduled backup failed or threw.</summary>
    public const string BackupFailed = "system.backup_failed";

    /// <summary>The database became unavailable.</summary>
    public const string DatabaseUnavailable = "system.database_unavailable";

    /// <summary>The database connection was restored.</summary>
    public const string DatabaseRecovered = "system.database_recovered";

    /// <summary>An administrator requested a graceful server restart.</summary>
    public const string ServerRestartRequested = "system.restart_requested";
}
