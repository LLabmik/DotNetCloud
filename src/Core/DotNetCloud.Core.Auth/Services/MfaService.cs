using System.Security.Cryptography;
using System.Text;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Auth;
using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
namespace DotNetCloud.Core.Auth.Services;

/// <summary>
/// Implements <see cref="IMfaService"/> using ASP.NET Core Identity TOTP and the
/// <see cref="UserBackupCode"/> table for hashed backup codes.
/// </summary>
public sealed class MfaService : IMfaService
{
    private const int BackupCodeCount = 10;
    private const int BackupCodeLength = 10;
    private const string BackupCodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    // A salted, deliberately-slow PBKDF2 hash. The old bare SHA-256 let a leaked table be
    // brute-forced offline in minutes; this makes each guess expensive even with the data.
    private static readonly PasswordHasher<ApplicationUser> BackupCodeHasher = new();

    private readonly UserManager<ApplicationUser> _userManager;
    private readonly CoreDbContext _dbContext;
    private readonly ILogger<MfaService> _logger;

    /// <summary>
    /// Initializes a new instance of <see cref="MfaService"/>.
    /// </summary>
    public MfaService(
        UserManager<ApplicationUser> userManager,
        CoreDbContext dbContext,
        ILogger<MfaService> logger)
    {
        _userManager = userManager;
        _dbContext = dbContext;
        _logger = logger;
    }

    /// <inheritdoc/>
    public async Task<TotpSetupResponse> GetTotpSetupAsync(Guid userId)
    {
        var user = await FindUserAsync(userId);

        // A live authenticator key must never be readable through this path: anyone holding a
        // stolen session could copy the seed and satisfy MFA forever. Re-setup requires
        // disabling MFA first (or using the regenerate path while it is off).
        if (await _userManager.GetTwoFactorEnabledAsync(user))
        {
            throw new InvalidOperationException(
                "The authenticator key cannot be read while two-factor authentication is enabled.");
        }

        return await BuildSetupResponseAsync(user);
    }

    /// <inheritdoc/>
    public async Task<TotpSetupResponse> RegenerateTotpSetupAsync(Guid userId)
    {
        var user = await FindUserAsync(userId);

        if (await _userManager.GetTwoFactorEnabledAsync(user))
        {
            throw new InvalidOperationException(
                "The authenticator key cannot be regenerated while two-factor authentication is enabled.");
        }

        await _userManager.ResetAuthenticatorKeyAsync(user);

        // A fresh setup invalidates recovery codes that belonged to the previous key.
        var staleCodes = await _dbContext.UserBackupCodes
            .Where(c => c.UserId == userId)
            .ToListAsync();
        if (staleCodes.Count > 0)
        {
            _dbContext.UserBackupCodes.RemoveRange(staleCodes);
            await _dbContext.SaveChangesAsync();
        }

        _logger.LogInformation("TOTP authenticator key regenerated for user {UserId}", userId);

        return await BuildSetupResponseAsync(user);
    }

    /// <inheritdoc/>
    public async Task<MfaStatusResponse> GetStatusAsync(Guid userId)
    {
        var user = await FindUserAsync(userId);

        var isEnabled = await _userManager.GetTwoFactorEnabledAsync(user);
        var key = await _userManager.GetAuthenticatorKeyAsync(user);
        var remainingCodes = await _dbContext.UserBackupCodes
            .CountAsync(c => c.UserId == userId && !c.IsUsed);

        return new MfaStatusResponse
        {
            IsMfaEnabled = isEnabled,
            HasPreviousAuthenticator = !string.IsNullOrEmpty(key),
            RecoveryCodesRemaining = remainingCodes,
        };
    }

    /// <inheritdoc/>
    public async Task<bool> VerifyTotpAsync(Guid userId, string code)
    {
        var user = await FindUserAsync(userId);

        var isValid = await _userManager.VerifyTwoFactorTokenAsync(
            user,
            _userManager.Options.Tokens.AuthenticatorTokenProvider,
            code);

        if (isValid)
        {
            _logger.LogInformation("TOTP verified successfully for user {UserId}", userId);
        }
        else
        {
            _logger.LogWarning("TOTP verification failed for user {UserId}", userId);
        }

        return isValid;
    }

    /// <inheritdoc/>
    public async Task<BackupCodesResponse> GenerateBackupCodesAsync(Guid userId)
    {
        // Invalidate existing codes by removing them
        var existingCodes = await _dbContext.UserBackupCodes
            .Where(c => c.UserId == userId)
            .ToListAsync();

        _dbContext.UserBackupCodes.RemoveRange(existingCodes);

        var plaintextCodes = new List<string>(BackupCodeCount);
        var now = DateTime.UtcNow;

        for (var i = 0; i < BackupCodeCount; i++)
        {
            var code = GenerateRandomCode(BackupCodeLength);
            plaintextCodes.Add(code);

            _dbContext.UserBackupCodes.Add(new UserBackupCode
            {
                Id = Guid.CreateVersion7(),
                UserId = userId,
                CodeHash = HashCode(code),
                IsUsed = false,
                CreatedAt = now,
            });
        }

        await _dbContext.SaveChangesAsync();
        _logger.LogInformation(
            "Generated {Count} backup codes for user {UserId}", BackupCodeCount, userId);

        return new BackupCodesResponse { Codes = plaintextCodes.AsReadOnly() };
    }

