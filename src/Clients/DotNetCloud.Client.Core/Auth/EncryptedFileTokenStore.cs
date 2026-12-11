using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Client.Core.Auth;

/// <summary>
/// Cross-platform token store that encrypts tokens to disk using AES-GCM with a random per-install
/// key kept next to the token files (user-only permissions on Unix).
/// </summary>
/// <remarks>
/// The key used to be derived from the machine name and user name — both are public, so any local
/// account or a backup copy of the folder could decrypt the refresh token. The key is now random
/// and stored in <c>.token-key</c>; a token file written by an older build cannot be decrypted and
/// is simply discarded, so the user signs in once more.
/// </remarks>
public sealed class EncryptedFileTokenStore : ITokenStore
{
    private const int KeySizeBytes = 32;
    private const string KeyFileName = ".token-key";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _storeDirectory;
    private readonly ILogger<EncryptedFileTokenStore> _logger;
    private readonly Lazy<byte[]> _key;

    /// <summary>Initializes a new <see cref="EncryptedFileTokenStore"/>.</summary>
    public EncryptedFileTokenStore(string storeDirectory, ILogger<EncryptedFileTokenStore> logger)
    {
        _storeDirectory = storeDirectory;
        _logger = logger;
        Directory.CreateDirectory(storeDirectory);
        _key = new Lazy<byte[]>(LoadOrCreateKey, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <inheritdoc/>
    public async Task SaveAsync(string accountKey, TokenInfo tokens, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(tokens, JsonOptions);
        var encrypted = EncryptAesGcm(json, _key.Value);
        var path = GetPath(accountKey);
        try
        {
            // Write the ciphertext user-only (0600) on Unix; the default umask often makes it 0644.
            var options = new FileStreamOptions
            {
                Mode = FileMode.Create,
                Access = FileAccess.Write,
                Share = FileShare.None,
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            await using var stream = new FileStream(path, options);
            await stream.WriteAsync(encrypted, cancellationToken);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw BuildAccessDenied(path, ex);
        }

        _logger.LogDebug("Saved encrypted tokens for account.");
    }

    /// <inheritdoc/>
    public async Task<TokenInfo?> LoadAsync(string accountKey, CancellationToken cancellationToken = default)
    {
        var path = GetPath(accountKey);
        if (!File.Exists(path))
            return null;

        try
        {
            var encrypted = await File.ReadAllBytesAsync(path, cancellationToken);
            var json = DecryptAesGcm(encrypted, _key.Value);
            return JsonSerializer.Deserialize<TokenInfo>(json, JsonOptions);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load encrypted tokens for account.");
            return null;
        }
    }

    /// <inheritdoc/>
    public Task DeleteAsync(string accountKey, CancellationToken cancellationToken = default)
    {
        var path = GetPath(accountKey);
        if (File.Exists(path))
        {
            try
            {
                File.Delete(path);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw BuildAccessDenied(path, ex);
            }
        }

        return Task.CompletedTask;
    }

    private string GetPath(string accountKey)
    {
        var safe = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(accountKey)));
        return Path.Combine(_storeDirectory, $"{safe}.tok");
    }

    /// <summary>
    /// Builds an <see cref="UnauthorizedAccessException"/> that explains the likely cause of a
    /// denied credentials write (the file is owned by a different user or was created by an
    /// elevated/Administrator run) and how to recover, rather than surfacing a bare OS message.
    /// </summary>
    private static UnauthorizedAccessException BuildAccessDenied(string path, Exception inner)
    {
        if (OperatingSystem.IsWindows())
        {
            return new UnauthorizedAccessException(
                $"Access to the sign-in credentials file '{path}' was denied. The file is probably " +
                "owned by a different user or was created while the app ran as Administrator, so the " +
                "current user can only read it. Repair the permissions on the sync data folder once " +
                "(elevated PowerShell: icacls \"<sync data folder>\" /grant \"Users:(OI)(CI)F\" /T), " +
                "or remove and re-add the account while running the app as Administrator.",
                inner);
        }

        return new UnauthorizedAccessException(
            $"Access to the sign-in credentials file '{path}' was denied. Ensure the current user " +
            "owns the sync data directory and has write permission on it.",
            inner);
    }

    private static byte[] EncryptAesGcm(byte[] plaintext, byte[] key)
    {
        var nonce = new byte[AesGcm.NonceByteSizes.MaxSize];
        RandomNumberGenerator.Fill(nonce);
        var tag = new byte[AesGcm.TagByteSizes.MaxSize];
        var ciphertext = new byte[plaintext.Length];

        using var aes = new AesGcm(key, AesGcm.TagByteSizes.MaxSize);
        aes.Encrypt(nonce, plaintext, ciphertext, tag);

        // Format: [nonce (12)] [tag (16)] [ciphertext]
        var result = new byte[nonce.Length + tag.Length + ciphertext.Length];
        Buffer.BlockCopy(nonce, 0, result, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, result, nonce.Length, tag.Length);
        Buffer.BlockCopy(ciphertext, 0, result, nonce.Length + tag.Length, ciphertext.Length);
        return result;
    }

    private static byte[] DecryptAesGcm(byte[] data, byte[] key)
    {
        var nonceLen = AesGcm.NonceByteSizes.MaxSize;
        var tagLen = AesGcm.TagByteSizes.MaxSize;

        var nonce = data[..nonceLen];
        var tag = data[nonceLen..(nonceLen + tagLen)];
        var ciphertext = data[(nonceLen + tagLen)..];
        var plaintext = new byte[ciphertext.Length];

        using var aes = new AesGcm(key, tagLen);
        aes.Decrypt(nonce, ciphertext, tag, plaintext);
        return plaintext;
    }

    /// <summary>
    /// Loads the random per-install key, creating it with user-only permissions when missing.
    /// </summary>
    private byte[] LoadOrCreateKey()
    {
        var keyPath = Path.Combine(_storeDirectory, KeyFileName);
        if (File.Exists(keyPath))
        {
            var existing = File.ReadAllBytes(keyPath);
            if (existing.Length == KeySizeBytes)
            {
                return existing;
            }

            _logger.LogWarning("The token encryption key file is corrupt; generating a new key.");
        }

        var key = RandomNumberGenerator.GetBytes(KeySizeBytes);
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        try
        {
            using var stream = new FileStream(keyPath, options);
            stream.Write(key);
            return key;
        }
        catch (IOException) when (File.Exists(keyPath))
        {
            // Another process won the race; use its key so both encrypt the same way.
            var existing = File.ReadAllBytes(keyPath);
            if (existing.Length == KeySizeBytes)
            {
                return existing;
            }

            throw;
        }
    }
}
