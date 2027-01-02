using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Auth.Security;
using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Constants;
using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.Server.Filters;
using DotNetCloud.Core.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;

namespace DotNetCloud.Core.Server.Controllers;

/// <summary>
/// Handles form-post authentication flows for the web UI.
/// </summary>
[ApiController]
[Route("auth/session")]
public sealed class AuthSessionController : ControllerBase
{
    private const string AdminBasePath = "/admin";

    private readonly SignInManager<ApplicationUser> _signInManager;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IAdminSettingsService _adminSettings;
    private readonly IAccountCredentialInvalidator _credentialInvalidator;
    private readonly IAuditLogger _auditLogger;
    private readonly IMfaService _mfaService;
    private readonly ILogger<AuthSessionController> _logger;
    private readonly DotNetCloud.Core.Server.Services.LoginFailureAlertTracker? _loginFailures;

    /// <summary>
    /// Initializes a new instance of the <see cref="AuthSessionController"/> class.
    /// </summary>
    public AuthSessionController(
        SignInManager<ApplicationUser> signInManager,
        UserManager<ApplicationUser> userManager,
        IAdminSettingsService adminSettings,
        IAccountCredentialInvalidator credentialInvalidator,
        IAuditLogger auditLogger,
        IMfaService mfaService,
        ILogger<AuthSessionController> logger,
        DotNetCloud.Core.Server.Services.LoginFailureAlertTracker? loginFailures = null)
    {
        _signInManager = signInManager;
        _userManager = userManager;
        _adminSettings = adminSettings;
        _credentialInvalidator = credentialInvalidator;
        _auditLogger = auditLogger;
        _mfaService = mfaService;
        _logger = logger;
        _loginFailures = loginFailures;
    }

    /// <summary>
    /// Signs in using a normal HTTP form post so auth cookies can be written before response body starts.
    /// </summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [RequireAntiforgeryToken]
    public async Task<IActionResult> LoginAsync(
        [FromForm] string username,
        [FromForm] string password,
        [FromForm] string? returnUrl = null)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
        {
            _logger.LogWarning("Form login rejected: missing username or password");
            return RedirectToLogin("Username and password are required.", returnUrl, username);
        }

