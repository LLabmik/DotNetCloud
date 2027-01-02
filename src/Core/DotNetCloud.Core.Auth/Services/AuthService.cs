using System.Web;
using DotNetCloud.Core.Auth.Configuration;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Constants;
using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Events;
using DotNetCloud.Core.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;

namespace DotNetCloud.Core.Auth.Services;

/// <summary>
/// Implements <see cref="IAuthService"/> using ASP.NET Core Identity and OpenIddict.
/// </summary>
/// <remarks>
/// This service handles credential validation and user lifecycle. Actual JWT token
/// issuance occurs at the HTTP endpoint layer via OpenIddict's token endpoint (Phase 0.7).
/// </remarks>
public sealed class AuthService : IAuthService
{
    /// <summary>
    /// Storage quota applied to self-registered demo users: 10 MB.
    /// </summary>
    internal const long DemoUserQuotaBytes = 10L * 1024 * 1024; // 10,485,760 bytes

    private readonly UserManager<ApplicationUser> _userManager;
    private readonly SignInManager<ApplicationUser> _signInManager;
    private readonly IOpenIddictTokenManager _tokenManager;
    private readonly IAccountCredentialInvalidator _credentialInvalidator;
    private readonly IAdminSettingsService _adminSettingsService;
    private readonly ITransactionalEmailSender _emailSender;
    private readonly SmtpOptions _smtpOptions;
    private readonly IAdminEmailSettingsProvider? _adminEmailSettings;
    private readonly IServiceProvider _serviceProvider;
    private readonly IOrganizationMembershipProvisioner _organizationMembershipProvisioner;
    private readonly ILogger<AuthService> _logger;

    /// <summary>
    /// Initializes a new instance of <see cref="AuthService"/>.
    /// </summary>
    public AuthService(
        UserManager<ApplicationUser> userManager,
        SignInManager<ApplicationUser> signInManager,
        IOpenIddictTokenManager tokenManager,
        IAdminSettingsService adminSettingsService,
        ITransactionalEmailSender emailSender,
        IOptions<SmtpOptions> smtpOptions,
        IServiceProvider serviceProvider,
        IAccountCredentialInvalidator credentialInvalidator,
        IOrganizationMembershipProvisioner organizationMembershipProvisioner,
        ILogger<AuthService> logger,
        IAdminEmailSettingsProvider? adminEmailSettings = null)
    {
        _userManager = userManager;
        _signInManager = signInManager;
        _tokenManager = tokenManager;
        _adminSettingsService = adminSettingsService;
        _emailSender = emailSender;
        _smtpOptions = smtpOptions.Value;
        _adminEmailSettings = adminEmailSettings;
        _serviceProvider = serviceProvider;
        _credentialInvalidator = credentialInvalidator;
        _organizationMembershipProvisioner = organizationMembershipProvisioner;
        _logger = logger;
    }

