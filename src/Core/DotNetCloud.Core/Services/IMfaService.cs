using DotNetCloud.Core.DTOs;

namespace DotNetCloud.Core.Services;

/// <summary>
/// Manages multi-factor authentication (TOTP and backup codes) for user accounts.
/// </summary>
public interface IMfaService
{
    /// <summary>
    /// Retrieves TOTP authenticator setup information for a user, reusing any existing key so the
    /// user can keep the entry already in their authenticator app.
    /// </summary>
    /// <param name="userId">The ID of the user setting up TOTP.</param>
    /// <returns>The shared secret key, QR code URI, and remaining backup code count.</returns>
    Task<TotpSetupResponse> GetTotpSetupAsync(Guid userId);

    /// <summary>
    /// Discards the user's existing authenticator key and recovery codes and returns a brand-new
    /// key ("start fresh").
    /// </summary>
    /// <param name="userId">The ID of the user regenerating TOTP setup.</param>
    /// <returns>The newly generated shared secret key, QR code URI, and remaining backup code count.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when two-factor authentication is enabled — regenerating would invalidate the user's
    /// working authenticator.
    /// </exception>
    Task<TotpSetupResponse> RegenerateTotpSetupAsync(Guid userId);

    /// <summary>
    /// Gets the current multi-factor authentication state for a user.
    /// </summary>
    /// <param name="userId">The ID of the user.</param>
    /// <returns>
    /// Whether MFA is enabled, whether an authenticator key already exists (so a previous
    /// configuration can be reused), and how many recovery codes remain.
    /// </returns>
    Task<MfaStatusResponse> GetStatusAsync(Guid userId);

    /// <summary>
    /// Verifies a TOTP code supplied by the user to complete or confirm setup.
    /// </summary>
    /// <param name="userId">The ID of the user.</param>
    /// <param name="code">The 6-digit TOTP code to verify.</param>
    /// <returns><see langword="true"/> if the code is valid; otherwise <see langword="false"/>.</returns>
    Task<bool> VerifyTotpAsync(Guid userId, string code);

    /// <summary>
    /// Generates a new set of 10 single-use backup codes for the user.
    /// </summary>
    /// <param name="userId">The ID of the user.</param>
    /// <returns>
    /// The generated plaintext backup codes. These are shown to the user once;
    /// only SHA-256 hashes are stored in the database.
    /// </returns>
    /// <remarks>
    /// Calling this method invalidates any previously generated backup codes.
    /// </remarks>
    Task<BackupCodesResponse> GenerateBackupCodesAsync(Guid userId);

    /// <summary>
    /// Attempts to redeem a backup code as a second factor.
    /// </summary>
    /// <param name="userId">The ID of the user.</param>
    /// <param name="code">The plaintext backup code supplied by the user.</param>
    /// <returns>
    /// <see langword="true"/> if a matching, unused code was found and marked as used;
    /// otherwise <see langword="false"/>.
    /// </returns>
    Task<bool> UseBackupCodeAsync(Guid userId, string code);

    /// <summary>
    /// Disables two-factor authentication for the specified user.
    /// </summary>
    /// <param name="userId">The ID of the user.</param>
    /// <remarks>
    /// The authenticator key is retained so the user can turn MFA back on with the entry already
    /// in their authenticator app; recovery codes are removed because they belong to the
    /// configuration that is being switched off.
    /// </remarks>
    Task DisableMfaAsync(Guid userId);

    /// <summary>
    /// Confirms a sensitive change with a second proof of identity: a TOTP code, a recovery code,
    /// or the account password. A live session alone is not proof that the account owner is present.
    /// </summary>
    /// <param name="userId">The ID of the user.</param>
    /// <param name="password">The account password, when supplied.</param>
    /// <param name="code">A TOTP or recovery code, when supplied.</param>
    /// <returns><see langword="true"/> when one of the supplied values is valid.</returns>
    Task<bool> VerifyReauthenticationAsync(Guid userId, string? password, string? code);
}
