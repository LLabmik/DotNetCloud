using System.Security.Cryptography;
using System.Text;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Settings;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace DotNetCloud.Core.Server.Services;

/// <summary>
/// Status of a user's Subsonic credential. Never contains the secret.
/// </summary>
/// <param name="HasCredential">Whether a credential is configured.</param>
/// <param name="UpdatedAt">When it was last created or rotated.</param>
public sealed record SubsonicCredentialStatus(bool HasCredential, DateTime? UpdatedAt);

/// <summary>
/// A freshly generated Subsonic credential. The secret is returned exactly once.
/// </summary>
/// <param name="Secret">The plaintext app password shown to the user.</param>
/// <param name="CreatedAt">When it was created.</param>
public sealed record SubsonicCredentialSecret(string Secret, DateTime CreatedAt);

/// <summary>
/// Manages the per-user Subsonic app password.
/// </summary>
public interface ISubsonicCredentialService
{
    /// <summary>Gets whether a credential exists, without revealing it.</summary>
    /// <param name="userId">User id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The credential status.</returns>
    Task<SubsonicCredentialStatus> GetStatusAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Creates a new random credential, replacing any previous one.</summary>
    /// <param name="userId">User id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The plaintext secret, returned once.</returns>
    Task<SubsonicCredentialSecret> RotateAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Removes the credential so Subsonic clients stop working.</summary>
    /// <param name="userId">User id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when a credential was removed.</returns>
    Task<bool> RevokeAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Verifies a plaintext password or an MD5(password + salt) token.</summary>
    /// <param name="userId">User id.</param>
    /// <param name="password">Plaintext password, when supplied.</param>
    /// <param name="token">Hex MD5 token, when supplied.</param>
    /// <param name="salt">Salt for the token, when supplied.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the credential matches.</returns>
    Task<bool> VerifyAsync(
        Guid userId,
        string? password,
        string? token,
        string? salt,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Stores the Subsonic app password encrypted with the host's DataProtection key ring.
/// </summary>
/// <remarks>
/// The secret only has to be reversible, not password-derived: Subsonic token authentication is
/// <c>md5(secret + salt)</c>, which cannot be computed from a one-way hash. It is therefore
/// encrypted at rest with DataProtection and never returned after creation. The row is an ordinary
/// <see cref="UserSetting"/> so no schema migration is required.
/// </remarks>
internal sealed class SubsonicCredentialService : ISubsonicCredentialService
{
    /// <summary>Module namespace for the generated <see cref="UserSetting"/> row.</summary>
    internal const string ModuleName = "dotnetcloud.music";

    /// <summary>Key for the generated <see cref="UserSetting"/> row.</summary>
    internal const string SettingKey = "subsonic.credential";

    private const int SecretByteCount = 32;

    private readonly IDbContextFactory _dbContextFactory;
    private readonly IDataProtector _protector;

    /// <summary>Initializes a new instance of the <see cref="SubsonicCredentialService"/> class.</summary>
    /// <param name="dbContextFactory">Database context factory.</param>
    /// <param name="dataProtectionProvider">DataProtection provider used to encrypt the secret.</param>
    public SubsonicCredentialService(
        IDbContextFactory dbContextFactory,
        IDataProtectionProvider dataProtectionProvider)
    {
        ArgumentNullException.ThrowIfNull(dbContextFactory);
        ArgumentNullException.ThrowIfNull(dataProtectionProvider);

        _dbContextFactory = dbContextFactory;
        _protector = dataProtectionProvider.CreateProtector("DotNetCloud.Subsonic.Credential.v1");
    }

    /// <inheritdoc />
    public async Task<SubsonicCredentialStatus> GetStatusAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var dbContext = _dbContextFactory.CreateDbContext();
        var row = await dbContext.UserSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.UserId == userId && s.Module == ModuleName && s.Key == SettingKey, cancellationToken);

        return new SubsonicCredentialStatus(row is not null, row?.UpdatedAt);
    }

    /// <inheritdoc />
    public async Task<SubsonicCredentialSecret> RotateAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var secret = Base64UrlEncode(RandomNumberGenerator.GetBytes(SecretByteCount));
        var protectedValue = _protector.Protect(secret);
        var now = DateTime.UtcNow;

        await using var dbContext = _dbContextFactory.CreateDbContext();
        var row = await dbContext.UserSettings
            .AsTracking()
            .FirstOrDefaultAsync(s => s.UserId == userId && s.Module == ModuleName && s.Key == SettingKey, cancellationToken);

        if (row is null)
        {
            row = new UserSetting
            {
                Id = Guid.CreateVersion7(),
                UserId = userId,
                Module = ModuleName,
                Key = SettingKey,
                Value = protectedValue,
                Description = "Subsonic app password (encrypted; rotate to replace)",
                IsEncrypted = true,
                UpdatedAt = now,
            };
            dbContext.UserSettings.Add(row);
        }
        else
        {
            row.Value = protectedValue;
            row.IsEncrypted = true;
            row.Description = "Subsonic app password (encrypted; rotate to replace)";
            row.UpdatedAt = now;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return new SubsonicCredentialSecret(secret, now);
    }

    /// <inheritdoc />
    public async Task<bool> RevokeAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var dbContext = _dbContextFactory.CreateDbContext();
        var row = await dbContext.UserSettings
            .AsTracking()
            .FirstOrDefaultAsync(s => s.UserId == userId && s.Module == ModuleName && s.Key == SettingKey, cancellationToken);

        if (row is null)
        {
            return false;
        }

        dbContext.UserSettings.Remove(row);
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <inheritdoc />
    public async Task<bool> VerifyAsync(
        Guid userId,
        string? password,
        string? token,
        string? salt,
        CancellationToken cancellationToken = default)
    {
        await using var dbContext = _dbContextFactory.CreateDbContext();
        var row = await dbContext.UserSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.UserId == userId && s.Module == ModuleName && s.Key == SettingKey, cancellationToken);

        if (row is null)
        {
            return false;
        }

        string secret;
        try
        {
            secret = _protector.Unprotect(row.Value);
        }
        catch (CryptographicException)
        {
            // The key ring changed or the row was overwritten with a non-protected value.
            return false;
        }

        if (!string.IsNullOrEmpty(password))
        {
            return FixedTimeEquals(password, secret);
        }

        if (!string.IsNullOrEmpty(token) && !string.IsNullOrEmpty(salt))
        {
            var expected = Convert.ToHexStringLower(
                MD5.HashData(Encoding.UTF8.GetBytes(secret + salt)));
            return FixedTimeEquals(token.ToLowerInvariant(), expected);
        }

        return false;
    }

    private static bool FixedTimeEquals(string left, string right)
    {
        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);

        if (leftBytes.Length != rightBytes.Length)
        {
            // Still touch both buffers so the compare does not shortcut on length alone.
            CryptographicOperations.FixedTimeEquals(rightBytes, rightBytes);
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private static string Base64UrlEncode(byte[] value) =>
        Convert.ToBase64String(value)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
}