    /// <summary>
    /// Resolves the public base URL used in emailed links: <c>AdminEmail:BaseUrl</c> when set,
    /// then <c>SmtpOptions.BaseUrl</c>.
    /// </summary>
    private async Task<string> GetBaseUrlAsync()
    {
        if (_adminEmailSettings is not null)
        {
            try
            {
                var configured = await _adminEmailSettings.GetEffectiveBaseUrlAsync();
                if (!string.IsNullOrWhiteSpace(configured))
                {
                    return configured;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(
                    ex,
                    "Administrator email settings could not be read; falling back to Smtp:BaseUrl for emailed links.");
            }
        }

        return _smtpOptions.BaseUrl;
    }

    /// <inheritdoc/>
    public async Task<RegisterResponse> RegisterAsync(RegisterRequest request, CallerContext caller)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Check closed system mode — block self-registration if enabled
        var closedSetting = await _adminSettingsService.GetSettingAsync(
            SystemSettingKeys.CoreModule, SystemSettingKeys.ClosedSystemEnabled);

        if (closedSetting?.Value == "true" && !caller.HasRole("Administrator"))
        {
            _logger.LogWarning(
                "Registration blocked: closed system mode is enabled and caller is not an administrator");
            throw new InvalidOperationException(
                "Self-registration is disabled. Contact your system administrator to request an account.");
        }

        // Check demo mode — self-registered users become demo users
        var demoSetting = await _adminSettingsService.GetSettingAsync(
            SystemSettingKeys.CoreModule, SystemSettingKeys.DemoModeEnabled);

        var isDemoMode = demoSetting?.Value == "true";
        var isAdmin = caller.HasRole("Administrator");

        // Defense in depth: mutual exclusion check
        if (isDemoMode && closedSetting?.Value == "true")
        {
            _logger.LogError(
                "Configuration error: both DemoModeEnabled and ClosedSystemEnabled are true");
            throw new InvalidOperationException(
                "System configuration error: Demo Mode and Closed System cannot both be enabled.");
        }

        var isDemoUser = isDemoMode && !isAdmin;

        // Demo slots are limited (admin-configurable, default 50 enabled unexpired accounts).
        var maxDemoAccounts = DemoAccountPolicy.DefaultMaxActiveAccounts;
        if (isDemoUser)
        {
            var limitSetting = await _adminSettingsService.GetSettingAsync(
                SystemSettingKeys.CoreModule, SystemSettingKeys.DemoMaxActiveAccounts);
            maxDemoAccounts = DemoAccountPolicy.ResolveMaxActiveAccounts(limitSetting?.Value);
        }

        var user = new ApplicationUser
        {
            UserName = request.Username,
            Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim(),
            DisplayName = string.IsNullOrWhiteSpace(request.DisplayName)
                ? request.Username
                : request.DisplayName.Trim(),
            Locale = request.Locale,
            Timezone = request.Timezone,
            IsDemoUser = isDemoUser,
        };

        // Use PasswordChangeRequired from the request (set by admin form).
        // Non-admin callers (self-registration) leave this false by default.
        if (isAdmin)
        {
            user.PasswordChangeRequired = request.PasswordChangeRequired;
        }

        // Demo slots are limited (admin-configurable, default 50 enabled unexpired accounts).
        // Check capacity before the display-name lookup so a full demo pool is reported as such
        // instead of as a display-name collision. DemoAccountPolicy.CreateAccountAsync re-checks
        // under its gate when the account is actually created.
        if (isDemoUser)
        {
            var capacity = await DemoAccountPolicy.CheckCapacityAsync(
                _userManager.Users, maxDemoAccounts, DateTime.UtcNow);
            if (!capacity.CanCreate)
            {
                _logger.LogWarning(
                    "Registration blocked: demo account limit reached ({Limit} active demo accounts)",
                    maxDemoAccounts);
                throw new DemoAccountLimitReachedException(
                    DemoAccountPolicy.BuildLimitReachedMessage(maxDemoAccounts, capacity.NextSlotAvailableAtUtc));
            }
        }

        // Display names are the names other users see — they must be unique (case-insensitive).
        var displayNameTaken = _userManager.Users.Any(u =>
            u.Id != user.Id &&
            u.DisplayName.ToLower() == user.DisplayName.ToLower());

        if (displayNameTaken)
        {
            _logger.LogWarning(
                "Registration failed: display name {DisplayName} already in use (username {Username})",
                LogSanitizer.Sanitize(user.DisplayName),
                LogSanitizer.Sanitize(user.UserName!));
            throw new InvalidOperationException(
                $"Display name '{user.DisplayName}' is already in use. Please choose a different display name.");
        }

        IdentityResult result;
        if (isDemoUser)
        {
            try
            {
                result = await DemoAccountPolicy.CreateAccountAsync(
                    _userManager.Users,
                    _userManager,
                    user,
                    request.Password,
                    maxDemoAccounts,
                    DateTime.UtcNow);
            }
            catch (DemoAccountLimitReachedException)
            {
                _logger.LogWarning(
                    "Registration blocked: demo account limit reached ({Limit} active demo accounts)",
                    maxDemoAccounts);
                throw;
            }
        }
        else
        {
            result = await _userManager.CreateAsync(user, request.Password);
        }

        if (!result.Succeeded)
        {
            var errors = string.Join(", ", result.Errors.Select(e => $"{e.Code}: {e.Description}"));
            _logger.LogWarning("Registration failed for {Username}: {Errors}", LogSanitizer.Sanitize(request.Username), LogSanitizer.Sanitize(errors));
            throw new InvalidOperationException($"Registration failed: {errors}");
        }

        _logger.LogInformation(
            "User {UserId} registered with username {Username} (DemoUser={IsDemoUser})",
            user.Id, LogSanitizer.Sanitize(user.UserName!), isDemoUser);

        // Set 10 MB quota for demo users
        if (isDemoUser)
        {
            await SetDemoUserQuotaAsync(user.Id, caller);
        }

        // Join the default organization so the built-in "All Users" group resolves for the new
        // account. Admin shared-folder grants (media libraries, shared folders) are attached to
        // that group; without a membership the Files module fails closed and stream/download
        // requests 404. Best-effort: registration must succeed even if the directory tables are
        // unavailable, and the start-up convergence step backfills anything missed.
        try
        {
            await _organizationMembershipProvisioner.EnsureDefaultOrganizationMembershipAsync(user.Id);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to add user {UserId} to the default organization; the start-up backfill will retry.",
                user.Id);
        }

