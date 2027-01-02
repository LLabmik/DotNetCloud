using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Constants;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DotNetCloud.Core.Server.Controllers;

/// <summary>
/// Multi-factor authentication (MFA) endpoints for TOTP setup, verification, passkeys, and backup codes.
/// </summary>
[ApiController]
[Route("api/v1/core/auth/mfa")]
[Authorize]
public class MfaController : ApiControllerBase
{
    private readonly IMfaService _mfaService;
    private readonly IAdminSettingsService _adminSettings;
    private readonly IAuditLogger _auditLogger;
    private readonly IAccountCredentialInvalidator _credentialInvalidator;
    private readonly ILogger<MfaController> _logger;
    private readonly IAdminEmailDispatcher? _adminEmail;

    /// <summary>
    /// Initializes a new instance of the <see cref="MfaController"/> class.
    /// </summary>
    public MfaController(
        IMfaService mfaService,
        IAdminSettingsService adminSettings,
        IAuditLogger auditLogger,
        IAccountCredentialInvalidator credentialInvalidator,
        ILogger<MfaController> logger,
        IAdminEmailDispatcher? adminEmail = null)
    {
        _mfaService = mfaService ?? throw new ArgumentNullException(nameof(mfaService));
        _adminSettings = adminSettings ?? throw new ArgumentNullException(nameof(adminSettings));
        _auditLogger = auditLogger ?? throw new ArgumentNullException(nameof(auditLogger));
        _credentialInvalidator = credentialInvalidator ?? throw new ArgumentNullException(nameof(credentialInvalidator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _adminEmail = adminEmail;
    }

    // ---------------------------------------------------------------------------
    // TOTP
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Get TOTP authenticator setup information (shared key, QR code URI).
    /// </summary>
    /// <param name="regenerate">
    /// When <see langword="true"/>, discards the existing authenticator key and recovery codes and
    /// returns a new key ("start fresh"). Rejected while MFA is enabled.
    /// </param>
    /// <returns>TOTP setup response with shared key and provisioning URI.</returns>
    [HttpPost("totp/setup")]
    public async Task<IActionResult> SetupTotpAsync([FromQuery] bool regenerate = false)
    {
        if (!TryGetUserId(out var userId))
        {
            return Unauthorized(new { success = false, error = new { code = "INVALID_TOKEN", message = "Invalid token claims" } });
        }

        TotpSetupResponse response;
        var status = await _mfaService.GetStatusAsync(userId);
        if (status.IsMfaEnabled)
        {
            return BadRequest(new
            {
                success = false,
                error = new
                {
                    code = "MFA_ALREADY_ENABLED",
                    message = "Disable two-factor authentication before setting it up again."
                }
            });
        }

        response = regenerate
            ? await _mfaService.RegenerateTotpSetupAsync(userId)
            : await _mfaService.GetTotpSetupAsync(userId);

        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = BuildCaller(userId),
            ModuleId = "dotnetcloud.core",
            Action = AuditAction.Update,
            EntityType = "User",
            EntityId = userId,
            Description = regenerate ? "totp-setup-regenerated" : "totp-setup",
        });
        _logger.LogInformation(
            "TOTP setup retrieved for user {UserId} (regenerate={Regenerate})", userId, regenerate);
        return Ok(new { success = true, data = response });
    }