    /// <inheritdoc/>
    public async Task<bool> UseBackupCodeAsync(Guid userId, string code)
    {
        // Hashes are salted, so the stored value cannot be compared in the query; check the
        // (at most ten) unused codes for this user instead.
        var unusedCodes = await _dbContext.UserBackupCodes
            .AsTracking()
            .Where(c => c.UserId == userId && !c.IsUsed)
            .ToListAsync();

        var backupCode = unusedCodes.FirstOrDefault(c => VerifyCode(c.CodeHash, code));

        if (backupCode is null)
        {
            _logger.LogWarning("Backup code redemption failed for user {UserId}", userId);
            return false;
        }

        backupCode.IsUsed = true;
        backupCode.UsedAt = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync();
        _logger.LogInformation("Backup code redeemed for user {UserId}", userId);
        return true;
    }

    /// <inheritdoc/>
    public async Task DisableMfaAsync(Guid userId)
    {
        var user = await FindUserAsync(userId);

        await _userManager.SetTwoFactorEnabledAsync(user, false);

        // The authenticator key is deliberately kept: the user can re-enable MFA with the entry
        // already in their authenticator app, or explicitly clear it by starting a fresh setup.
        // Recovery codes are removed because they belong to the configuration being switched off.

        var codes = await _dbContext.UserBackupCodes
            .Where(c => c.UserId == userId)
            .ToListAsync();

        _dbContext.UserBackupCodes.RemoveRange(codes);
        await _dbContext.SaveChangesAsync();

        _logger.LogInformation(
            "MFA disabled for user {UserId}; authenticator key retained for reuse", userId);
    }

    /// <inheritdoc/>
    public async Task<bool> VerifyReauthenticationAsync(Guid userId, string? password, string? code)
    {
        if (string.IsNullOrWhiteSpace(password) && string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        var user = await FindUserAsync(userId);

        if (await _userManager.IsLockedOutAsync(user))
        {
            _logger.LogWarning("Re-authentication refused for user {UserId}: the account is locked out", userId);
            return false;
        }

        var verified = false;

        if (!string.IsNullOrWhiteSpace(code))
        {
            verified = await VerifyTotpAsync(userId, code)
                || (LooksLikeBackupCode(code) && await UseBackupCodeAsync(userId, code));
        }
        else if (!string.IsNullOrWhiteSpace(password))
        {
            verified = await _userManager.CheckPasswordAsync(user, password);
        }

        if (verified)
        {
            await _userManager.ResetAccessFailedCountAsync(user);
            return true;
        }

        // The same failure budget as the login endpoint. Without it a stolen session could guess the
        // account password (or a 6-digit code) at the authenticated rate limit with no lockout.
        await _userManager.AccessFailedAsync(user);
        _logger.LogWarning("Re-authentication failed for user {UserId}", userId);
        return false;
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="code"/> has the shape of a generated
    /// recovery code. Lets callers skip the ten PBKDF2 verifications for ordinary 6-digit guesses.
    /// </summary>
    /// <param name="code">The submitted verification code.</param>
    /// <returns>True when the value can only be a recovery code.</returns>
    public static bool LooksLikeBackupCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        var normalized = NormalizeCode(code);
        if (normalized.Length != BackupCodeLength)
        {
            return false;
        }

        foreach (var ch in normalized)
        {
            if (BackupCodeAlphabet.IndexOf(ch) < 0)
            {
                return false;
            }
        }

        return true;
    }

    // ---------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------

    private async Task<ApplicationUser> FindUserAsync(Guid userId)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            throw new InvalidOperationException($"User {userId} not found.");
        }

        return user;
    }

    private async Task<TotpSetupResponse> BuildSetupResponseAsync(ApplicationUser user)
    {
        var key = await _userManager.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrEmpty(key))
        {
            await _userManager.ResetAuthenticatorKeyAsync(user);
            key = await _userManager.GetAuthenticatorKeyAsync(user);
        }

        var accountLabel = user.UserName ?? user.Email ?? user.Id.ToString();
        var qrCodeUri = GenerateQrCodeUri(accountLabel, key!);

        var remainingCodes = await _dbContext.UserBackupCodes
            .CountAsync(c => c.UserId == user.Id && !c.IsUsed);

        return new TotpSetupResponse
        {
            SharedKey = FormatKey(key!),
            QrCodeUri = qrCodeUri,
            RecoveryCodesRemaining = remainingCodes,
        };
    }

    private static string NormalizeCode(string code) =>
        code.Trim().Replace("-", string.Empty).Replace(" ", string.Empty).ToUpperInvariant();

    private static string HashCode(string code) =>
        BackupCodeHasher.HashPassword(null!, NormalizeCode(code));

    private static bool VerifyCode(string storedHash, string code) =>
        BackupCodeHasher.VerifyHashedPassword(null!, storedHash, NormalizeCode(code))
        != PasswordVerificationResult.Failed;

    private static string GenerateRandomCode(int length)
    {
        var result = new char[length];
        using var rng = RandomNumberGenerator.Create();
        var buffer = new byte[length];
        rng.GetBytes(buffer);
        for (var i = 0; i < length; i++)
        {
            result[i] = BackupCodeAlphabet[buffer[i] % BackupCodeAlphabet.Length];
        }

        return new string(result);
    }

    private static string FormatKey(string unformattedKey)
    {
        var result = new StringBuilder();
        var currentPosition = 0;
        while (currentPosition + 4 < unformattedKey.Length)
        {
            result.Append(unformattedKey.AsSpan(currentPosition, 4));
            result.Append(' ');
            currentPosition += 4;
        }

        if (currentPosition < unformattedKey.Length)
        {
            result.Append(unformattedKey.AsSpan(currentPosition));
        }

        return result.ToString().ToLowerInvariant();
    }

    private static string GenerateQrCodeUri(string email, string unformattedKey)
    {
        var encodedEmail = Uri.EscapeDataString(email);
        var encodedKey = Uri.EscapeDataString(unformattedKey);
        return $"otpauth://totp/DotNetCloud:{encodedEmail}?secret={encodedKey}&issuer=DotNetCloud";
    }
}
