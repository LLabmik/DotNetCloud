namespace DotNetCloud.Core.DTOs;

/// <summary>
/// Response containing TOTP authenticator setup information.
/// </summary>
public sealed class TotpSetupResponse
{
    /// <summary>
    /// Gets or sets the Base32-encoded shared secret key for the authenticator app.
    /// </summary>
    public string SharedKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the <c>otpauth://</c> URI that encodes the key for QR code generation.
    /// </summary>
    public string QrCodeUri { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the number of unused backup codes remaining for this account.
    /// </summary>
    public int RecoveryCodesRemaining { get; set; }
}

/// <summary>
/// Request to verify a TOTP code supplied by the user.
/// </summary>
public sealed class TotpVerifyRequest
{
    /// <summary>
    /// Gets or sets the 6-digit TOTP code from the authenticator app.
    /// </summary>
    public string Code { get; set; } = string.Empty;
}

/// <summary>
/// Request to disable two-factor authentication. One proof of identity is required so a stolen
/// session cannot switch the second factor off on its own.
/// </summary>
public sealed class DisableMfaRequest
{
    /// <summary>
    /// Gets or sets the current authenticator code or a recovery code.
    /// </summary>
    public string? Code { get; set; }

    /// <summary>
    /// Gets or sets the account password, accepted when no authenticator is at hand.
    /// </summary>
    public string? Password { get; set; }
}

/// <summary>
/// Current multi-factor authentication state for a user, used by the profile page to offer
/// self-service enrollment without exposing settings the user cannot read.
/// </summary>
public sealed class MfaStatusResponse
{
    /// <summary>
    /// Gets or sets whether two-factor authentication is currently enabled for the account.
    /// </summary>
    public bool IsMfaEnabled { get; set; }

    /// <summary>
    /// Gets or sets whether an authenticator key already exists for the account.
    /// </summary>
    /// <remarks>
    /// Disabling MFA keeps the key so the user can re-enable with the entry already in their
    /// authenticator app. When this is <see langword="true"/> the profile page can offer a choice
    /// between reusing that configuration and starting a fresh setup.
    /// </remarks>
    public bool HasPreviousAuthenticator { get; set; }

    /// <summary>
    /// Gets or sets the number of unused recovery (backup) codes remaining.
    /// </summary>
    public int RecoveryCodesRemaining { get; set; }

    /// <summary>
    /// Gets or sets whether an administrator requires two-factor authentication for all users.
    /// While set, the profile page hides the self-service controls because enrollment is mandatory
    /// and cannot be turned off.
    /// </summary>
    public bool IsMfaRequiredForAllUsers { get; set; }
}

/// <summary>
/// Response containing a set of newly generated backup codes.
/// </summary>
public sealed class BackupCodesResponse
{
    /// <summary>
    /// Gets or sets the list of plaintext backup codes to present to the user.
    /// </summary>
    /// <remarks>
    /// These codes are shown to the user once and are not stored in plaintext.
    /// Only SHA-256 hashes are persisted in the database.
    /// </remarks>
    public IReadOnlyList<string> Codes { get; set; } = [];
}
