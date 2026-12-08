using System.Security.Cryptography;

namespace DotNetCloud.Core.Modules.Store;

/// <summary>
/// The store's signed publisher registry (<c>publishers.json</c>), the document that lets one pinned
/// store key vouch for the publisher keys used by every third-party package.
/// </summary>
/// <remarks>
/// <para>
/// The registry is only meaningful when its detached <c>publishers.json.sig</c> verifies against the
/// same pinned store keys that sign the catalogue. That signature is what turns "the store approves
/// this publisher key" into a fact a self-hosted server can check without an operator copying base64
/// into its configuration.
/// </para>
/// <para>
/// Keys are approved only while they are listed, inside their validity window and absent from the
/// revocation list. Revocation is checked before approval everywhere, so a withdrawn key can never
/// be used even if a catalogue still names it or an operator still has it pinned.
/// </para>
/// </remarks>
public sealed class ModuleStorePublisherRegistry
{
    /// <summary>The only registry schema version this client understands.</summary>
    public const int SupportedSchemaVersion = 1;

    /// <summary>Gets the registry schema version.</summary>
    public int SchemaVersion { get; init; } = SupportedSchemaVersion;

    /// <summary>Gets when the registry was generated (the anti-replay clock).</summary>
    public DateTimeOffset GeneratedAt { get; init; }

    /// <summary>Gets the publishers and their published signing keys.</summary>
    public IReadOnlyList<ModuleStorePublisherEntry> Publishers { get; init; } = [];

    /// <summary>Gets keys the store has withdrawn, whether or not a publisher still lists them.</summary>
    public IReadOnlyList<ModuleStoreRevokedKey> RevokedKeys { get; init; } = [];

    /// <summary>
    /// Whether the store has withdrawn a key id.
    /// </summary>
    /// <param name="keyId">The key id to check.</param>
    /// <returns><see langword="true"/> when the key is revoked.</returns>
    public bool IsKeyRevoked(string keyId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);

        foreach (var revoked in RevokedKeys ?? [])
        {
            if (string.Equals(revoked.KeyId, keyId, StringComparison.Ordinal))
            {
                return true;
            }
        }