        // Signal account creation so the core can provision administrator-managed default content.
        // Best-effort: registration must succeed even when the Files module is down; the start-up
        // convergence sweep will catch the account up later.
        // In closed system mode accounts are created by an administrator, so name the creator.
        Guid? createdByUserId = null;
        string? createdByUserName = null;
        if (isAdmin && string.Equals(closedSetting?.Value, "true", StringComparison.OrdinalIgnoreCase))
        {
            createdByUserId = caller.UserId;
            var creator = await _userManager.FindByIdAsync(caller.UserId.ToString());
            createdByUserName = creator?.UserName;
        }

        await PublishUserCreatedAsync(user, isDemoUser, createdByUserId, createdByUserName);

        var requiresEmailConfirmation = _userManager.Options.SignIn.RequireConfirmedEmail;
        if (requiresEmailConfirmation && user.Email is not null)
        {
            var confirmToken = await _userManager.GenerateEmailConfirmationTokenAsync(user);
            _logger.LogInformation(
                "Email confirmation token generated for user {UserId}", user.Id);

            var encodedToken = HttpUtility.UrlEncode(confirmToken);
            var confirmBaseUrl = (await GetBaseUrlAsync()).TrimEnd('/');
            var confirmUrl = $"{confirmBaseUrl}/auth/confirm-email?userId={user.Id}&token={encodedToken}";
            var htmlBody = $"""
                <p>Welcome to DotNetCloud!</p>
                <p>Please confirm your email address by clicking the link below:</p>
                <p><a href="{confirmUrl}">Confirm Email</a></p>
                <p>If the link does not work, copy and paste this URL into your browser:</p>
                <p>{confirmUrl}</p>
                """;

            try
            {
                await _emailSender.SendAsync(user.Email!, user.DisplayName ?? user.Email!,
                    "Confirm your DotNetCloud account", htmlBody);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to send confirmation email");
            }
        }