        try
        {
            // Enforce the account-state predicate before any credential is accepted. The failure
            // is deliberately identical to a wrong password so the form cannot be used to
            // enumerate accounts or confirm that a given account was disabled.
            var account = await _userManager.FindByNameAsync(username);
            if (account is null || !account.IsActive)
            {
                _loginFailures?.RecordFailure(username);
                _logger.LogWarning("Form login rejected: unknown or inactive account");
                return RedirectToLogin("Invalid username or password.", returnUrl, username);
            }

            var result = await _signInManager.PasswordSignInAsync(
                username,
                password,
                isPersistent: true,
                lockoutOnFailure: true);

            if (result.Succeeded)
            {
                await UpdateLastLoginAsync(username);

                // Check if password change is required (closed system mode)
                var user = await _userManager.FindByNameAsync(username);
                if (user is not null)
                {
                    await _auditLogger.LogAsync(new AuditEntry
                    {
                        Caller = new CallerContext(user.Id, Array.Empty<string>(), CallerType.User),
                        ModuleId = "dotnetcloud.core",
                        Action = AuditAction.Read,
                        EntityType = "User",
                        EntityId = user.Id,
                        Description = "form-login-success",
                    });
                }
                if (user is not null && user.PasswordChangeRequired)
                {
                    _logger.LogInformation(
                        "Password change required for user {UserId}, redirecting to change-password page", user.Id);
                    var safeReturn = IsSafeLocalReturnUrl(returnUrl) ? returnUrl! : "/";
                    var encodedReturn = Uri.EscapeDataString(safeReturn);
                    return LocalRedirect($"/auth/change-password?returnUrl={encodedReturn}");
                }

                // Redirect to MFA setup when the administrator requires TOTP for all users
                // (or for admins only) and this user hasn't completed enrollment yet.
                // This applies to ALL users (existing and future), unlike the per-user
                // MfaSetupRequired flag which only worked for the first seeded admin.
                if (user is not null && await RequiresMfaSetupAsync(user))
                {
                    var safeTarget = IsSafeLocalReturnUrl(returnUrl) ? returnUrl! : "/";
                    _logger.LogInformation(
                        "MFA setup required: redirecting user {UserId} to MFA setup", user.Id);
                    return LocalRedirect($"/auth/mfa-setup?returnUrl={Uri.EscapeDataString(safeTarget)}");
                }

                var target = await ResolvePostLoginTargetAsync(username, returnUrl);
                return LocalRedirect(target);
            }

            if (result.RequiresTwoFactor)
            {
                _logger.LogInformation("Login requires 2FA, redirecting to MFA verify");
                var mfaReturnUrl = IsSafeLocalReturnUrl(returnUrl) ? returnUrl! : "/";
                return LocalRedirect($"/auth/mfa-verify?returnUrl={Uri.EscapeDataString(mfaReturnUrl)}");
            }

            if (result.IsLockedOut)
            {
                await LogLoginFailureAsync(username, "locked-out");
                return RedirectToLogin("Account locked. Please try again later.", returnUrl, username);
            }

            if (result.IsNotAllowed)
            {
                await LogLoginFailureAsync(username, "not-allowed");
                return RedirectToLogin("Login not allowed. Please confirm your email.", returnUrl, username);
            }

            await LogLoginFailureAsync(username, "invalid-credentials");
            return RedirectToLogin("Invalid username or password.", returnUrl, username);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Form login failed for {Username}", LogSanitizer.Sanitize(username));
            await LogLoginFailureAsync(username, "exception");
            return RedirectToLogin($"Login error: {ex.GetType().Name}", returnUrl, username);
        }
    }

    /// <summary>
    /// Changes the current user's password (form-post flow).
    /// Used for the forced password change on first login in closed system mode.
    /// </summary>
    [HttpPost("change-password")]
    [Authorize]
    [RequireAntiforgeryToken]
    public async Task<IActionResult> ChangePasswordPostAsync(
        [FromForm] string currentPassword,
        [FromForm] string newPassword,
        [FromForm] string confirmNewPassword,
        [FromForm] string? returnUrl = null)
    {
        var safeReturn = IsSafeLocalReturnUrl(returnUrl) ? returnUrl! : "/";

        if (string.IsNullOrWhiteSpace(currentPassword))
            return RedirectToChangePassword("Current password is required.", safeReturn);

        if (string.IsNullOrWhiteSpace(newPassword))
            return RedirectToChangePassword("New password is required.", safeReturn);

        if (newPassword != confirmNewPassword)
            return RedirectToChangePassword("New passwords do not match.", safeReturn);

        var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrWhiteSpace(userId) || !Guid.TryParse(userId, out var userGuid))
            return RedirectToChangePassword("Authentication error. Please sign out and try again.", safeReturn);

        var user = await _userManager.FindByIdAsync(userId);
        if (user is null)
            return RedirectToChangePassword("User not found. Please sign out and try again.", safeReturn);

        var changeResult = await _userManager.ChangePasswordAsync(user, currentPassword, newPassword);
        if (!changeResult.Succeeded)
        {
            var errors = string.Join(" ", changeResult.Errors.Select(e => e.Description));
            _logger.LogWarning("Password change failed: {Errors}", LogSanitizer.Sanitize(errors));
            return RedirectToChangePassword(errors, safeReturn);
        }

        user.PasswordChangeRequired = false;
        await _userManager.UpdateAsync(user);

        // The claims transformation caches the "password change required" claim for five
        // minutes. Drop it now so the next request sees the cleared flag instead of being
        // bounced back to this page (which also blocked the MFA setup redirect).
        HttpContext.RequestServices.GetService<IMemoryCache>()?
            .Remove(DotNetCloudClaimsTransformation.GetCacheKey(user.Id.ToString()));

        // Everything issued under the old password must stop working: OpenIddict access and
        // refresh tokens included. The request token is deliberately not used — closing the tab
        // during a password change must not leave the stolen tokens alive. Then re-issue the cookie
        // so this browser stays signed in under the new credential.
        await _credentialInvalidator.InvalidateAsync(user.Id, "password changed (form)", CancellationToken.None);
        await _signInManager.RefreshSignInAsync(user);

        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = new CallerContext(user.Id, Array.Empty<string>(), CallerType.User),
            ModuleId = "dotnetcloud.core",
            Action = AuditAction.Update,
            EntityType = "User",
            EntityId = user.Id,
            Description = "password-changed",
        });

        _logger.LogInformation("Password changed for user {UserId} (forced change)", user.Id);

        var encodedReturn = Uri.EscapeDataString(safeReturn);
        return LocalRedirect($"/auth/change-password?returnUrl={encodedReturn}&changed=true");
    }

    /// <summary>
    /// Verifies a TOTP code from the authenticator app via form POST.
    /// Must be a real HTTP POST (not Blazor SignalR) so the auth cookie can be set on the response.
    /// </summary>
    [HttpPost("mfa-verify")]
    [AllowAnonymous]
    [RequireAntiforgeryToken]
    public async Task<IActionResult> MfaVerifyAsync(
        [FromForm] string code,
        [FromForm] string? returnUrl = null)
    {
        var safeReturn = IsSafeLocalReturnUrl(returnUrl) ? returnUrl! : "/";

        if (string.IsNullOrWhiteSpace(code))
            return RedirectToMfaVerify("Verification code is required.", safeReturn);

        try
        {
            var result = await _signInManager.TwoFactorAuthenticatorSignInAsync(
                code, isPersistent: true, rememberClient: true);

            if (result.Succeeded)
            {
                var target = await ResolveMfaPostLoginTargetAsync(safeReturn);
                return LocalRedirect(target);
            }

            if (result.IsLockedOut)
            {
                await LogMfaFailureAsync("locked-out");
                return RedirectToMfaVerify("Account locked. Please try again later.", safeReturn);
            }

            // Recovery code fallback: the user still holds the short-lived two-factor cookie, so
            // redeem the code and complete the ordinary cookie sign-in.
            var twoFactorUser = await _signInManager.GetTwoFactorAuthenticationUserAsync();
            if (twoFactorUser is not null
                && MfaService.LooksLikeBackupCode(code)
                && await _mfaService.UseBackupCodeAsync(twoFactorUser.Id, code))
            {
                await _signInManager.SignInAsync(twoFactorUser, isPersistent: true);
                await _auditLogger.LogAsync(new AuditEntry
                {
                    Caller = new CallerContext(twoFactorUser.Id, Array.Empty<string>(), CallerType.User),
                    ModuleId = "dotnetcloud.core",
                    Action = AuditAction.Update,
                    EntityType = "User",
                    EntityId = twoFactorUser.Id,
                    Description = "backup-code-login",
                });
                _logger.LogInformation("MFA completed with a recovery code for user {UserId}", twoFactorUser.Id);
                var backupTarget = await ResolveMfaPostLoginTargetAsync(safeReturn);
                return LocalRedirect(backupTarget);
            }

            await LogMfaFailureAsync("invalid-code");
            return RedirectToMfaVerify("Invalid verification code.", safeReturn);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "MFA form verification failed");
            await LogMfaFailureAsync("exception");
            return RedirectToMfaVerify($"Verification error: {ex.GetType().Name}", safeReturn);
        }
    }

    /// <summary>
    /// Signs out the current user and clears the auth cookie via form POST.
    /// Must be a real HTTP POST (not Blazor SignalR) so the cookie can be cleared on the response.
    /// </summary>
    [HttpPost("logout")]
    [RequireAntiforgeryToken]
    public async Task<IActionResult> LogoutAsync([FromForm] string? returnUrl = null)
    {
        try
        {
            await _signInManager.SignOutAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SignOutAsync failed");
        }

        // Explicitly clear the auth cookie as well, since SignOutAsync may not
        // always produce a Set-Cookie header that the browser honors before the
        // redirect is followed (Blazor enhanced nav race condition).
        foreach (var cookie in Request.Cookies.Keys)
        {
            if (cookie.StartsWith(".AspNetCore.", StringComparison.OrdinalIgnoreCase)
                || cookie.StartsWith("__Host-.AspNetCore.", StringComparison.OrdinalIgnoreCase)
                || cookie.StartsWith("Identity.", StringComparison.OrdinalIgnoreCase))
            {
                Response.Cookies.Delete(cookie);
            }
        }

        _logger.LogInformation("User logged out via form POST");

        // Actively clear the browser's cookies, HTTP cache, and storage for this origin so no
        // user-specific data (or stale authenticated responses/preferences) survive the logout
        // or leak to a different user who signs in next. Clear-Site-Data is the standard header
        // browsers use to purge this data; Cache-Control/Pragma keep the response uncached.
        Response.Headers["Clear-Site-Data"] = "\"cache\", \"cookies\", \"storage\"";
        Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
        Response.Headers["Pragma"] = "no-cache";

        var userIdClaim = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (Guid.TryParse(userIdClaim, out var loggedOutUserId))
        {
            await _auditLogger.LogAsync(new AuditEntry
            {
                Caller = new CallerContext(loggedOutUserId, Array.Empty<string>(), CallerType.User),
                ModuleId = "dotnetcloud.core",
                Action = AuditAction.Read,
                EntityType = "User",
                EntityId = loggedOutUserId,
                Description = "form-logout",
            });
        }

        var safeReturn = IsSafeLocalReturnUrl(returnUrl) ? returnUrl! : "/auth/login";
        return LocalRedirect(safeReturn);
    }

    private IActionResult RedirectToLogin(string error, string? returnUrl, string? username)
    {
        var safeReturn = IsSafeLocalReturnUrl(returnUrl) ? returnUrl! : "/";
        var encodedError = Uri.EscapeDataString(error);
        var encodedReturn = Uri.EscapeDataString(safeReturn);
        var encodedUsername = Uri.EscapeDataString(username ?? string.Empty);
        return LocalRedirect($"/auth/login?returnUrl={encodedReturn}&error={encodedError}&username={encodedUsername}");
    }

    private IActionResult RedirectToChangePassword(string error, string? returnUrl)
    {
        var safeReturn = IsSafeLocalReturnUrl(returnUrl) ? returnUrl! : "/";
        var encodedError = Uri.EscapeDataString(error);
        var encodedReturn = Uri.EscapeDataString(safeReturn);
        return LocalRedirect($"/auth/change-password?returnUrl={encodedReturn}&error={encodedError}");
    }

    private IActionResult RedirectToMfaVerify(string error, string? returnUrl)
    {
        var safeReturn = IsSafeLocalReturnUrl(returnUrl) ? returnUrl! : "/";
        var encodedError = Uri.EscapeDataString(error);
        var encodedReturn = Uri.EscapeDataString(safeReturn);
        return LocalRedirect($"/auth/mfa-verify?returnUrl={encodedReturn}&error={encodedError}");
    }

    private static bool IsSafeLocalReturnUrl(string? returnUrl)
    {
        return !string.IsNullOrWhiteSpace(returnUrl)
            && returnUrl.StartsWith("/", StringComparison.Ordinal)
            && !returnUrl.StartsWith("//", StringComparison.Ordinal);
    }

    /// <summary>
    /// Determines whether the user must complete TOTP enrollment before continuing.
    /// </summary>
    /// <remarks>
    /// Returns <see langword="false"/> when TOTP is already enabled. Otherwise the
    /// <c>MfaRequiredForAllUsers</c> setting applies to every account, and the
    /// <c>AdminMfaRequired</c> setting applies to administrators only.
    /// </remarks>
    private async Task<bool> RequiresMfaSetupAsync(ApplicationUser user)
    {
        if (await _userManager.GetTwoFactorEnabledAsync(user))
        {
            return false;
        }

        var allUsersSetting = await _adminSettings.GetSettingAsync(
            SystemSettingKeys.CoreModule, SystemSettingKeys.MfaRequiredForAllUsers);
        if (allUsersSetting?.Value == "true")
        {
            return true;
        }

        if (!await _userManager.IsInRoleAsync(user, SystemRoleNames.Administrator))
        {
            return false;
        }

        var adminSetting = await _adminSettings.GetSettingAsync(
            SystemSettingKeys.CoreModule, SystemSettingKeys.AdminMfaRequired);
        return adminSetting?.Value == "true";
    }

    private async Task<string> ResolvePostLoginTargetAsync(string username, string? returnUrl)
    {
        var safeTarget = IsSafeLocalReturnUrl(returnUrl) ? returnUrl! : "/";
        if (!safeTarget.StartsWith(AdminBasePath, StringComparison.OrdinalIgnoreCase))
            return safeTarget;

        var user = await _userManager.FindByNameAsync(username);
        if (user is null)
            return "/";

        var isAdmin = await _userManager.IsInRoleAsync(user, SystemRoleNames.Administrator);

        return isAdmin ? safeTarget : "/";
    }

    private async Task<string> ResolveMfaPostLoginTargetAsync(string returnUrl)
    {
        if (!returnUrl.StartsWith(AdminBasePath, StringComparison.OrdinalIgnoreCase))
            return returnUrl;

        var user = await _signInManager.GetTwoFactorAuthenticationUserAsync();
        if (user is null)
            return "/";

        var isAdmin = await _userManager.IsInRoleAsync(user, SystemRoleNames.Administrator);

        return isAdmin ? returnUrl : "/";
    }

    private async Task LogLoginFailureAsync(string username, string reason)
    {
        var sanitizedUsername = LogSanitizer.Sanitize(username);
        _loginFailures?.RecordFailure(username);
        _logger.LogWarning("Form login failed for {Username}: {Reason}", sanitizedUsername, reason);

        // Resolve the user so the audit entry can carry their ID when the account exists.
        var user = await _userManager.FindByNameAsync(username);
        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = CallerContext.CreateSystemContext(),
            ModuleId = "dotnetcloud.core",
            Action = AuditAction.Read,
            EntityType = "User",
            EntityId = user?.Id ?? Guid.Empty,
            Description = $"form-login-failed:{reason}:{sanitizedUsername}",
        });
    }

    private async Task LogMfaFailureAsync(string reason)
    {
        var user = await _signInManager.GetTwoFactorAuthenticationUserAsync();
        var userId = user?.Id ?? Guid.Empty;
        _logger.LogWarning("MFA login failed for {UserId}: {Reason}", userId, reason);

        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = CallerContext.CreateSystemContext(),
            ModuleId = "dotnetcloud.core",
            Action = AuditAction.Read,
            EntityType = "User",
            EntityId = userId,
            Description = $"mfa-login-failed:{reason}:{LogSanitizer.Sanitize(user?.Email)}",
        });
    }

    private async Task UpdateLastLoginAsync(string username)
    {
        // Use ExecuteUpdateAsync to avoid a second tracked instance conflicting with
        // the ApplicationUser already tracked by PasswordSignInAsync in the same DbContext scope.
        var now = DateTime.UtcNow;
        var normalizedUsername = _userManager.NormalizeName(username);

        try
        {
            var updated = await _userManager.Users
                .Where(u => u.NormalizedUserName == normalizedUsername)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.LastLoginAt, now));
            if (updated == 0)
                _logger.LogWarning("Could not persist LastLoginAt: user not found");
            return;
        }
        catch (InvalidOperationException ex)
        {
            // The in-memory provider used by integration tests does not implement
            // ExecuteUpdate. Fall back to a tracked update so other providers and tests
            // still stamp the last-login time.
            _logger.LogDebug(ex, "Bulk LastLoginAt update unavailable; falling back to a tracked update");
        }

        var user = await _userManager.FindByNameAsync(username);
        if (user is null)
        {
            _logger.LogWarning("Could not persist LastLoginAt: user not found");
            return;
        }

        user.LastLoginAt = now;
        var result = await _userManager.UpdateAsync(user);
        if (!result.Succeeded)
        {
            _logger.LogWarning("Could not persist LastLoginAt: tracked update failed");
        }
    }

}
