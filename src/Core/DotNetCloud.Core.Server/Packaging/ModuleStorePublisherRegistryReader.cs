using System.Security.Cryptography;
using System.Text.Json;
using DotNetCloud.Core.Modules.Store;

namespace DotNetCloud.ModulePackaging;

/// <summary>
/// Parses and verifies the store's signed publisher registry.
/// </summary>
/// <remarks>
/// Verification mirrors <see cref="ModuleStoreIndexReader"/>: the detached signature must name a
/// key this server pins, the SHA-256 of the served bytes must match the signed hash, and the Ed25519
/// signature must verify over that digest. Nothing in the document is trusted before all three pass.
/// </remarks>
public static class ModuleStorePublisherRegistryReader
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    /// <summary>The registry file name the detached signature must name.</summary>
    public const string FileName = "publishers.json";

    /// <summary>Reads a publisher registry from raw bytes.</summary>
    /// <param name="registryBytes">The exact bytes that were signed.</param>
    /// <returns>The parsed registry.</returns>
    /// <exception cref="ModulePackageException">The document is not a valid, supported registry.</exception>
    public static ModuleStorePublisherRegistry Parse(ReadOnlySpan<byte> registryBytes)
    {
        ModuleStorePublisherRegistry? registry;

        try
        {
            registry = JsonSerializer.Deserialize<ModuleStorePublisherRegistry>(
                registryBytes, SerializerOptions);
        }
        catch (JsonException ex)
        {
            throw new ModulePackageException($"The store publisher registry is not valid JSON: {ex.Message}");
        }

        if (registry is null)
        {
            throw new ModulePackageException("The store publisher registry is empty.");
        }

        Validate(registry);
        return registry;
    }

    /// <summary>
    /// Verifies the detached registry signature against the pinned keys.
    /// </summary>
    /// <param name="registryBytes">The exact bytes that were served as the registry.</param>
    /// <param name="signature">The decoded detached signature document.</param>
    /// <param name="trustedKeys">Key id → base64 public key.</param>
    /// <returns>The key id that signed the registry.</returns>
    /// <exception cref="ModulePackageException">The signature is missing, malformed or untrusted.</exception>
    public static string VerifySignature(
        ReadOnlySpan<byte> registryBytes,
        ModulePackageSignatureFile signature,
        IReadOnlyDictionary<string, string> trustedKeys)
    {
        ArgumentNullException.ThrowIfNull(signature);
        ArgumentNullException.ThrowIfNull(trustedKeys);

        if (!string.Equals(signature.Algorithm, Ed25519Signature.AlgorithmName, StringComparison.OrdinalIgnoreCase))
        {
            throw new ModulePackageException(
                $"The publisher registry signature uses unsupported algorithm '{signature.Algorithm}'.");
        }

        if (!string.Equals(signature.File, FileName, StringComparison.Ordinal))
        {
            throw new ModulePackageException(
                $"The publisher registry signature is for '{signature.File}', not '{FileName}'.");
        }

        var digest = SHA256.HashData(registryBytes);
        var digestHex = Convert.ToHexStringLower(digest);

        if (!string.Equals(signature.Sha256, digestHex, StringComparison.OrdinalIgnoreCase))
        {
            throw new ModulePackageException(
                "The publisher registry does not match its signature: the SHA-256 of the served bytes "
                + "differs from the signed hash.");
        }

        if (!trustedKeys.TryGetValue(signature.KeyId, out var publicKey) || string.IsNullOrWhiteSpace(publicKey))
        {
            throw new ModulePackageException(
                $"The publisher registry is signed by '{signature.KeyId}', which this server does not trust.");
        }

        if (!Ed25519Signature.Verify(digest, publicKey.Trim(), signature.Signature))
        {
            throw new ModulePackageException("The publisher registry signature does not verify.");
        }

        return signature.KeyId;
    }

    private static void Validate(ModuleStorePublisherRegistry registry)
    {
        if (registry.SchemaVersion != ModuleStorePublisherRegistry.SupportedSchemaVersion)
        {
            throw new ModulePackageException(
                $"The publisher registry schema version {registry.SchemaVersion} is not supported "
                + $"(this server understands {ModuleStorePublisherRegistry.SupportedSchemaVersion}).");
        }

        if (registry.GeneratedAt == default)
        {
            throw new ModulePackageException("The publisher registry has no generatedAt timestamp.");
        }

        var publisherIds = new HashSet<string>(StringComparer.Ordinal);
        var keyIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var publisher in registry.Publishers ?? [])
        {
            if (!ModuleStorePaths.IsSafeSegment(publisher.Id))
            {
                throw new ModulePackageException(
                    $"The publisher registry lists an unusable publisher id '{publisher.Id}'.");
            }

            if (!publisherIds.Add(publisher.Id))
            {
                throw new ModulePackageException(
                    $"The publisher registry lists publisher '{publisher.Id}' more than once.");
            }

            // The store's own validator refuses `official` without `verified`; a document whose
            // trust model calls that combination impossible must not be parsed here (S-6).
            if (publisher.Official && !publisher.Verified)
            {
                throw new ModulePackageException(
                    $"The publisher registry marks publisher '{publisher.Id}' official but not verified.");
            }

            // Mandatory `verified` (S-13, review §9): an unverified publisher may never contribute an
            // approved key, because a store-approved key is fleet-wide trust.
            var keys = publisher.Keys ?? [];
            if (keys.Count > 0 && !publisher.Verified)
            {
                throw new ModulePackageException(
                    $"The publisher registry lists signing keys for unverified publisher '{publisher.Id}'. "
                    + "A key may only be published after the publisher's ownership proof is recorded.");
            }

            foreach (var key in keys)
            {
                if (string.IsNullOrWhiteSpace(key.KeyId))
                {
                    throw new ModulePackageException(
                        $"Publisher '{publisher.Id}' has a key with no key id.");
                }

                if (!keyIds.Add(key.KeyId))
                {
                    throw new ModulePackageException(
                        $"The publisher registry lists key '{key.KeyId}' more than once.");
                }

                if (!IsValidPublicKey(key.PublicKey))
                {
                    throw new ModulePackageException(
                        $"Publisher '{publisher.Id}' key '{key.KeyId}' is not a base64 32-byte Ed25519 public key.");
                }
            }
        }

        foreach (var revoked in registry.RevokedKeys ?? [])
        {
            if (string.IsNullOrWhiteSpace(revoked.KeyId))
            {
                throw new ModulePackageException(
                    "The publisher registry has a revoked key entry with no key id.");
            }
        }
    }

    private static bool IsValidPublicKey(string? publicKey)
    {
        if (string.IsNullOrWhiteSpace(publicKey))
        {
            return false;
        }

        try
        {
            return Convert.FromBase64String(publicKey.Trim()).Length == Ed25519Signature.KeySizeBytes;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