        return new RegisterResponse
        {
            UserId = user.Id,
            Email = user.Email,
            RequiresEmailConfirmation = requiresEmailConfirmation && user.Email is not null,
        };
    }

    /// <summary>
    /// Publishes <see cref="UserCreatedEvent"/> on a best-effort basis.
    /// </summary>
    private async Task PublishUserCreatedAsync(
        ApplicationUser user,
        bool isDemoUser,
        Guid? createdByUserId = null,
        string? createdByUserName = null)
    {
        try
        {
            if (_serviceProvider.GetService(typeof(IEventBus)) is not IEventBus eventBus)
                return;

            await eventBus.PublishAsync(new UserCreatedEvent
            {
                EventId = Guid.CreateVersion7(),
                CreatedAt = DateTime.UtcNow,
                UserId = user.Id,
                UserName = user.UserName ?? string.Empty,
                DisplayName = user.DisplayName,
                IsDemoUser = isDemoUser,
                CreatedByUserId = createdByUserId,
                CreatedByUserName = createdByUserName
            }, CallerContext.CreateSystemContext());
        }
        catch (Exception ex)
        {
            // Registration already succeeded; a failed publication is retried by the startup sweep.
            _logger.LogError(ex, "Failed to publish UserCreatedEvent for user {UserId}", user.Id);
        }
    }

    /// <summary>
    /// Sets a 10 MB storage quota for a newly registered demo user.
    /// Resolves <c>IQuotaService</c> from the Files module at runtime via
    /// <see cref="IServiceProvider"/> to avoid a compile-time project reference.
    /// </summary>
    private async Task SetDemoUserQuotaAsync(Guid userId, CallerContext caller)
    {
        try
        {
            // Resolve IQuotaService at runtime (lives in Files module, not a
            // compile-time dependency of Core.Auth). Using the interface from
            // the shared SDK is not possible, so we use reflection-free
            // service locator with the concrete interface name.
            var quotaServiceType = Type.GetType(
                "DotNetCloud.Modules.Files.Services.IQuotaService, DotNetCloud.Modules.Files",
                throwOnError: false);

            if (quotaServiceType is not null)
            {
                var quotaService = _serviceProvider.GetService(quotaServiceType);
                if (quotaService is not null)
                {
                    var setQuotaMethod = quotaServiceType.GetMethod("SetQuotaAsync");
                    if (setQuotaMethod is not null)
                    {
                        var task = (Task)setQuotaMethod.Invoke(quotaService,
                            [userId, DemoUserQuotaBytes, caller, CancellationToken.None])!;
                        await task;

                        _logger.LogInformation(
                            "Set {QuotaBytes} bytes demo quota for user {UserId}",
                            DemoUserQuotaBytes,
                            userId);
                    }
                }
                else
                {
                    _logger.LogWarning(
                        "IQuotaService not available in DI; demo quota not set for user {UserId}",
                        userId);
                }
            }
            else
            {
                _logger.LogWarning(
                    "Files module not loaded; demo quota not set for user {UserId}",
                    userId);
            }
        }
        catch (Exception ex)
        {
            // Quota setting is best-effort for demo mode; don't fail registration
            _logger.LogWarning(
                ex,
                "Failed to set demo quota for user {UserId}",
                userId);
        }
    }

    /// <inheritdoc/>
    public async Task<LoginResponse> LoginAsync(LoginRequest request, CallerContext caller)
    {
        ArgumentNullException.ThrowIfNull(request);

        var user = await _userManager.FindByNameAsync(request.Username);
        if (user is null)
        {
            _logger.LogWarning("Login failed: user not found for username {Username}", LogSanitizer.Sanitize(request.Username));
            throw new UnauthorizedAccessException("Invalid credentials.");
        }

        if (!user.IsActive)
        {
            _logger.LogWarning("Login failed: account {UserId} is inactive", user.Id);
            throw new UnauthorizedAccessException("Account is disabled.");
        }

        // Check lockout before validating password to avoid timing differences
        if (await _userManager.IsLockedOutAsync(user))
        {
            _logger.LogWarning("Login failed: account {UserId} is locked out", user.Id);
            throw new UnauthorizedAccessException("Account is locked. Try again later.");
        }

        var passwordValid = await _userManager.CheckPasswordAsync(user, request.Password);
        if (!passwordValid)
        {
            await _userManager.AccessFailedAsync(user);
            _logger.LogWarning("Login failed: invalid password for user {UserId}", user.Id);
            throw new UnauthorizedAccessException("Invalid credentials.");
        }

        // If user has MFA enabled and no TOTP code was supplied, signal that MFA is required
        if (await _userManager.GetTwoFactorEnabledAsync(user) &&
            string.IsNullOrEmpty(request.TotpCode))
        {
            _logger.LogInformation("MFA required for user {UserId}", user.Id);
            throw new InvalidOperationException("MFA_REQUIRED");
        }

        if (!string.IsNullOrEmpty(request.TotpCode))
        {
            var totpValid = await _userManager.VerifyTwoFactorTokenAsync(
                user,
                _userManager.Options.Tokens.AuthenticatorTokenProvider,
                request.TotpCode);

            if (!totpValid)
            {
                // Count the failure: a wrong code must move the account toward lockout just
                // like a wrong password. Resetting the counter below would otherwise let an
                // attacker brute-force the six-digit code forever with a phished password.
                await _userManager.AccessFailedAsync(user);
                _logger.LogWarning("Login failed: invalid TOTP code for user {UserId}", user.Id);
                throw new UnauthorizedAccessException("Invalid MFA code.");
            }
        }

        // Every credential step succeeded — only now clear the failure counter.
        await _userManager.ResetAccessFailedCountAsync(user);

        // In closed system mode, do not issue tokens until password is changed
        if (user.PasswordChangeRequired)
        {
            _logger.LogWarning(
                "Login blocked for user {UserId}: password change required (closed system mode)", user.Id);
            throw new InvalidOperationException("PASSWORD_CHANGE_REQUIRED");
        }

        // When an administrator requires TOTP for all users, do not issue tokens until the
        // account has enrolled. Enrollment is only offered by the web UI, so API clients must
        // ask the user to complete setup there before their next sign-in attempt.
        if (!await _userManager.GetTwoFactorEnabledAsync(user))
        {
            var allUsersMfaSetting = await _adminSettingsService.GetSettingAsync(
                SystemSettingKeys.CoreModule, SystemSettingKeys.MfaRequiredForAllUsers);
            if (allUsersMfaSetting?.Value == "true")
            {
                _logger.LogWarning(
                    "Login blocked for user {UserId}: TOTP enrollment required by administrator", user.Id);
                throw new InvalidOperationException("MFA_SETUP_REQUIRED");
            }
        }

        user.LastLoginAt = DateTime.UtcNow;
        var lastLoginUpdate = await _userManager.UpdateAsync(user);
        if (!lastLoginUpdate.Succeeded)
        {
            var errors = string.Join(", ", lastLoginUpdate.Errors.Select(e => e.Description));
            _logger.LogWarning("Could not update LastLoginAt for user {UserId}: {Errors}", user.Id, errors);
        }

        _logger.LogInformation("User {UserId} authenticated successfully", user.Id);

        // Actual JWT token issuance happens at the HTTP endpoint layer via OpenIddict.
        // Return user identity information; the endpoint layer populates token fields.
        return new LoginResponse
        {
            UserId = user.Id,
            DisplayName = user.DisplayName,
            AccessToken = string.Empty,   // Populated by OpenIddict endpoint
            RefreshToken = string.Empty,  // Populated by OpenIddict endpoint
            ExpiresIn = 0,
            TokenType = "Bearer",
        };
    }

    /// <inheritdoc/>
    public async Task LogoutAsync(Guid userId, string? refreshToken, CallerContext caller)
    {
        if (refreshToken is not null)
        {
            // Revoke the specific refresh token
            var token = await _tokenManager.FindByReferenceIdAsync(refreshToken);
            if (token is not null)
            {
                await _tokenManager.TryRevokeAsync(token);
                _logger.LogInformation("Revoked refresh token for user {UserId}", userId);
            }
        }
        else
        {
            // Revoke all tokens for the subject
            var subject = userId.ToString();
            await foreach (var token in _tokenManager.FindBySubjectAsync(subject))
            {
                await _tokenManager.TryRevokeAsync(token);
            }
            _logger.LogInformation("Revoked all tokens for user {UserId}", userId);
        }
    }

    /// <inheritdoc/>
    public async Task<bool> ConfirmEmailAsync(Guid userId, string token)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return false;
        }

        var result = await _userManager.ConfirmEmailAsync(user, token);
        if (result.Succeeded)
        {
            _logger.LogInformation("Email confirmed for user {UserId}", userId);
        }

        return result.Succeeded;
    }

    /// <inheritdoc/>
    public async Task InitiatePasswordResetAsync(string usernameOrEmail)
    {
        var user = await _userManager.FindByNameAsync(usernameOrEmail)
            ?? await _userManager.FindByEmailAsync(usernameOrEmail);

        if (user is null)
        {
            // Don't reveal whether the account exists (security best practice) and
            // don't write the supplied username/email (PII) to the log.
            _logger.LogInformation("Password reset requested for an unknown account");
            return;
        }

        if (string.IsNullOrEmpty(user.Email))
        {
            _logger.LogInformation(
                "Password reset requested for account {UserId} with no email on file", user.Id);
            return;
        }

        var token = await _userManager.GeneratePasswordResetTokenAsync(user);
        _logger.LogInformation(
            "Password reset token generated for user {UserId}", user.Id);

        var encodedToken = HttpUtility.UrlEncode(token);
        var encodedUsername = HttpUtility.UrlEncode(user.UserName!);
        var resetBaseUrl = (await GetBaseUrlAsync()).TrimEnd('/');
        var resetUrl = $"{resetBaseUrl}/auth/reset-password?username={encodedUsername}&token={encodedToken}";
        var htmlBody = $"""
            <p>A password reset was requested for your DotNetCloud account.</p>
            <p>Your username is: {user.UserName}</p>
            <p>Click the link below to reset your password:</p>
            <p><a href="{resetUrl}">Reset Password</a></p>
            <p>If the link does not work, copy and paste this URL into your browser:</p>
            <p>{resetUrl}</p>
            <p>If you did not request this, you can safely ignore this email.</p>
            """;

        try
        {
            await _emailSender.SendAsync(user.Email!, user.DisplayName ?? user.UserName!,
                "Reset your DotNetCloud password", htmlBody);
        }
        catch (Exception ex)
        {
            // Never put the address in the log event: it is attacker-supplied on the forgot-password
            // path and the repo rule forbids logging account identifiers at all.
            _logger.LogError(ex, "Failed to send a password reset email.");
        }
    }

    /// <inheritdoc/>
    public async Task<bool> ResetPasswordAsync(ResetPasswordRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var user = await _userManager.FindByNameAsync(request.Username);
        if (user is null)
        {
            return false;
        }

        var result = await _userManager.ResetPasswordAsync(user, request.Token, request.NewPassword);
        if (result.Succeeded)
        {
            // The old password can no longer be used to recover the account, so nothing issued
            // under it may keep working.
            await _credentialInvalidator.InvalidateAsync(user.Id, "password reset");
            _logger.LogInformation("Password reset for user {UserId}", user.Id);
        }
        else
        {
            var errors = string.Join(", ", result.Errors.Select(e => e.Description));
            _logger.LogWarning("Password reset failed for {UserId}: {Errors}", user.Id, errors);
        }

        return result.Succeeded;
    }

    /// <inheritdoc/>
    public async Task<bool> ChangePasswordAsync(Guid userId, ChangePasswordRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            _logger.LogWarning("Password change failed: user {UserId} not found", userId);
            return false;
        }

        var result = await _userManager.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (result.Succeeded)
        {
            // Sessions opened with the previous password must not survive the change.
            await _credentialInvalidator.InvalidateAsync(userId, "password changed");
            _logger.LogInformation("Password changed for user {UserId}", userId);
        }
        else
        {
            var errors = string.Join(", ", result.Errors.Select(e => e.Description));
            _logger.LogWarning("Password change failed for {UserId}: {Errors}", userId, errors);
        }

        return result.Succeeded;
    }

    /// <inheritdoc/>
    public async Task<UserProfileResponse?> GetUserProfileAsync(Guid userId)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return null;
        }

        var roles = await _userManager.GetRolesAsync(user);
        var isMfaEnabled = await _userManager.GetTwoFactorEnabledAsync(user);

        return new UserProfileResponse
        {
            UserId = user.Id,
            Username = user.UserName ?? string.Empty,
            Email = user.Email,
            DisplayName = user.DisplayName,
            AvatarUrl = user.AvatarUrl,
            Locale = user.Locale,
            Timezone = user.Timezone,
            Roles = roles.ToList().AsReadOnly(),
            IsMfaEnabled = isMfaEnabled,
            CreatedAt = user.CreatedAt,
            LastLoginAt = user.LastLoginAt,
        };
    }
}