        foreach (var publisher in Publishers ?? [])
        {
            foreach (var key in publisher.Keys ?? [])
            {
                if (string.Equals(key.KeyId, keyId, StringComparison.Ordinal) && key.RevokedAt is not null)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the registry lists a key at all, whether or not it is inside its validity window.
    /// </summary>
    /// <param name="keyId">The key id to look up.</param>
    /// <returns><see langword="true"/> when a publisher entry lists the key.</returns>
    public bool IsKeyListed(string keyId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);

        foreach (var publisher in Publishers ?? [])
        {
            foreach (var key in publisher.Keys ?? [])
            {
                if (string.Equals(key.KeyId, keyId, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Returns why the store withdrew a key, when it recorded a reason.
    /// </summary>    /// <param name="keyId">The key id to look up.</param>
    /// <returns>
    /// The revocation reason, or <see langword="null"/> when the key is not revoked or no reason was
    /// published.
    /// </returns>
    public string? GetRevocationReason(string keyId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);

        foreach (var revoked in RevokedKeys ?? [])
        {
            if (string.Equals(revoked.KeyId, keyId, StringComparison.Ordinal))
            {
                return revoked.Reason;
            }
        }

        foreach (var publisher in Publishers ?? [])
        {
            foreach (var key in publisher.Keys ?? [])
            {
                if (string.Equals(key.KeyId, keyId, StringComparison.Ordinal) && key.RevokedAt is not null)
                {
                    return key.RevokedReason;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Finds the publisher key the store approves for a key id right now.
    /// </summary>
    /// <param name="keyId">The key id to look up.</param>
    /// <param name="now">The time used for the validity window.</param>
    /// <returns>
    /// The approved key, or <see langword="null"/> when the key is unknown, revoked, not yet valid or
    /// past its validity window.
    /// </returns>
    public ModuleStoreApprovedKey? FindApprovedKey(string keyId, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);

        if (IsKeyRevoked(keyId))
        {
            return null;
        }

        foreach (var publisher in Publishers ?? [])
        {
            foreach (var key in publisher.Keys ?? [])
            {
                if (!string.Equals(key.KeyId, keyId, StringComparison.Ordinal) || !IsWithinValidity(key, now))
                {
                    continue;
                }

                return new ModuleStoreApprovedKey(
                    key.KeyId,
                    key.PublicKey,
                    publisher.Id,
                    publisher.Name,
                    publisher.Verified,
                    publisher.Official,
                    key.ValidFrom);
            }
        }

        return null;
    }

    /// <summary>
    /// Lists every key the store approves at a point in time.
    /// </summary>
    /// <param name="now">The time used for the validity window.</param>
    /// <returns>The approved keys, in registry order.</returns>
    public IReadOnlyList<ModuleStoreApprovedKey> GetApprovedKeys(DateTimeOffset now)
    {
        var approved = new List<ModuleStoreApprovedKey>();

        foreach (var publisher in Publishers ?? [])
        {
            foreach (var key in publisher.Keys ?? [])
            {
                if (IsKeyRevoked(key.KeyId) || !IsWithinValidity(key, now))
                {
                    continue;
                }

                approved.Add(new ModuleStoreApprovedKey(
                    key.KeyId,
                    key.PublicKey,
                    publisher.Id,
                    publisher.Name,
                    publisher.Verified,
                    publisher.Official,
                    key.ValidFrom));
            }
        }

        return approved.AsReadOnly();
    }

    /// <summary>
    /// The clock-skew tolerance applied to a key's validity window.
    /// </summary>
    /// <remarks>
    /// Instance clocks are not authoritative and the store already allows slack when it validates a
    /// detached signature (S-12). A publish made right at the edge of a window must not be refused by
    /// a host whose clock is a few minutes behind, so the same bounded tolerance is applied here.
    /// </remarks>
    public static readonly TimeSpan ValidityClockSkew = TimeSpan.FromMinutes(5);

    private static bool IsWithinValidity(ModuleStorePublisherKey key, DateTimeOffset now) =>
        (key.ValidFrom is null || key.ValidFrom - ValidityClockSkew <= now)
        && (key.ValidTo is null || now < key.ValidTo + ValidityClockSkew);
}

/// <summary>One publisher and the signing keys the store associates with it.</summary>
public sealed class ModuleStorePublisherEntry
{
    /// <summary>Gets the publisher id (for example <c>net.llabmik</c>).</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>Gets the publisher display name.</summary>
    public string? Name { get; init; }

    /// <summary>Gets the publisher website, when declared.</summary>
    public string? Url { get; init; }

    /// <summary>Gets whether the store has verified the publisher's identity.</summary>
    public bool Verified { get; init; }

    /// <summary>Gets whether the publisher is the DotNetCloud project itself.</summary>
    public bool Official { get; init; }

    /// <summary>Gets the publisher's published signing keys.</summary>
    public IReadOnlyList<ModuleStorePublisherKey> Keys { get; init; } = [];
}

/// <summary>One published key of a publisher.</summary>
public sealed class ModuleStorePublisherKey
{
    /// <summary>Gets the key id package signatures name.</summary>
    public string KeyId { get; init; } = string.Empty;

    /// <summary>Gets the base64 Ed25519 public key (32 bytes).</summary>
    public string PublicKey { get; init; } = string.Empty;

    /// <summary>Gets when the key became valid, when declared.</summary>
    public DateTimeOffset? ValidFrom { get; init; }

    /// <summary>Gets when the key stops being valid, when declared.</summary>
    public DateTimeOffset? ValidTo { get; init; }

    /// <summary>Gets when the key was withdrawn, when it was.</summary>
    public DateTimeOffset? RevokedAt { get; init; }

    /// <summary>Gets why the key was withdrawn, when it was.</summary>
    public string? RevokedReason { get; init; }
}

/// <summary>A key the store has withdrawn.</summary>
public sealed class ModuleStoreRevokedKey
{
    /// <summary>Gets the revoked key id.</summary>
    public string KeyId { get; init; } = string.Empty;

    /// <summary>Gets when the key was withdrawn.</summary>
    public DateTimeOffset? RevokedAt { get; init; }

    /// <summary>Gets why the key was withdrawn.</summary>
    public string? Reason { get; init; }
}

/// <summary>A publisher key the store currently approves, with the publisher it belongs to.</summary>
/// <param name="KeyId">The key id.</param>
/// <param name="PublicKey">The base64 Ed25519 public key.</param>
/// <param name="PublisherId">The publisher id.</param>
/// <param name="PublisherName">The publisher display name.</param>
/// <param name="PublisherVerified">Whether the store verified the publisher's identity.</param>
/// <param name="PublisherOfficial">Whether the publisher is the DotNetCloud project.</param>
/// <param name="ValidFrom">When the key became valid.</param>
public sealed record ModuleStoreApprovedKey(
    string KeyId,
    string PublicKey,
    string PublisherId,
    string? PublisherName,
    bool PublisherVerified,
    bool PublisherOfficial,
    DateTimeOffset? ValidFrom)
{
    /// <summary>Gets the lower-case hex SHA-256 fingerprint of the public key bytes.</summary>
    public string Fingerprint =>
        Convert.ToHexStringLower(SHA256.HashData(Convert.FromBase64String(PublicKey)));
}
