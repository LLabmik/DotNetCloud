using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DotNetCloud.Core.Grpc;

/// <summary>
/// A short-lived, core-signed statement that an anonymous request is a read-only viewer of one
/// module resource.
/// </summary>
/// <remarks>
/// This assertion is deliberately not a user identity: it has no subject user id and grants no
/// capability. It carries only <c>{ shareId, moduleId, resourceId, scope, exp }</c>, is audience-bound
/// to the module and is sent in <see cref="ModuleIdentityMetadata.AnonymousShareAssertionHeader"/>.
/// Public share tokens themselves are never forwarded to a module.
/// </remarks>
public sealed record ModuleAnonymousShareAssertion
{
    /// <summary>The share id being viewed.</summary>
    [JsonPropertyName("shareId")]
    public required Guid ShareId { get; init; }

    /// <summary>The module the assertion is valid for.</summary>
    [JsonPropertyName("aud")]
    public required string ModuleId { get; init; }

    /// <summary>The module's resource id.</summary>
    [JsonPropertyName("resourceId")]
    public required string ResourceId { get; init; }

    /// <summary>Read-only scope (<c>viewer</c>).</summary>
    [JsonPropertyName("scope")]
    public required string Scope { get; init; }

    /// <summary>Expiry as a Unix timestamp in seconds.</summary>
    [JsonPropertyName("exp")]
    public required long ExpiresAtUnixSeconds { get; init; }

    /// <summary>Issued-at Unix timestamp in seconds.</summary>
    [JsonPropertyName("iat")]
    public required long IssuedAtUnixSeconds { get; init; }

    /// <summary>Unique assertion id, for audit correlation.</summary>
    [JsonPropertyName("jti")]
    public required Guid Id { get; init; }
}

/// <summary>Signs and verifies anonymous-share assertions.</summary>
public static class ModuleAnonymousShareAssertions
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Creates and signs an assertion token.</summary>
    /// <param name="assertion">The assertion payload.</param>
    /// <param name="signingKey">The core's private signing key.</param>
    /// <returns>The compact token.</returns>
    public static string Sign(ModuleAnonymousShareAssertion assertion, ECDsa signingKey)
    {
        ArgumentNullException.ThrowIfNull(assertion);
        ArgumentNullException.ThrowIfNull(signingKey);

        var payload = JsonSerializer.SerializeToUtf8Bytes(assertion, SerializerOptions);
        var signature = signingKey.SignData(payload, HashAlgorithmName.SHA256);
        return $"{Base64UrlEncode(payload)}.{Base64UrlEncode(signature)}";
    }

    /// <summary>Verifies an assertion token.</summary>
    /// <param name="token">The compact token.</param>
    /// <param name="verificationKey">The core's public key (or its own key pair on the core).</param>
    /// <param name="expectedAudience">The module id the assertion must target.</param>
    /// <param name="now">Current time.</param>
    /// <param name="assertion">The verified payload.</param>
    /// <returns><see langword="true"/> when signature, audience, scope and expiry are valid.</returns>
    public static bool TryVerify(
        string? token,
        ECDsa verificationKey,
        string expectedAudience,
        DateTimeOffset now,
        out ModuleAnonymousShareAssertion? assertion)
    {
        ArgumentNullException.ThrowIfNull(verificationKey);
        assertion = null;

        if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(expectedAudience))
        {
            return false;
        }

        var separator = token.IndexOf('.', StringComparison.Ordinal);
        if (separator <= 0 || separator == token.Length - 1)
        {
            return false;
        }

        byte[] payload;
        byte[] signature;
        try
        {
            payload = Base64UrlDecode(token[..separator]);
            signature = Base64UrlDecode(token[(separator + 1)..]);
        }
        catch (FormatException)
        {
            return false;
        }

        if (!verificationKey.VerifyData(payload, signature, HashAlgorithmName.SHA256))
        {
            return false;
        }

        ModuleAnonymousShareAssertion? decoded;
        try
        {
            decoded = JsonSerializer.Deserialize<ModuleAnonymousShareAssertion>(payload, SerializerOptions);
        }
        catch (JsonException)
        {
            return false;
        }

        if (decoded is null
            || decoded.ShareId == Guid.Empty
            || string.IsNullOrWhiteSpace(decoded.ResourceId)
            || !string.Equals(decoded.ModuleId, expectedAudience, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(decoded.Scope, "viewer", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (DateTimeOffset.FromUnixTimeSeconds(decoded.ExpiresAtUnixSeconds) <= now)
        {
            return false;
        }

        assertion = decoded;
        return true;
    }

    private static string Base64UrlEncode(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded += (padded.Length % 4) switch
        {
            2 => "==",
            3 => "=",
            0 => string.Empty,
            _ => throw new FormatException("Invalid base64url length."),
        };

        return Convert.FromBase64String(padded);
    }
}