    /// <summary>
    /// Verify a TOTP code to complete setup or confirm identity.
    /// </summary>
    /// <param name="request">Request containing the 6-digit TOTP code.</param>
    /// <returns>Whether the code was verified successfully.</returns>
    [HttpPost("totp/verify")]
    public async Task<IActionResult> VerifyTotpAsync([FromBody] TotpVerifyRequest request)
    {
        if (!TryGetUserId(out var userId))
        {
            return Unauthorized(new { success = false, error = new { code = "INVALID_TOKEN", message = "Invalid token claims" } });
        }

        var verified = await _mfaService.VerifyTotpAsync(userId, request.Code);
        var usedBackupCode = false;

        if (!verified && MfaService.LooksLikeBackupCode(request.Code))
        {
            // A recovery code is accepted in place of the authenticator code, and consumes the code.
            // The shape check keeps a wrong 6-digit code from running ten PBKDF2 verifications.
            usedBackupCode = await _mfaService.UseBackupCodeAsync(userId, request.Code);
            verified = usedBackupCode;
        }

        if (!verified)
        {
            return BadRequest(new { success = false, error = new { code = "INVALID_CODE", message = "The verification code is invalid or expired." } });
        }

        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = BuildCaller(userId),
            ModuleId = "dotnetcloud.core",
            Action = AuditAction.Update,
            EntityType = "User",
            EntityId = userId,
            Description = usedBackupCode ? "backup-code-verified" : "totp-verified",
        });
        _logger.LogInformation("MFA verified for user {UserId} (backup code: {UsedBackupCode})",
            userId, usedBackupCode);
        return Ok(new { success = true, message = "TOTP verified successfully." });
    }

    /// <summary>
    /// Disable TOTP authentication for the current user.
    /// </summary>
    /// <param name="request">Proof of identity: an authenticator/recovery code or the password.</param>
    /// <returns>Confirmation that TOTP was disabled.</returns>
    [HttpPost("totp/disable")]
    public async Task<IActionResult> DisableTotpAsync([FromBody] DisableMfaRequest? request)
    {
        if (!TryGetUserId(out var userId))
        {
            return Unauthorized(new { success = false, error = new { code = "INVALID_TOKEN", message = "Invalid token claims" } });
        }

        // When the administrator requires TOTP for all users, turning it off is not allowed —
        // the user would simply be redirected back to the enrollment page on the next request.
        // Checked before the re-authentication prompt so a policy-refused request always gets
        // 403 MFA_REQUIRED regardless of what proof it carried.
        var allUsersSetting = await _adminSettings.GetSettingAsync(
            SystemSettingKeys.CoreModule, SystemSettingKeys.MfaRequiredForAllUsers);
        if (allUsersSetting?.Value == "true")
        {
            return StatusCode(403, new
            {
                success = false,
                error = new
                {
                    code = "MFA_REQUIRED",
                    message = "Two-factor authentication is required for all users by your administrator and cannot be disabled."
                }
            });
        }

        if (request is null
            || (string.IsNullOrWhiteSpace(request.Code) && string.IsNullOrWhiteSpace(request.Password)))
        {
            return BadRequest(new
            {
                success = false,
                error = new
                {
                    code = "REAUTH_REQUIRED",
                    message = "Enter your authenticator code, a recovery code, or your password to disable two-factor authentication."
                }
            });
        }

        // A session token alone is not proof the account owner is present: a stolen session could
        // otherwise switch the second factor off and leave the password as the only barrier.
        if (!await _mfaService.VerifyReauthenticationAsync(userId, request.Password, request.Code))
        {
            _logger.LogWarning("MFA disable re-authentication failed for user {UserId}", userId);
            return BadRequest(new
            {
                success = false,
                error = new
                {
                    code = "INVALID_REAUTH",
                    message = "The supplied authenticator code, recovery code, or password is not valid."
                }
            });
        }

        await _mfaService.DisableMfaAsync(userId);
        await _credentialInvalidator.InvalidateAsync(userId, "mfa-disabled", HttpContext.RequestAborted);
        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = BuildCaller(userId),
            ModuleId = "dotnetcloud.core",
            Action = AuditAction.Update,
            EntityType = "User",
            EntityId = userId,
            Description = "totp-disabled",
        });
        _logger.LogInformation("TOTP disabled for user {UserId}", userId);

        if (_adminEmail is not null)
        {
            var userName = CurrentUserName() ?? $"(user {userId})";
            await _adminEmail.EnqueueAsync(new AdminEmailEvent
            {
                EventKey = AdminEmailEventKeys.MfaDisabled,
                Group = AdminEmailGroup.Security,
                Title = "Two-factor authentication disabled",
                Summary = $"Two-factor authentication (TOTP) was turned off for the account '{userName}'.",
                DetailRows =
                [
                    new AdminEmailDetailRow("Account", userName),
                    new AdminEmailDetailRow("User ID", userId.ToString()),
                ],
                ActionUrl = "/admin/users",
            }, HttpContext.RequestAborted);
        }

        return Ok(new { success = true, message = "TOTP has been disabled." });
    }

    private string? CurrentUserName() =>
        User.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value
        ?? User.FindFirst("name")?.Value
        ?? User.FindFirst("preferred_username")?.Value;


    // ---------------------------------------------------------------------------
    // Passkey (FIDO2/WebAuthn) — skeleton endpoints
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Initiate passkey (FIDO2/WebAuthn) registration for the current user.
    /// </summary>
    /// <returns>Registration challenge options for the client.</returns>
    /// <remarks>
    /// Full FIDO2 implementation requires a WebAuthn library (e.g., FIDO2.NET).
    /// This endpoint provides the skeleton for future implementation.
    /// </remarks>
    [HttpPost("passkey/setup")]
    public IActionResult SetupPasskey()
    {
        if (!TryGetUserId(out var userId))
        {
            return Unauthorized(new { success = false, error = new { code = "INVALID_TOKEN", message = "Invalid token claims" } });
        }

        // FIDO2 registration challenge generation will be implemented when a WebAuthn library is integrated.
        // The FidoCredential entity is already in the database schema.
        _logger.LogInformation("Passkey setup requested for user {UserId}", userId);
        return Ok(new
        {
            success = true,
            data = new
            {
                message = "Passkey registration not yet fully implemented. FidoCredential entity is ready.",
                userId,
            }
        });
    }

    /// <summary>
    /// Verify a passkey assertion to authenticate the user.
    /// </summary>
    /// <returns>Whether the passkey assertion was verified successfully.</returns>
    /// <remarks>
    /// Full FIDO2 implementation requires a WebAuthn library (e.g., FIDO2.NET).
    /// This endpoint provides the skeleton for future implementation.
    /// </remarks>
    [HttpPost("passkey/verify")]
    public IActionResult VerifyPasskey()
    {
        if (!TryGetUserId(out var userId))
        {
            return Unauthorized(new { success = false, error = new { code = "INVALID_TOKEN", message = "Invalid token claims" } });
        }

        // FIDO2 assertion verification will be implemented when a WebAuthn library is integrated.
        _logger.LogInformation("Passkey verification requested for user {UserId}", userId);
        return Ok(new
        {
            success = true,
            data = new
            {
                message = "Passkey verification not yet fully implemented. FidoCredential entity is ready.",
                userId,
            }
        });
    }

    // ---------------------------------------------------------------------------
    // Backup Codes
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Generate new backup codes for account recovery.
    /// </summary>
    /// <returns>New backup codes (shown once, stored as salted password hashes).</returns>
    /// <remarks>POST, not GET: generating codes invalidates the existing set.</remarks>
    [HttpPost("backup-codes")]
    public async Task<IActionResult> GenerateBackupCodesAsync()
    {
        if (!TryGetUserId(out var userId))
        {
            return Unauthorized(new { success = false, error = new { code = "INVALID_TOKEN", message = "Invalid token claims" } });
        }

        var response = await _mfaService.GenerateBackupCodesAsync(userId);
        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = BuildCaller(userId),
            ModuleId = "dotnetcloud.core",
            Action = AuditAction.Update,
            EntityType = "User",
            EntityId = userId,
            Description = "backup-codes-regenerated",
        });
        _logger.LogInformation("Backup codes generated for user {UserId}", userId);

        if (_adminEmail is not null)
        {
            var userName = CurrentUserName() ?? $"(user {userId})";
            await _adminEmail.EnqueueAsync(new AdminEmailEvent
            {
                EventKey = AdminEmailEventKeys.MfaBackupCodesRegenerated,
                Group = AdminEmailGroup.Security,
                Title = "MFA backup codes regenerated",
                Summary = $"New two-factor authentication backup codes were generated for the account '{userName}'.",
                DetailRows =
                [
                    new AdminEmailDetailRow("Account", userName),
                    new AdminEmailDetailRow("User ID", userId.ToString()),
                ],
                ActionUrl = "/admin/users",
            }, HttpContext.RequestAborted);
        }

        return Ok(new { success = true, data = response });
    }

    // ---------------------------------------------------------------------------
    // MFA Status
    // ---------------------------------------------------------------------------

    /// <summary>
    /// Get MFA status for the current user.
    /// </summary>
    /// <returns>
    /// Whether MFA is enabled, whether a previous authenticator can be reused, and whether an
    /// administrator requires MFA for all users (so the profile page can hide self-service controls).
    /// </returns>
    [HttpGet("status")]
    public async Task<IActionResult> GetMfaStatusAsync()
    {
        if (!TryGetUserId(out var userId))
        {
            return Unauthorized(new { success = false, error = new { code = "INVALID_TOKEN", message = "Invalid token claims" } });
        }

        var status = await _mfaService.GetStatusAsync(userId);

        var allUsersSetting = await _adminSettings.GetSettingAsync(
            SystemSettingKeys.CoreModule, SystemSettingKeys.MfaRequiredForAllUsers);
        status.IsMfaRequiredForAllUsers = allUsersSetting?.Value == "true";

        return Ok(new { success = true, data = status });
    }


    private CallerContext BuildCaller(Guid userId)
    {
        var roles = User.FindAll("role")
            .Concat(User.FindAll(System.Security.Claims.ClaimTypes.Role))
            .Select(c => c.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new CallerContext(userId, roles, CallerType.User);
    }
}
